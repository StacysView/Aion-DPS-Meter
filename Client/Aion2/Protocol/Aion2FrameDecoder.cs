using System.Buffers.Binary;
using System.Text;
using AionDPS.Combat;
using AionDPS.Combat.Sources;

namespace AionDPS.Aion2.Protocol;

/// <summary>
/// Turns one reassembled game frame into meter events, purely by the offsets in
/// <see cref="Aion2Protocol"/>. Knows nothing the JSON does not say: an opcode outside the tables
/// is skipped, a frame shorter than a field it needs is skipped and counted, never guessed.
/// </summary>
public sealed class Aion2FrameDecoder
{
    private readonly Aion2Protocol _protocol;
    private readonly Aion2EntityDirectory _entities;
    private readonly Queue<(string Actor, string Skill)> _skillUses = new();
    private readonly List<KillEvent> _kills = new();
    private readonly List<AvoidEvent> _avoids = new();

    // For telling apart the summons of two players of one class (see GuessSummonOwner): when each
    // entity appeared, and when each player last cast each skill variant (skill id / 10).
    private readonly Dictionary<int, DateTime> _spawnedAt = new();
    private readonly Dictionary<(int Caster, int Variant), DateTime> _lastCasts = new();

    // A shield's share of the blow a monster (actor) is striking a player (target) with, waiting for
    // that blow's hit frame (see DecodeVarintDot).
    private readonly Dictionary<(int Actor, int Target), (DateTime At, long Amount)> _shieldShares = new();
    // Heals over time of a monster on another one that are running, with what is still to come (see DecodeVarintDot).
    private readonly Dictionary<(int Actor, int Target, uint Effect), long> _mending = new();

    /// <summary>Cuts heals to the hit points they filled (no overheal), from the party's hit-point readings.</summary>
    private Aion2EffectiveHeal? _usefulHeal;

    private Aion2EffectiveHeal UsefulHeal => _usefulHeal ??= new Aion2EffectiveHeal(_entities.HitPoints, _entities.IsKnownPlayer);

    private readonly Aion2PetCollection? _pets;
    private readonly Aion2PlayerPosition? _position;
    private readonly Aion2HiddenCubes? _cubes;
    private readonly Aion2Guards? _guards;
    private readonly Aion2PetShop? _shop;

    public Aion2FrameDecoder(Aion2Protocol protocol, Aion2EntityDirectory entities, Aion2PetCollection? pets = null, Aion2PlayerPosition? position = null,
        Aion2HiddenCubes? cubes = null, Aion2Guards? guards = null, Aion2PetShop? shop = null)
    {
        _shop = shop;
        _protocol = protocol;
        _entities = entities;
        _pets = pets;
        _position = position;
        _cubes = cubes;
        _guards = guards;
    }

    public string CurrentZone { get; private set; } = "";

    public int SkippedShortFrames { get; private set; }
    public int UnknownOpcodes { get; private set; }

    /// <summary>Damage-opcode frames without a damage block (see <see cref="DecodeVarintDamage"/>).</summary>
    public int NoDamageFrames { get; private set; }

    public int Bundles { get; private set; }
    public int BundleFailures { get; private set; }

    public IEnumerable<DamageEvent> Decode(ReadOnlySpan<byte> frame, DateTime timestamp) => DecodeFrame(frame, timestamp, nested: false);

    /// <summary>One frame's events, heals cut to their useful part; a bundle's frames are cut one by one (in DecodeBundle), in their order against the hit-point frames between them.</summary>
    private IEnumerable<DamageEvent> DecodeFrame(ReadOnlySpan<byte> frame, DateTime timestamp, bool nested)
    {
        IEnumerable<DamageEvent> events = DecodeFrameRaw(frame, timestamp, nested, out bool bundle);
        return bundle ? events : UsefulHeal.Apply(events);
    }

    private IEnumerable<DamageEvent> DecodeFrameRaw(ReadOnlySpan<byte> frame, DateTime timestamp, bool nested, out bool bundle)
    {
        bundle = false;
        FrameLayout layout = _protocol.FrameLayout;
        if (frame.Length < layout.OpcodeOffset + layout.OpcodeSize)
        {
            SkippedShortFrames++;
            return Array.Empty<DamageEvent>();
        }

        int opcode = (int)ReadUnsigned(frame, new FieldSpec(layout.OpcodeOffset, layout.OpcodeSize), layout.LittleEndian && !layout.OpcodeBigEndian);
        if (_protocol.BundleOpcode is int bundleOpcode && opcode == bundleOpcode && !nested)
        {
            bundle = true;
            return DecodeBundle(frame, timestamp);
        }

        // Read-only look at the loot packets; never consumes the frame, the family decoders below still see it.
        Aion2Loot.Observe(opcode, frame, timestamp);

        // What the player owns (the bag, the storages): the login frame lists it all, 0x1B56 follows every change (Aion2Stock, after SkeeveAN, MIT).
        if (opcode == InventoryChangeOpcode && frame.Length >= 21)
        {
            Aion2Stock.NoteChange(frame, timestamp);
        }

        // The Abyss ranking points: the new total at every change, and the standing one with the own character at each zone load.
        if (opcode == Aion2RankPoints.ChangeOpcode || opcode == Aion2RankPoints.OwnCharacterOpcode)
        {
            Aion2RankPoints.Note(opcode, frame, timestamp, _entities.LocalPlayerId > 0 ? _entities.NameFor(_entities.LocalPlayerId) : null);
        }

        // What each change of the own combat power came from (Aion2PowerLog): a zone load is told apart by the own character's frame.
        if (opcode == Aion2RankPoints.OwnCharacterOpcode)
        {
            _entities.Power.NoteLoad(timestamp);
        }
        else if (opcode is Aion2PowerLog.PowerOpcode or Aion2PowerLog.EquipOpcode or Aion2PowerLog.InventoryOpcode or Aion2PowerLog.LineOpcode
            or Aion2PowerLog.WingOpcode or Aion2PowerLog.PresetOpcode or Aion2PowerLog.PetLineOpcode)
        {
            _entities.Power.Observe(opcode, frame, timestamp, () => _entities.PowerOwner);
        }

        _entities.Pantheon.Note(opcode, frame);

        // Entering the lower Abyss: the keys of the corridor were handed out, and when the next siege begins (Aion2Tickets.CorridorKeysId).
        if (opcode == CorridorSiegeOpcode && Aion2Tickets.TryParseCorridorSiege(frame, out long nextSiege))
        {
            Aion2Tickets.NoteCorridorSiege(nextSiege, timestamp);
        }

        // The two weekly Odyle energy conversions of the Transmutation (Aion2Tickets.TryParseConversionCounters, after SkeeveTV): the login list and each conversion.
        if (opcode is 0x8F8D or 0x8B8D && Aion2Tickets.TryParseConversionCounters(frame, DateTime.Now, out List<TicketReading> conversions))
        {
            foreach (TicketReading conversion in conversions)
            {
                Aion2Tickets.ReceiveUpdate(conversion, timestamp);
            }
        }

        // The shop's purchase counters of the weekly scrolls (Verteron, Abyss): ChecklistManual.NoteGoods, after SkeeveTV.
        if (opcode is 0x038C or 0x018C && Aion2Tickets.TryParseGoodsCounters(frame, out List<(uint Goods, int Bought)> goods))
        {
            ChecklistManual.NoteGoods(goods, DateTime.Now, opcode == 0x038C);
        }

        // Which opcodes arrive and when, for the dummy test's question of whether the skills tab resends the skill list (two array writes).
        _entities.Own.ObserveOpcode(opcode, timestamp);
        if (LogOpcodes.Length > 0 && (LogOpcodes == "*" || LogOpcodes.Contains(opcode.ToString("X4"), StringComparison.OrdinalIgnoreCase))) Console.WriteLine($"aion2-replay: frame {timestamp:HH:mm:ss.fff} {opcode:X4} {frame.Length} {Convert.ToHexString(frame[..Math.Min(frame.Length, 6000)])}");

        if (opcode == PartyListOpcode)
        {
            DecodePartyList(frame, timestamp);
            return Array.Empty<DamageEvent>();
        }

        if (opcode == Aion2LegionList.Opcode)
        {
            // The own legion's list, sent at login (SkeeveTV, MIT): the only frame that tells the local player's own combat power outside a party.
            if (Aion2LegionList.TryParse(frame, out List<LegionMember> legion))
            {
                foreach (LegionMember member in legion)
                {
                    if (member.CombatPower is >= 5_000 and <= 4_000_000 and not 397_228)
                    {
                        _entities.NotePartyPower(member.Name, member.CombatPower);
                    }
                }
            }

            return Array.Empty<DamageEvent>();
        }

        if (opcode == OwnTargetOpcode && frame.Length >= 5 && frame[2] == 0 && frame[3] == 0)
        {
            // The own character's new target (SkeeveTV, MIT); 0 = none (the target was let go, died, or the player did).
            int op = 4;
            if (TryReadVarint(frame, ref op, out long ownAimed) && ownAimed is >= 0 and <= 10_000_000)
            {
                _entities.SetLocalTarget((int)ownAimed);
            }

            return Array.Empty<DamageEvent>();
        }

        if (opcode == PlayerGoneOpcode)
        {
            // "A player is gone from view" (found on 2026-11-14 in an Abyss recording: 132 of them for 63 of the 64 players seen, the last frame about 50 of them):
            // opcode | player (varint) | 01 00. The counterpart of the "player appeared" frame; not returned here, whatever else reads the opcode still does.
            int gp = 2;
            if (TryReadVarint(frame, ref gp, out long gone) && gone is >= 1 and <= 10_000_000)
            {
                _entities.NotePlayerGone((int)gone);
            }
        }

        if (opcode == ActorTargetOpcode)
        {
            // An actor's new target (SkeeveTV, MIT): opcode | actor (varint) | 00 | target (varint, 0 = none).
            int tp = 2;
            if (TryReadVarint(frame, ref tp, out long actor) && tp < frame.Length && frame[tp] == 0)
            {
                tp++;
                if (TryReadVarint(frame, ref tp, out long aimed) && actor is >= 1 and <= 10_000_000 && aimed is >= 0 and <= 10_000_000)
                {
                    _entities.NoteActorTarget((int)actor, (int)aimed, timestamp);
                }
            }

            return Array.Empty<DamageEvent>();
        }

        if (opcode == EngageOpcode)
        {
            DecodeEngage(frame, timestamp);
            return Array.Empty<DamageEvent>();
        }

        if (opcode == StatSheetOpcode)
        {
            DecodeStatSheet(frame, timestamp);
            return Array.Empty<DamageEvent>();
        }

        if (opcode == ChestRewardOpcode)
        {
            Aion2Chest.NoteOpened(timestamp);
            return Array.Empty<DamageEvent>();
        }

        if (opcode == StaggerOpcode)
        {
            DecodeStagger(frame, timestamp);
            return Array.Empty<DamageEvent>();
        }

        if (opcode == FieldBossListOpcode)
        {
            if (Aion2FieldBosses.TryParse(frame, out int bossMap, out var bossSlots))
            {
                Aion2FieldBosses.Update(bossMap, bossSlots);
            }

            return Array.Empty<DamageEvent>();
        }

        OpcodeFamily family = _protocol.FamilyOf(opcode);
        IReadOnlyDictionary<string, FieldSpec> fields = _protocol.FieldsOf(family);

        switch (family)
        {
            case OpcodeFamily.Damage when string.Equals(_protocol.DamageLayout, "varint-v1", StringComparison.Ordinal):
                return DecodeVarintDamage(frame, timestamp);
            case OpcodeFamily.HpUpdate when string.Equals(_protocol.HpLayout, "varint-v1", StringComparison.Ordinal):
                DecodeHp(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Dot when string.Equals(_protocol.DotLayout, "varint-v1", StringComparison.Ordinal):
                return DecodeVarintDot(frame, timestamp);
            case OpcodeFamily.Damage:
            case OpcodeFamily.Dot:
            case OpcodeFamily.Heal:
                return DecodeAmount(frame, timestamp, fields, isHeal: family == OpcodeFamily.Heal, layout.LittleEndian);
            case OpcodeFamily.Nickname when string.Equals(_protocol.NicknameLayout, "varint-v1", StringComparison.Ordinal):
                DecodeVarintNickname(frame);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Roster:
                DecodeRoster(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Equipment:
                Aion2Stock.NoteSnapshot(frame, timestamp);
                DecodeEquipment(frame);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Daevanion:
                DecodeDaevanion(frame);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Skills:
                DecodeSkills(frame, timestamp, opcode);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.SkillEntry:
            case OpcodeFamily.SkillVariant:
                DecodeSkillEntry(frame, timestamp, opcode, variant: family == OpcodeFamily.SkillVariant);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.SkillRemoved:
                DecodeSkillRemoved(frame, timestamp, opcode);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.SkillReceipt:
                DecodeSkillReceipt(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.OwnCast:
                DecodeOwnCast(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.StatUpdate:
                DecodeOwnStats(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.EffectOff:
                DecodeOwnEffectEnd(frame, timestamp);
                DecodePartyEffectEnd(frame);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Character:
                DecodeCharacter(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Appearance:
                DecodeAppearance(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.NpcSpawn:
                DecodeNpcSpawn(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Nickname:
                DecodeNickname(frame, fields, layout.LittleEndian);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Session:
                if (TryReadInt(frame, fields, "localPlayerId", layout.LittleEndian, out long localId))
                {
                    _entities.LocalPlayerId = (int)localId;
                }
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Kill:
                DecodeKill(frame, timestamp, fields, layout.LittleEndian);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Avoid:
                DecodeAvoid(frame, timestamp, fields, layout.LittleEndian);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.PetList:
                // the same login frame carries the Genus Insight boards (Aion2Genus, layout by SkeeveTV)
                if (Aion2Genus.Parse(frame) is { } genus)
                {
                    _entities.NoteLocalGenus(genus);
                }

                DecodePetList(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.PetSouls:
                DecodePetSouls(frame);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.PetLevel:
            case OpcodeFamily.PetAdded:
                DecodePetLevel(frame);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.EnvSpawn:
                DecodeEnvSpawn(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.EnvRemove:
                DecodeEnvRemove(frame);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.NpcRemove:
                DecodeNpcRemove(frame);
                return Array.Empty<DamageEvent>();
            // The "Recap du jour" counters (Aion2Tickets, readers by SkeeveTV): read-only, each frame must read to its last byte or it is ignored.
            case OpcodeFamily.TicketList:
                if (Aion2Tickets.TryParseList(frame, out List<TicketReading> tickets))
                {
                    Aion2Tickets.ReceiveList(tickets, timestamp);
                    if (LogTickets) Console.WriteLine($"aion2-replay: tickets {timestamp:HH:mm:ss} zone {_position?.ZoneId} list " + string.Join(" ", tickets.Select(t => $"{t.Id}={t.Value.Count}/{t.Value.Bonus}/{t.Value.TimeMs / 1000}")));
                }
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.TicketChange:
                if (Aion2Tickets.TryParseUpdate(frame, out TicketReading ticket, out int ticketReason, out int ticketGained))
                {
                    Aion2Tickets.ReceiveUpdate(ticket, timestamp);
                    if (LogTickets) Console.WriteLine($"aion2-replay: tickets {timestamp:HH:mm:ss} zone {_position?.ZoneId} change {ticket.Id}={ticket.Value.Count}/{ticket.Value.Bonus}/{ticket.Value.TimeMs / 1000} reason {ticketReason} gained {ticketGained}");
                }
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.PetShop:
                // The shop counts as open from this tab on; the place the player stands at closes it when he walks off.
                if (_shop is not null && Aion2PetShop.TryParse(frame, out int shopTab, out IReadOnlyList<Aion2ShopPet> shopPets, out IReadOnlyList<Aion2ShopSkin> shopSkins))
                {
                    _shop.NoteTab(shopTab, shopPets, DateTime.UtcNow, _position?.Last is { } here ? (here.X, here.Y) : null, shopSkins);
                }

                return Array.Empty<DamageEvent>();
            case OpcodeFamily.ShopCounters:
                if (Aion2Tickets.TryParseShopCounterList(frame, out List<TicketReading> shops))
                {
                    foreach (TicketReading shop in shops)
                    {
                        Aion2Tickets.ReceiveUpdate(shop, timestamp);
                    }
                }
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.MissionList:
                if (Aion2Tickets.TryParseMissions(frame, out TicketReading missions))
                {
                    Aion2Tickets.ReceiveUpdate(missions, timestamp);
                }
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Membership:
                if (Aion2Tickets.TryParseMembership(frame, out TicketReading membership))
                {
                    Aion2Tickets.ReceiveUpdate(membership, timestamp);
                }
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Zone:
                if (TryReadString(frame, fields, "zoneName", layout.LittleEndian, out string? zone))
                {
                    CurrentZone = zone;
                }
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.ZoneChange:
                DecodeZoneChange(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.LocalPosition:
                DecodeLocalPosition(frame, timestamp);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.TargetSelect:
            {
                int tp = 2;
                if (TryReadVarint(frame, ref tp, out long marked) && frame.Length - tp <= 3)
                {
                    _entities.MarkLocalTarget(unchecked((int)marked));
                }

                return Array.Empty<DamageEvent>();
            }
            case OpcodeFamily.EffectOn:
            case OpcodeFamily.EffectRenewed:
                DecodeEffectPlace(frame, timestamp, renewed: family == OpcodeFamily.EffectRenewed);
                DecodeOwnEffect(frame, timestamp, renewed: family == OpcodeFamily.EffectRenewed);
                DecodePartyDebuff(frame, timestamp, renewed: family == OpcodeFamily.EffectRenewed);
                return Array.Empty<DamageEvent>();
            case OpcodeFamily.Windup:
                DecodeWindup(frame, timestamp);
                return Array.Empty<DamageEvent>();
            default:
                if ((opcode & 0xff) == 0x37 && MovementPositionOffset(opcode >> 8) is int positionOffset)
                {
                    DecodeMovement(frame, timestamp, positionOffset);
                }
                else if (opcode == 0x2A37)
                {
                    DecodeFlight(frame, timestamp);
                }

                // Movement frames have no family in opcodes.json, so they still count as unknown opcodes here, as they
                // did before they were read (the counter is only a diagnostic).
                UnknownOpcodes++;
                return Array.Empty<DamageEvent>();
        }
    }

    public IReadOnlyList<(string Actor, string Skill)> DrainSkillUses()
    {
        if (_skillUses.Count == 0)
        {
            return Array.Empty<(string, string)>();
        }

        var drained = _skillUses.ToArray();
        _skillUses.Clear();
        return drained;
    }

    public IReadOnlyList<KillEvent> DrainKills() => Drain(_kills);

    public IReadOnlyList<AvoidEvent> DrainAvoids() => Drain(_avoids);

    private static IReadOnlyList<T> Drain<T>(List<T> list)
    {
        if (list.Count == 0)
        {
            return Array.Empty<T>();
        }

        var drained = list.ToArray();
        list.Clear();
        return drained;
    }

    private IEnumerable<DamageEvent> DecodeAmount(ReadOnlySpan<byte> frame, DateTime timestamp, IReadOnlyDictionary<string, FieldSpec> fields, bool isHeal, bool littleEndian)
    {
        if (!TryReadInt(frame, fields, "sourceId", littleEndian, out long sourceId)
            || !TryReadInt(frame, fields, "targetId", littleEndian, out long targetId)
            || !TryReadInt(frame, fields, "amount", littleEndian, out long amount))
        {
            SkippedShortFrames++;
            return Array.Empty<DamageEvent>();
        }

        string? skill = null;
        if (TryReadInt(frame, fields, "skillId", littleEndian, out long skillId) && skillId != 0)
        {
            skill = Aion2SkillNames.NameOf((int)skillId);
            string? actor = _entities.NameFor((int)sourceId);
            if (actor is not null)
            {
                _skillUses.Enqueue((actor, skill));
            }
        }

        bool critical = false;
        if (fields.TryGetValue("flags", out FieldSpec? flagsSpec) && flagsSpec.Mask is string mask
            && TryReadInt(frame, fields, "flags", littleEndian, out long flags))
        {
            critical = (flags & Convert.ToInt64(mask, 16)) != 0;
        }

        return new[] { new DamageEvent(timestamp, (int)sourceId, (int)targetId, amount, isHeal, skill, critical) };
    }

    /// <summary>
    /// A bundle frame: opcode | u32 LE uncompressed size | LZ4 block. The block is a run of ordinary
    /// frames in the same varint framing (verified: all of a real capture's bundles split cleanly),
    /// so each one is decoded exactly like a top-level frame. A bundle inside a bundle is not seen
    /// in practice and is not followed.
    /// </summary>
    private List<DamageEvent> DecodeBundle(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        var events = new List<DamageEvent>();
        FrameLayout layout = _protocol.FrameLayout;
        int headerEnd = layout.OpcodeOffset + layout.OpcodeSize + 4;
        if (!layout.IsVarint || frame.Length <= headerEnd)
        {
            BundleFailures++;
            return events;
        }

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(frame[(layout.OpcodeOffset + layout.OpcodeSize)..]);
        if (size > Aion2Lz4.MaxOutput || !Aion2Lz4.TryDecompress(frame[headerEnd..], (int)size, out byte[] raw))
        {
            BundleFailures++;
            return events;
        }

        Bundles++;
        int p = 0;
        while (p < raw.Length)
        {
            long length = 0;
            int prefix = 0;
            bool complete = false;
            while (prefix < 5 && p + prefix < raw.Length)
            {
                byte b = raw[p + prefix];
                length |= (long)(b & 0x7f) << (7 * prefix);
                prefix++;
                if ((b & 0x80) == 0)
                {
                    complete = true;
                    break;
                }
            }

            long total = length + prefix + layout.LengthBias;
            if (!complete || total - prefix < layout.OpcodeOffset + layout.OpcodeSize || p + total > raw.Length)
            {
                BundleFailures++;
                break;
            }

            events.AddRange(DecodeFrame(raw.AsSpan(p + prefix, (int)total - prefix), timestamp, nested: true));
            p += (int)total;
        }

        return events;
    }

    /// <summary>The field boss list of the in-game map (see <see cref="Aion2FieldBosses"/>).</summary>
    private const int FieldBossListOpcode = 0x0191;
    private const int InventoryChangeOpcode = 0x1B56;
    private const int CorridorSiegeOpcode = 0x05E3;

    /// <summary>The party list the game sends when the player joins a group (seen 2026-10-29, 16:07 recording: three members, 629 bytes). The two roster frames
    /// of opcodes.json (0x0297, 0x0197) are not what it sends any more.</summary>
    private const int PartyListOpcode = 0x0092;

    /// <summary>A monster's stagger bar: reading (03 01, max u32, current u32) or break (00 03). Found by SkeeveAN (MIT).</summary>
    private const int StaggerOpcode = 0x05E0;

    /// <summary>The rewards of a chest just opened (bytes 15 57; Kinah first, then the items): seen only when the dungeon's end chest was opened, twice in 150
    /// recordings (Stacy, 2026-11-20 22:18 at the end of Ludra, 2026-11-21 22:13 his recording of it). See <see cref="Aion2Chest"/>.</summary>
    private const int ChestRewardOpcode = 0x1557;
    /// <summary>The local player's whole stat table, the one the game's stat window shows (bytes 49 36, SkeeveTV's "attributes" frame): see <see cref="DecodeStatSheet"/>.</summary>
    private const int StatSheetOpcode = 0x4936;

    /// <summary>An entity going into or out of combat (read by SkeeveAN): <c>opcode | entity (varint) | 01 01 | server time u64</c> or <c>| 00 01</c> in, <c>| 00 00</c> out.</summary>
    private const int EngageOpcode = 0x218d;

    private void DecodeEngage(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long id))
        {
            return;
        }

        if (frame.Length == p + 2 && frame[p] == 0 && frame[p + 1] <= 1)
        {
            _entities.HitPoints.NoteCombat(unchecked((int)id), inCombat: frame[p + 1] == 1, timestamp);
        }
        else if (frame.Length >= p + 10 && frame[p] == 1 && frame[p + 1] == 1)
        {
            _entities.HitPoints.NoteCombat(unchecked((int)id), inCombat: true, timestamp);
        }
    }
    private const int ActorTargetOpcode = 0x3238, OwnTargetOpcode = 0x3138, PlayerGoneOpcode = 0x4736;

    private const int DodgeSkillId = 11000100;

    /// <summary>Some frames carry a 250,000,000-style placeholder instead of a real hit (seen on an
    /// NPC skill in the reference capture); nothing a player deals comes near it.</summary>
    private const long MaxPlausibleAmount = 100_000_000;

    /// <summary>
    /// The Aion 2 damage frame, as verified against a real capture and the in-game combat log
    /// (2026-09-30): opcode(2) | target id (varint) | 2 flag bytes | actor id (varint) | skill id
    /// (u32 LE, the decimal skill number) | sequence(1) | hit type(1: 2 = normal, 3 = critical) |
    /// variable block | 4-byte hit count (1..9) | a varint | damage (varint) | extra-hit counters.
    /// The variable block is skipped by looking for the hit count; every frame of the reference
    /// capture (5,779 + 931 + 11,000 frames) carries one. The varint after it reads like a damage
    /// multiplier (10000; 12900 or 16400 under buffs) and is two bytes up to 16383, three past it
    /// (2026-10-10: the boss's hit points went down by the damage read after a three-byte one).
    /// </summary>
    /// <summary>
    /// "A monster appears": entity id (varint), three type bytes, then the monster's NPC id as a
    /// little-endian uint32 (verified on a Krao Cave run: 2300104 = Enhanced Harcon). Only boss ids
    /// are kept - see <see cref="Aion2BossCatalog"/>.
    /// </summary>
    private void DecodeNpcSpawn(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long entityId) || frame.Length < p + 7)
        {
            return;
        }

        _spawnedAt[unchecked((int)entityId)] = timestamp;

        // Two type bytes, then a flag: 1 = the entity carries a name (a summon's owner, e.g. a
        // Cleric's Divine Aura announced as "Psefon"), length-prefixed, before the NPC id.
        string? ownerName = null;
        if (frame[p + 2] == 1 && TryReadName(frame, p + 3, out string named, minLength: 2))
        {
            ownerName = named;
            p += 1 + frame[p + 3]; // the length prefix counts bytes (ë is two), not characters
            if (frame.Length < p + 7)
            {
                return;
            }
        }

        // The patch of 16 December 2026 (client 2.0.16) put two more bytes in front of the NPC id (before: type, type, flag; now five
        // bytes). The NPC table decides when both readings are possible; an id neither reading knows is read the new way (SkeeveTV a44e324a).
        int npcOld = frame.Length >= p + 3 + 4 ? unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 3)..])) : 0;
        int npcNew = frame.Length >= p + 5 + 4 ? unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 5)..])) : 0;
        // the Bingo's cells are in no NPC table: without this, a recording from before the patch would be read the new way
        p += npcOld is not (Aion2BingoCells.SafeNpc or Aion2BingoCells.OtherNpc)
             && npcNew != 0 && (Aion2Npcs.Knows(npcNew) || !Aion2Npcs.Knows(npcOld)) ? 5 : 3;
        if (frame.Length < p + 7)
        {
            return;
        }

        int npcId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]));
        // Two bytes after the NPC id, its place: x, y, z floats (the enemy guards on the map; 2026-10-17 17:03:10 recording).
        if (_guards is not null && frame.Length >= p + 14)
        {
            _guards.NoteSpawn(unchecked((int)entityId), npcId, BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 6)..]),
                BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 10)..]), timestamp);
        }

        if (frame.Length >= p + 14)
        {
            // the Bingo's safe cell: the spawn of 2920771 stands on it (SkeeveTV; the cell is its position)
            Aion2BingoCells.Note(npcId, BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 6)..]),
                BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 10)..]), timestamp);
        }

        _entities.NoteSpawned(unchecked((int)entityId));
        _entities.RegisterNpc(unchecked((int)entityId), npcId);
        NoteDramataSpawn(unchecked((int)entityId), npcId, timestamp);
        if (LogNpcs) Console.WriteLine($"aion2-replay: npc  {timestamp:HH:mm:ss.f} {npcId} {Aion2Npcs.NameOf(npcId, "fr")} entity {entityId}");
        _entities.SetSummonOwnerName(unchecked((int)entityId), ownerName);

        // Further on: eight FF bytes, eight more bytes, then the owner's id (varint). An ordinary
        // monster names itself there; a summoned spirit names the player who summoned it (verified on
        // three Krao Cave / Urugugu captures, 2026-10-02: all 161 spirits resolved to the
        // Spiritmaster casting their "Summon:" skills, three Spiritmasters in one party kept apart).
        // A Cleric's Divine Aura names itself here, and its owner by name instead (above). Some
        // monsters' spawns carry no owner block at all: a spawn is a new entity all the same, so an
        // owner from the id's previous life goes - a world boss add once took a stale owner, one of
        // the local player's spirits under an earlier combat id, and showed as him (2026-10-08).
        int marker = frame[(p + 4)..].IndexOf(OwnerMarker);
        int q = marker < 0 ? -1 : p + 4 + marker + OwnerMarker.Length + 8;
        int? summoner = q > 0 && q < frame.Length && TryReadVarint(frame, ref q, out long owner) && owner > 0 && owner != entityId
            ? unchecked((int)owner)
            : null;
        _entities.SetSummonOwner(unchecked((int)entityId), summoner);
    }

    /// <summary>
    /// A summon whose spawn names no owner, neither by id nor by name (a Sorcerer's Bittercold Wind):
    /// an entity the server announced as a monster that casts a class's skills is somebody's
    /// summon, and when exactly one member of the party plays that class, it is theirs. Remembered
    /// once found. With two players of the class nothing is guessed.
    /// <para>Only a direct hit on a monster counts. Damage-over-time frames name a class skill next
    /// to a monster too: a Sorcerer's Steel Barrier absorbing a monster's blow reads "monster X,
    /// effect Steel Barrier, on the Sorcerer" - which once made a boss's add (Phantasmal Lakshmi)
    /// the party Sorcerer's summon, its blows on the party his damage (Draupnir capture,
    /// 2026-10-02).</para>
    /// <para>Two players of the class: the summon strikes with the variant of the skill its owner
    /// cast (skill id / 10 - talents pick the variant), and its owner cast it just before it
    /// appeared. On a Draupnir run with two Sorcerers (2026-10-02 23:00), all 23 Bittercold Winds
    /// fit both: Lumy cast 15280240 and her winds hit with 15280242/3, Aurulio cast 15280030 and
    /// his hit with 15280032/3, each cast ~50 ms before the spawn. The caster of that variant
    /// closest before the spawn is the owner - by id, so it works before the players are named.</para>
    /// </summary>
    private int? GuessSummonOwner(int actor, int skillId, int target)
    {
        // The target is no player and no summon. Not IsKnownMonster: started mid-fight, the meter
        // never saw the boss spawn.
        if (!_entities.IsSpawned(actor) || _entities.IsKnownPlayer(target) || _entities.SummonOwnerOf(target) is not null
            || Aion2SkillNames.ClassOf(skillId) is not string className)
        {
            return null;
        }

        // A party member of the class who cast this variant just before (within 5 s); else any caster
        // of it within 2 s - a party member not named yet (the meter started inside a dungeon) or a
        // stranger in the open world, whose summon is theirs too: refused, each of a world boss
        // crowd's Bittercold Winds showed as a player of its own (2026-10-08); else the party's only
        // player of the class.
        int variant = skillId / 10;
        var party = _entities.PartyMemberIdsOfClass(className).Where(id => id != actor).ToList();
        int? owner = OwnerByCast(actor, variant, TimeSpan.FromSeconds(5), id => party.Contains(id))
            ?? OwnerByCast(actor, variant, TimeSpan.FromSeconds(2), _ => true);
        if (owner is null && party.Count == 1)
        {
            owner = party[0];
        }

        if (owner is int found)
        {
            _entities.SetSummonOwner(actor, found);
        }

        return owner;
    }

    /// <summary>The caster accepted by <paramref name="eligible"/> who cast this variant of the
    /// summon's skill closest before it spawned, within <paramref name="window"/> (a Sorcerer
    /// summons a wind every ten seconds or more).</summary>
    private int? OwnerByCast(int summon, int variant, TimeSpan window, Func<int, bool> eligible)
    {
        if (!_spawnedAt.TryGetValue(summon, out DateTime spawned))
        {
            return null;
        }

        var justBefore = _lastCasts
            .Where(kv => kv.Key.Variant == variant && eligible(kv.Key.Caster))
            .Select(kv => (Id: kv.Key.Caster, Gap: spawned - kv.Value))
            .Where(c => c.Gap >= TimeSpan.Zero && c.Gap <= window)
            .OrderBy(c => c.Gap)
            .ToList();
        return justBefore.Count > 0 ? justBefore[0].Id : null;
    }

    /// <summary>A player's cast of a class skill, remembered for <see cref="OwnerByCast"/>.</summary>
    private void NoteCast(int actor, int skillId, DateTime timestamp)
    {
        if (!_entities.IsSpawned(actor) && Aion2SkillNames.ClassOf(skillId) is not null)
        {
            _lastCasts[(actor, skillId / 10)] = timestamp;
        }
    }

    /// <summary>
    /// A summon that appeared before the meter started has no spawn frame on record, so neither its
    /// owner field nor its owner's name nor the cast before it is known. It still casts nothing but
    /// its summon attack (a spirit's "Fire Spirit: Leaping Slam", a Cleric's "Divine Aura", a
    /// Sorcerer's "Bittercold Wind"), and when the party has exactly one player of that class, known
    /// by id, it is theirs (Canyon Urugugu, recording started mid-fight, 2026-10-03: two Divine Auras
    /// and two spirits left as Player #id). A spirit's basic attack counts too, though its id names no
    /// class (see <see cref="Aion2SkillNames.SummonAttackClass"/>): the Ancient Spirit cast nothing
    /// else once its owner was known. A named entity is a player, never a summon.
    /// </summary>
    private int? LeftoverSummonOwner(int actor, int skillId)
    {
        if (_entities.IsSpawned(actor) || _entities.HasName(actor)
            || Aion2SkillNames.SummonAttackClass(skillId) is not string className)
        {
            return null;
        }

        var owners = _entities.PartyPlayerIdsOfClass(className).Where(id => id != actor).ToList();
        if (owners.Count != 1)
        {
            return null;
        }

        _entities.SetSummonOwner(actor, owners[0]);
        return owners[0];
    }

    private static ReadOnlySpan<byte> OwnerMarker => new byte[] { 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff };

    private IEnumerable<DamageEvent> DecodeVarintDamage(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long target) || frame.Length < p + 2)
        {
            SkippedShortFrames++;
            return Array.Empty<DamageEvent>();
        }

        // Bit 0x04 of the first flag byte says the frame carries a damage block. Without it the frame
        // is a skill's companion notice (amount 1-4, often aimed at the caster itself), sent next to
        // nearly every real hit: verified on two Krao Cave captures (2026-10-02) against the in-game
        // combat analyzer, whose per-skill hit counts match only once these are left out.
        int flags = frame[p];
        p += 2;
        if ((flags & 0x04) == 0)
        {
            // Still a cast: a summoning skill is announced this way, just before its summon spawns.
            NoDamageFrames++;
            if (TryReadVarint(frame, ref p, out long caster) && frame.Length >= p + 4)
            {
                NoteCast(unchecked((int)caster), unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..])), timestamp);
            }

            return Array.Empty<DamageEvent>();
        }

        if (!TryReadVarint(frame, ref p, out long actor) || frame.Length < p + 6)
        {
            SkippedShortFrames++;
            return Array.Empty<DamageEvent>();
        }

        int skillId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]));
        p += 4;
        NoteCast((int)actor, skillId, timestamp);
        if (Aion2SkillNames.IsNonDamageEffect(skillId))
        {
            return Array.Empty<DamageEvent>();
        }

        bool critical = frame[p + 1] == 3;
        HitKind kind = ReadHitKind(frame, p, flags);

        int marker = -1;
        for (int i = p + 2; i + 4 <= frame.Length; i++)
        {
            if (frame[i] is >= 1 and <= 9 && frame[i + 1] == 0 && frame[i + 2] == 0 && frame[i + 3] == 0)
            {
                marker = i;
                break;
            }
        }

        // After the hit count, a varint (10000 for most hits, more under damage buffs) and then the
        // damage. Past 16383 that field takes three bytes: read as two, a buffed Ranger's every hit
        // came out as 1 (Duanka, 2026-10-10 - see the frame layout above).
        int q = marker + 4;
        if (marker < 0 || !TryReadVarint(frame, ref q, out _) || q >= frame.Length || !TryReadVarint(frame, ref q, out long amount)
            || amount <= 0 || amount > MaxPlausibleAmount)
        {
            SkippedShortFrames++;
            return Array.Empty<DamageEvent>();
        }

        if (skillId == DodgeSkillId)
        {
            _avoids.Add(new AvoidEvent(timestamp, (int)actor, (int)target, AvoidKind.Dodge));
            return Array.Empty<DamageEvent>();
        }

        // A monster's heal in the shape of a blow (Necromancer Duanka's helper, 2026-12-21: 1,140,480, 5 % of his hit points; read as damage he had taken
        // 110 % of what he lost): the target healing itself, like the ticks of DecodeVarintDot.
        if (Aion2SkillNames.IsMonsterHeal(skillId))
        {
            // Only what the game announced as a monster: a player healed by a place's effect before the meter knew them (1900910, 2026-12-26) is no healer.
            return _entities.IsKnownPlayer((int)target) || _entities.NpcIdOf((int)target) is null
                ? Array.Empty<DamageEvent>()
                : new[] { new DamageEvent(timestamp, (int)target, (int)target, amount, IsHeal: true, Aion2SkillNames.NameOf(skillId), SkillId: skillId) };
        }

        // A summoned spirit's hits are its summoner's, as in the game's own combat analyzer. The heal
        // test below still looks at the spirit itself: its spawn "heal" targets its own id.
        int source = _entities.SummonOwnerOf((int)actor) ?? GuessSummonOwner((int)actor, skillId, (int)target)
            ?? LeftoverSummonOwner((int)actor, skillId) ?? (int)actor;
        if (Aion2SkillNames.ClassOf(skillId) is string className)
        {
            _entities.NoteClass(source, className, Aion2SkillNames.IsSharedEffect(skillId));
        }

        // No "skill used" notification for the window: its handler (Chat.log's way of finding the
        // active character and other players' classes) refreshes the row list, which must only
        // happen on the UI thread - and this runs on the capture thread. Aion 2 knows each
        // player's class from the skill ids themselves (see Aion2EntityDirectory.NoteClass).
        string skill = Aion2SkillNames.NameOf(skillId);

        // A heal-family skill is a heal unless it lands on a monster (Blood Absorption drains one).
        // "A monster" means one the server announced: a player is only known once seen casting, so a
        // Chanter's Recuperation on a member who had not cast yet used to read as damage between two
        // players - and one such hit made the resolver paint the whole party as enemies.
        bool isHeal = Aion2SkillNames.IsHealFamily(skillId) && !_entities.IsKnownMonster((int)target);
        // Not IsKnownMonster: started mid-fight, the meter never saw the boss spawn.
        if (!isHeal && _entities.IsKnownPlayer(source) && !_entities.IsKnownPlayer((int)target) && _entities.SummonOwnerOf((int)target) is null)
        {
            _entities.NoteMonsterHit(source, (int)target, skillId);
        }

        // A heal on a summon is not healing the group: a Spiritmaster's spirit arrives with a heal of
        // its full health on itself (~56,000 per summon - 4.07 M over one Krao Cave run once spirits
        // are credited to their summoner), and topping up one's spirits is not party healing either.
        if (isHeal && _entities.SummonOwnerOf((int)target) is not null)
        {
            return Array.Empty<DamageEvent>();
        }

        // A blow a shield took a share of (see DecodeVarintDot): the player lost the rest - the hit
        // points went down by exactly that on ten clean sequences across six captures (2026-10-08:
        // Protection Circle 676 - 219 = 457, Guarding Seal 12,328 - 8,723 = 3,605). A share from an
        // earlier packet belongs to a blow the shield took whole.
        if (!isHeal && _shieldShares.Remove(((int)actor, (int)target), out var share) && share.At == timestamp)
        {
            amount -= share.Amount;
            if (amount <= 0)
            {
                return Array.Empty<DamageEvent>();
            }
        }

        if (isHeal && Aion2SkillNames.IsPlaceholderHeal(skillId, amount))
        {
            return Array.Empty<DamageEvent>();
        }

        // Skill 9971 brings 9,999,999 on its own caster (Stacy's raid with Bargott, 2026-12-09: Boulenbouche at 12:22:31 and Skyline at 12:42:59, ~10 M more in
        // each one's damage): a scripted mechanic, never DPS. Only that skill - other skills (Smashing Blow, Absorb Essence...) also arrive with the actor as target.
        if (!isHeal && actor == target && skillId == SelfStrikeSkill)
        {
            return Array.Empty<DamageEvent>();
        }

        // Crit has its own bit in the kind as well as IsCritical; a heal has no kind.
        if (isHeal)
        {
            kind = HitKind.None;
        }
        else if (critical)
        {
            kind |= HitKind.Crit;
        }

        return new[] { new DamageEvent(timestamp, source, (int)target, amount, isHeal, skill, critical && !isHeal, SkillId: skillId, Kind: kind, FromSummon: source != (int)actor, MultiHits: isHeal ? null : ReadMultiHits(frame, q, frame[marker], amount)) };
    }

    /// <summary>
    /// The extra hits of the multi-hit stat, after the damage (<paramref name="p"/>): the frame goes on with the strike's number in the skill (the same as the marker before the
    /// damage: 1, 2, 3... of a skill of several strikes, not a multi-hit) and 00; when the hit was a multi-hit, their count and the damage of each (varints, a tenth of
    /// the hit, already in its damage) come before that. Found on Stacy's recordings of 25 to 30 December 2026.
    /// </summary>
    private static int ReadMultiHits(ReadOnlySpan<byte> frame, int p, int strike, long amount)
    {
        if (p + 1 >= frame.Length || (frame[p] == strike && frame[p + 1] == 0) || frame[p] is 0 or > 9)
        {
            return 0;
        }

        int count = frame[p++];
        for (int i = 0; i < count; i++)
        {
            if (p >= frame.Length || !TryReadVarint(frame, ref p, out long extra) || extra <= 0 || extra > amount)
            {
                return 0;
            }
        }

        return p + 1 < frame.Length && frame[p] == strike && frame[p + 1] == 0 ? count : 0;
    }

    /// <summary>
    /// How a hit landed besides crit, from the bytes after its damage type (<paramref name="p"/> is the byte after the skill id; layout and
    /// measurements by SkeeveTV, docs/protocol/hit-kinds.md: double about x2.0, perfect about x1.1, parry about x0.4 on 170,000 hits). The first flag
    /// byte's low nibble 4 is a plain hit with nothing more; 5-7 add three bytes: a bit set (2 parry, 4 perfect, 8 double) and, two bytes on, the
    /// direction (not read: a back or front hit made no steady difference). Other bits are unknown and ignored; a frame too short or of another
    /// kind reads as none, so no damage number depends on it.
    /// </summary>
    private static HitKind ReadHitKind(ReadOnlySpan<byte> frame, int p, int flags)
    {
        int nibble = flags & 0xf;
        if (nibble is < 5 or > 7 || p + 5 > frame.Length)
        {
            return HitKind.None;
        }

        byte bits = frame[p + 2];
        HitKind kind = HitKind.None;
        if ((bits & 2) != 0) { kind |= HitKind.Parry; }
        if ((bits & 4) != 0) { kind |= HitKind.Perfect; }
        if ((bits & 8) != 0) { kind |= HitKind.Double; }
        return kind;
    }

    /// <summary>
    /// A damage- or heal-over-time tick, sent once a second per running effect: opcode | target
    /// (varint) | flags (1) | actor (varint) | stack (varint) | effect id (u32) | amount (varint, if
    /// flags &amp; 0x02) | heal (varint, if flags &amp; 0x01) | skill id (u32 LE, if flags &amp; 0x08).
    /// Every one of a capture's 556 tick frames parses to its exact length this way.
    /// <para>Damage (flags 0x0a): the amount is the tick's damage - the 23 ticks of the local player's
    /// Jointstrike: Curse on Ultimate Berk sum to 12,180, exactly what the in-game combat analyzer
    /// adds on top of the casts' direct hits (Krao Cave capture, 2026-10-02).</para>
    /// <para>Heal (flags 0x0b): the heal field is the tick's heal and the amount what is still to
    /// come - a Chanter's Recuperation announced 334 (flags 0x09, heal only), then ticked 83 four
    /// times while the amount ran 251, 168, 85, 2. So 0x0b ticks of a class's heal-family skill, or
    /// of any skill one player keeps on another, are heals of the heal field; potions and other
    /// classless effects are not counted.</para>
    /// <para>A player's own effects have ids of ten digits that start like the skill's (Drill Dart
    /// 14050340 ticks as effect 1405000022); a monster's have nine (its skill id x 100 + 11). A tick
    /// that pairs a monster's effect with a player's class skill is the monster's effect set off by
    /// that hit, not the player's damage: the boss of 2026-10-03 23:25/23:37 cast 1604660 on itself
    /// (effect 160466011), and from then on every hit of the Ranger came with such a tick of four
    /// times the hit - Deadshot 30,697, tick 122,788, hit points 665,980 -> 758,071, up exactly
    /// 122,788 - 30,697. Counted as damage, the Ranger dealt 1.4 M to a boss of 869 K (HP check
    /// 163 %). It is the target healing itself, recorded as such (source = target).</para>
    /// <para>A monster's helper mending it has the heal's shape as well: Nayatman's (2026-12-30, skill 1232680)
    /// announced 3,349,995 and gave 669,999 five times, the last time as 0x0a with what was left. Read as
    /// damage, the boss had taken 143 % of the hit points it lost.</para>
    /// <para>Thrown-back damage (flags 0x4a): Wave Armor returning a monster's blow, or a boss's thorns on a
    /// player. The target's hit points go down by exactly that (7,780 + 492 = 8,272, same recording); the hit
    /// frame that comes with it has no skill id and is not counted.</para>
    /// </summary>
    private IEnumerable<DamageEvent> DecodeVarintDot(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long target) || p >= frame.Length)
        {
            SkippedShortFrames++;
            return Array.Empty<DamageEvent>();
        }

        int flags = frame[p++];
        if ((flags & 0x02) == 0 || (flags & 0x08) == 0)
        {
            return Array.Empty<DamageEvent>();
        }

        if (!TryReadVarint(frame, ref p, out long actor) || !TryReadVarint(frame, ref p, out _) || frame.Length < p + 4)
        {
            SkippedShortFrames++;
            return Array.Empty<DamageEvent>();
        }

        uint effectId = BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]);
        p += 4;
        long healed = 0;
        if (!TryReadVarint(frame, ref p, out long amount) || (flags & 0x01) != 0 && !TryReadVarint(frame, ref p, out healed)
            || frame.Length != (p += (flags & 0x40) != 0 ? 4 : 0) + 4)
        {
            SkippedShortFrames++;
            return Array.Empty<DamageEvent>();
        }

        int skillId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]));

        // A monster's effect (nine digits) set off by a player's class skill: the target healing
        // itself by the amount (see the remarks above), never the player's damage. A hit of the player's
        // equipment, or of his spirit's, sets it off too and has no class (Thamon, 2026-12-16: 108 % of the hit points lost).
        int effectSkill = (int)(effectId / 100);
        if (effectId < 1_000_000_000 && (Aion2SkillNames.ClassOf(skillId) is not null
            || effectSkill is >= 1_000_000 and < 2_000_000 && effectSkill != skillId && _entities.IsKnownPlayer(_entities.SummonOwnerOf((int)actor) ?? (int)actor) && !_entities.IsKnownPlayer((int)target)))
        {
            return amount > 0 && amount <= MaxPlausibleAmount
                ? new[] { new DamageEvent(timestamp, (int)target, (int)target, amount, IsHeal: true, Aion2SkillNames.NameOf(effectSkill), IsTick: true, SkillId: effectSkill) }
                : Array.Empty<DamageEvent>();
        }

        // No summon guess here (see GuessSummonOwner): a tick's class skill can be the target's own
        // shield, the actor the monster striking it.
        int source = _entities.SummonOwnerOf((int)actor) ?? (int)actor;

        // A heal over time arrives in the damage tick's shape. Counting one as damage once made a
        // Chanter "hit" every party member once a second and painted the whole party as enemies, so
        // a heal-family skill, or any tick a player keeps on another player, is never damage; PvP
        // damage-over-time between players will need a capture of its own.
        if (Aion2SkillNames.IsHealFamily(skillId) || _entities.IsKnownPlayer(source) && _entities.IsKnownPlayer((int)target))
        {
            bool countedHeal = (flags & 0x01) != 0 && healed > 0 && healed <= MaxPlausibleAmount && !Aion2SkillNames.IsPlaceholderHeal(skillId, healed)
                && Aion2SkillNames.ClassOf(skillId) is not null && _entities.SummonOwnerOf((int)target) is null;
            return countedHeal
                ? new[] { new DamageEvent(timestamp, source, (int)target, healed, IsHeal: true, Aion2SkillNames.NameOf(skillId), IsTick: true, SkillId: skillId) }
                : Array.Empty<DamageEvent>();
        }

        if (amount <= 0 || amount > MaxPlausibleAmount || target == actor)
        {
            return Array.Empty<DamageEvent>();
        }

        // A helper mending its monster (see the remarks above): the heal field counts, and the last tick is what was still to come.
        if (Aion2SkillNames.ClassOf(skillId) is null)
        {
            var mending = ((int)actor, (int)target, effectId);
            bool last = _mending.Remove(mending, out long left) && (flags & 0x01) == 0 && left == amount;
            if ((flags & 0x01) != 0 || last)
            {
                if (!last)
                {
                    if (_mending.Count > 512)
                    {
                        _mending.Clear(); // helpers whose last tick never came
                    }

                    _mending[mending] = amount;
                }

                long given = last ? amount : healed;
                return given > 0 && given <= MaxPlausibleAmount && !_entities.IsKnownPlayer((int)target)
                    ? new[] { new DamageEvent(timestamp, (int)target, (int)target, given, IsHeal: true, Aion2SkillNames.NameOf(skillId), IsTick: true, SkillId: skillId) }
                    : Array.Empty<DamageEvent>();
            }
        }

        // A shield's share of a blow: a monster's tick naming the shield a player wears. The blow
        // itself comes in the very next hit frame, with its full amount, so the share is kept to be
        // taken off it (see DecodeVarintDamage). Counted as a blow of its own, it inflated damage
        // taken by about 8 % (twelve captures, 2026-10-08).
        if (Aion2SkillNames.ClassOf(skillId) is not null && !_entities.IsKnownPlayer(source) && _entities.IsKnownPlayer((int)target))
        {
            var key = ((int)actor, (int)target);
            long earlier = _shieldShares.TryGetValue(key, out var share) && share.At == timestamp ? share.Amount : 0;
            if (_shieldShares.Count > 512)
            {
                // Shares of blows taken whole, whose monster never struck that player again.
                foreach (var stale in _shieldShares.Where(kv => kv.Value.At != timestamp).Select(kv => kv.Key).ToList())
                {
                    _shieldShares.Remove(stale);
                }
            }

            _shieldShares[key] = (timestamp, earlier + amount);
            return Array.Empty<DamageEvent>();
        }

        return new[] { new DamageEvent(timestamp, source, (int)target, amount, IsHeal: false, Aion2SkillNames.NameOf(skillId), IsTick: true, SkillId: skillId) };
    }

    /// <summary>
    /// An entity's changed stats: opcode | entity (varint) | format (1) | if format &amp; 1: count (1)
    /// and that many kind (1) + u32 LE | if format &amp; 2: count (1) and that many kind (1) + i64 LE.
    /// Kind 0 of the 8-byte group is the current hit points. Verified on four captures (2026-10-02):
    /// all 4,492 frames parse to their exact length, and for every boss the hit points plus the
    /// damage decoded against it stay constant to the point (Ultimate Berk 615,000 in a party and
    /// 123,000 solo, Divine Auldor 1,125,000). The other kinds are not identified yet; 8-byte kind 7
    /// equals a boss's full health once but not a player's, so it is not taken as the maximum.
    /// </summary>
    private void DecodeHp(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long entityId) || p >= frame.Length)
        {
            SkippedShortFrames++;
            return;
        }

        int format = frame[p++];
        if ((format & 1) != 0)
        {
            // Detailed stats only ever go to the player they belong to - the local player.
            _entities.NoteDetailedStats(unchecked((int)entityId));
            if (p >= frame.Length)
            {
                SkippedShortFrames++;
                return;
            }

            p += 1 + frame[p] * 5;
        }

        long? current = null;
        if ((format & 2) != 0)
        {
            if (p >= frame.Length)
            {
                SkippedShortFrames++;
                return;
            }

            int count = frame[p++];
            for (int i = 0; i < count && p + 9 <= frame.Length; i++, p += 9)
            {
                if (frame[p] == 0)
                {
                    current = BinaryPrimitives.ReadInt64LittleEndian(frame[(p + 1)..]);
                }
            }
        }

        if (p != frame.Length || (format & ~3) != 0)
        {
            SkippedShortFrames++;
            return;
        }

        if (current is long hp && hp >= 0)
        {
            _entities.HitPoints.Note(unchecked((int)entityId), timestamp, hp);
            UsefulHeal.NoteReading(unchecked((int)entityId), timestamp, hp);
        }
    }

    /// <summary>
    /// Login pet list (layout learned by SkeeveTV): u32 (a constant), varint n, n x (pet id, pet id, level)
    /// as u32, varint m, m x (pet id, souls) as u32, then sections that are ignored. A short or
    /// inconsistent frame changes nothing.
    /// </summary>
    private void DecodePetList(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        if (_pets is null)
        {
            return;
        }

        int p = 6;
        if (!TryReadVarint(frame, ref p, out long n) || n > 5000 || p + n * 12 > frame.Length)
        {
            return;
        }

        var levels = new List<(int Id, int Level)>((int)n);
        for (long i = 0; i < n; i++, p += 12)
        {
            uint first = BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]);
            uint second = BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 4)..]);
            uint level = BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 8)..]);
            if (first != second || level > 3)
            {
                return; // Not a pet list as we know it: ignore the whole frame.
            }

            levels.Add((unchecked((int)first), (int)level));
        }

        if (!TryReadVarint(frame, ref p, out long m) || m > 5000 || p + m * 8 > frame.Length)
        {
            return;
        }

        var souls = new List<(int Id, int Souls)>((int)m);
        for (long i = 0; i < m; i++, p += 8)
        {
            souls.Add((unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..])), unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 4)..]))));
        }

        _pets.ApplyList(levels, souls, timestamp);
    }

    /// <summary>Soul gains: opcode | n (u8) | n x (pet id u32, gained u32). Counts outside 1..999 are ignored.</summary>
    private void DecodePetSouls(ReadOnlySpan<byte> frame)
    {
        if (_pets is null || frame.Length < 3)
        {
            return;
        }

        int n = frame[2];
        if (frame.Length < 3 + n * 8)
        {
            return;
        }

        for (int i = 0; i < n; i++)
        {
            int p = 3 + i * 8;
            int gained = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 4)..]));
            if (gained is >= 1 and <= 999)
            {
                _pets.ApplySouls(unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..])), gained);
            }
        }
    }

    /// <summary>A pet's new level: opcode | 00 00 | pet id u32 | level u32 | rest ignored. The "pet obtained"
    /// frame (0x0990) has the same start (layout from SkeeveTV; no capture of ours holds one).</summary>
    private void DecodePetLevel(ReadOnlySpan<byte> frame)
    {
        if (_pets is null || frame.Length < 12)
        {
            return;
        }

        _pets.ApplyLevel(unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[4..])), unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[8..])));
    }

    /// <summary>
    /// Zone frame (layout learned by SkeeveTV): zone id u32 at 6; from 26 bytes on, the place the player stands at
    /// (x, y floats at 18 and 22) - after a login, a teleport or a loading screen. It has no entity: it is always the
    /// local player's, whatever their id (which a teleport changes). Shorter than 10 bytes or zone 0: ignored.
    /// </summary>
    private void DecodeZoneChange(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        if (_position is null || frame.Length < 10)
        {
            return;
        }

        int zoneId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[6..]));
        float? x = null, y = null;
        if (frame.Length >= 26)
        {
            x = BinaryPrimitives.ReadSingleLittleEndian(frame[18..]);
            y = BinaryPrimitives.ReadSingleLittleEndian(frame[22..]);
        }

        _position.NoteZone(zoneId, x, y, timestamp);
        if (zoneId > 0)
        {
            // A loading screen: what was around is gone, and the game announces what is around the new place again. A cube
            // of the last place left behind made "ghost" beeps (Stacy, 2026-10-17).
            _cubes?.Clear();
            _guards?.Clear();
            // The players in view too (the game never says they are gone): forgotten here, in the order of the frames, before the new place's arrive.
            _entities.ClearPlayersInView();
        }
    }

    /// <summary>Position frame (layout learned by SkeeveTV): opcode | entity varint | 03 | x f32 | y f32 | ... Sent
    /// for other players too (every one in the 2026-10-16 captures is another player's): only the local player's is
    /// taken, and none while the local player is not known for sure.</summary>
    private void DecodeLocalPosition(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (_position is null || !TryReadVarint(frame, ref p, out long entity) || frame.Length < p + 9 || frame[p] != 3
            || !_entities.IsSettledLocalPlayer(unchecked((int)entity)))
        {
            return;
        }

        _position.NotePosition(BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 1)..]), BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 5)..]), timestamp,
            frame.Length >= p + 13 ? BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 9)..]) : float.NaN);
    }

    /// <summary>Where x sits after the entity id in a movement frame (second byte 0x37), by its first byte; null for
    /// the 0x..37 frames that carry no position. Table by SkeeveTV (checked on his recordings: one entity's readings
    /// form paths at a few metres per second).</summary>
    private static int? MovementPositionOffset(int first) => first switch
    {
        0x1a or 0x1b or 0x1c or 0x1e or 0x20 or 0x28 or 0x29 => 2,
        0x1f or 0x2f => 1,
        _ => null,
    };

    /// <summary>Movement frame: opcode | entity varint | 1-2 bytes | x f32 | y f32 | ... Mostly other entities'; only
    /// the local player's (known for sure) moves the pet map.</summary>
    private void DecodeMovement(ReadOnlySpan<byte> frame, DateTime timestamp, int offset)
    {
        int p = 2;
        if (_position is null || !TryReadVarint(frame, ref p, out long entity) || frame.Length < p + offset + 8
            || !_entities.IsSettledLocalPlayer(unchecked((int)entity)))
        {
            return;
        }

        // 0x2837 / 0x2937 carry one byte before the place in flight (02, 04) and two on the ground (03 03, 07 03): an odd
        // first byte means a second one (2026-10-17 12:21:56 flight: the player's place at offset 1, 105836 / 176829).
        if (frame[1] is 0x37 && frame[0] is 0x28 or 0x29)
        {
            offset = (frame[p] & 1) != 0 ? 2 : 1;
        }

        _position.NotePosition(BinaryPrimitives.ReadSingleLittleEndian(frame[(p + offset)..]), BinaryPrimitives.ReadSingleLittleEndian(frame[(p + offset + 4)..]), timestamp,
            frame.Length >= p + offset + 12 ? BinaryPrimitives.ReadSingleLittleEndian(frame[(p + offset + 8)..]) : float.NaN);
    }

    /// <summary>The flight frame 0x2A37 (about 10 a second while flying): entity varint | 4 bytes | the velocity vx, vy, vz in
    /// cm/s (2026-10-17 flight: 613 / 766 between two places 0.5 s apart that moved 363 / 377 cm). Only the local player's,
    /// so the map's arrow can glide between two places (Aion2PlayerPosition.Predicted).</summary>
    private void DecodeFlight(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (_position is null || !TryReadVarint(frame, ref p, out long entity) || frame.Length < p + 4 + 8
            || !_entities.IsSettledLocalPlayer(unchecked((int)entity)))
        {
            return;
        }

        _position.NoteVelocity(BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 4)..]), BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 8)..]), timestamp);
    }

    /// <summary>
    /// Effect put on (0x2A38) or renewed (0x2B38) on an entity, layout by SkeeveTV: target varint | for "on": 01 | type
    /// byte | instance varint | effect id u32 | duration u32 | stays-on u32 | 8 bytes | caster varint | ... | x, y, z f32
    /// at the end. Those last 12 bytes are the CASTER's place, not the target's (2026-10-16 22:42:29: entity 42412's
    /// effect on the player ends in 42412's own position frame's place), so the frame moves the pet map only when the
    /// local player (known for sure) cast it - about once a second while fighting or buffing.
    /// </summary>
    private void DecodeEffectPlace(ReadOnlySpan<byte> frame, DateTime timestamp, bool renewed)
    {
        int p = 2;
        if (_position is null || !TryReadVarint(frame, ref p, out long target) || target is < 1 or > 10_000_000 || p + 2 > frame.Length)
        {
            return;
        }

        if (!renewed && frame[p++] != 1)
        {
            return;
        }

        p++; // type
        if (!TryReadVarint(frame, ref p, out _) || p + 20 > frame.Length)
        {
            return;
        }

        uint effect = BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]);
        p += 20;
        if (!TryReadVarint(frame, ref p, out long caster) || caster is < 1 or > 10_000_000 || effect is < 10 or > 2_999_999_999u
            || frame.Length - 12 <= p || !_entities.IsSettledLocalPlayer(unchecked((int)caster)))
        {
            return;
        }

        float z = BinaryPrimitives.ReadSingleLittleEndian(frame[^4..]);
        if (float.IsFinite(z) && Math.Abs(z) < 50_000)
        {
            _position.NotePosition(BinaryPrimitives.ReadSingleLittleEndian(frame[^12..]), BinaryPrimitives.ReadSingleLittleEndian(frame[^8..]), timestamp, z);
        }
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int position, out long value)
    {
        value = 0;
        for (int i = 0; i < 5 && position < data.Length; i++)
        {
            byte b = data[position++];
            value |= (long)(b & 0x7f) << (7 * i);
            if ((b & 0x80) == 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// "Another player appeared" frame: opcode | combat id (varint) | a few bytes | length-prefixed
    /// name (UTF-8). The same id is the actor id in damage frames, so this is what turns
    /// "Assassin #3562" into "Pencilgon". The local player never gets one (verified: in a five-member
    /// party, four nickname frames, for exactly the four others).
    /// </summary>
    private void DecodeVarintNickname(ReadOnlySpan<byte> frame)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long id))
        {
            return;
        }

        for (int k = p; k < Math.Min(frame.Length - 4, p + 24); k++)
        {
            // minLength 2: a two-letter player ("sh") has a frame like any other and stayed "Player #id" with the former minimum of 3.
            if (TryReadName(frame, k, out string name, minLength: 2))
            {
                _entities.Register((int)id, name);
                ReadSeenProfile(frame, (int)id, k + 1 + frame[k]);

                // The faction (SkeeveTV, MIT): the byte after the 4 bytes that follow the name is 1 for a player of an Elyos server, 2 for an Asmodian one.
                int factionAt = k + 1 + frame[k] + 4;
                _entities.NoteAppeared((int)id, factionAt < frame.Length && frame[factionAt] is 1 or 2 ? frame[factionAt] : 0, DateTime.Now);

                // The side of the Abyss matchup (found on 2026-11-14 in three Abyss recordings, 136 + 59 + 31 players): six bytes behind the name is 1 or 2. On Stacy's
                // recordings (his server 1303 fights on side 2) every player of 1303 carries 2 and every one of 1301, the enemies, 1 - but it is the side itself, not
                // "1 = enemy" (corrected 2026-11-29: for a character on side 1 his friends carry 1). Friend or foe is decided against the own side, see
                // Aion2EntityDirectory.IsHostilePlayer. It comes with the first sight of the player, long before any frame that names his server.
                int sideAt = k + 1 + frame[k] + 6;
                if (sideAt < frame.Length && frame[sideAt] is 1 or 2)
                {
                    _entities.NoteSide((int)id, frame[sideAt]);
                }

                // A player in a guild: further on, the frame carries server id (u16: 17 05 = 1303,
                // 18 05 = 1304 Kaisinel) | guild id (u32, non-zero) | 00 00 | the same server id |
                // the guild's length-prefixed name. Seen for all ten guilds of 71 nickname frames
                // (Krao Cave and Draupnir captures, 2026-10-02: HORDE, ElyosOrden, Insomnia,
                // Convèrgence, Freljord, DarkLegion...); a player without a guild has no such run,
                // and reading any "server id + name" pair there picked up garbage ("odd",
                // "jd47ddddep"). Remembered so the roster's leftover name is the player's, not the
                // guild's.
                for (int i = k + 1 + frame[k]; i + 11 < frame.Length; i++)
                {
                    int server = frame[i] | frame[i + 1] << 8;
                    if (server is >= 1000 and <= 9999 && frame[i + 8] == frame[i] && frame[i + 9] == frame[i + 1]
                        && (frame[i + 2] | frame[i + 3] | frame[i + 4] | frame[i + 5]) != 0 && frame[i + 6] == 0 && frame[i + 7] == 0
                        && TryReadName(frame, i + 10, out string other, minLength: 2) && other != name)
                    {
                        _entities.NoteNonPlayerName(other);
                        _entities.SetGuild((int)id, other);
                        break;
                    }
                }

                return;
            }
        }
    }

    /// <summary>
    /// "Player seen" frame: opcode | target id (varint) | skill id (u32) | the acting player's combat id
    /// (varint) | server id (u16) | length-prefixed name | optional length-prefixed guild. Every player
    /// who acts near you is announced this way. It used to be found by the server id 18 05 (1304,
    /// Europe - Kaisinel) in front of the name, so players of every other server were never named by
    /// it (seen: Aera of server 1303 on a Krao Cave capture, 2026-10-02); the fields are read in
    /// order now, whatever the server.
    /// </summary>
    private void DecodeAppearance(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long victim) || frame.Length < p + 4)
        {
            return;
        }

        // The same frame is the death notice (SkeeveTV, MIT): the first id is who died and the u32 the skill that did it (0 = nobody took the kill); the acting
        // player that follows is the killer. Kept for the score of the duels.
        int killingSkill = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]));
        if (killingSkill != 0 && victim is > 0 and <= 10_000_000)
        {
            int killerAt = p + 4;
            if (TryReadVarint(frame, ref killerAt, out long killerId) && killerId is > 0 and <= 10_000_000)
            {
                _kills.Add(new KillEvent(timestamp, (int)killerId, (int)victim, _entities.IsKnownPlayer((int)victim)));
                NoteRankKill(timestamp, (int)killerId, (int)victim, _entities.IsKnownPlayer((int)victim));
            }
        }

        p += 4;
        if (!TryReadVarint(frame, ref p, out long id) || id <= 0 || frame.Length < p + 3
            || !TryReadName(frame, p + 2, out string name, minLength: 2))
        {
            return;
        }

        _entities.Register((int)id, name);
        _entities.NoteServerOfId((int)id, frame[p] | frame[p + 1] << 8);
        if (TryReadName(frame, p + 3 + frame[p + 2], out string guild, minLength: 2) && guild != name)
        {
            _entities.SetGuild((int)id, guild);
            _entities.NoteNonPlayerName(guild);
        }
    }

    /// <summary>
    /// The local player's character record (verified against four sessions; its level climbs
    /// 10 -> 12 -> 13 -> 32 -> 33 across them, matching the character): opcode | combat id (varint) |
    /// a few bytes | length-prefixed name | <c>18 05</c> | class code (u32) | <c>01</c> | level (u32) |
    /// ... a long block ... | one entry per equipped item: item id (u32), <c>00</c>, slot index, <c>00</c>.
    /// Enchant level, stones and stats are not decoded (the enchant is not in the entry bytes).
    /// </summary>
    private void DecodeCharacter(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long id))
        {
            return;
        }

        for (int k = p; k < Math.Min(frame.Length - 12, p + 16); k++)
        {
            if (!TryReadName(frame, k, out string name, minLength: 2))
            {
                continue;
            }

            int after = k + 1 + frame[k];
            if (after + 11 > frame.Length || frame[after + 6] != 1)
            {
                continue;
            }

            // The two bytes after the name are the character's server id (18 05 = 1304, Europe -
            // Kaisinel; 17 05 = 1303 for a character of another EU server). They used to be required to
            // be 18 05, so the own record of anyone not on Kaisinel was never read; a plausible class
            // code (4 * class + faction bit, see Aion2SkillNames.ClassFromCode) checks the match instead.
            int classCode = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[(after + 2)..]));
            if (Aion2SkillNames.ClassFromCode(classCode) is null)
            {
                continue;
            }

            int level = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[(after + 7)..]));
            if (level is < 1 or > 200)
            {
                continue;
            }

            var equipment = new List<Aion2EquippedItem>();
            var seenSlots = new HashSet<int>();
            for (int q = after + 11; q + 8 <= frame.Length; q++)
            {
                int itemId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[q..]));
                if (frame[q + 4] == 0 && frame[q + 5] is >= 1 and <= 32 && frame[q + 6] == 0
                    && Aion2ItemCatalog.Find(itemId) is not null && seenSlots.Add(frame[q + 5]))
                {
                    equipment.Add(new Aion2EquippedItem(frame[q + 5], itemId));
                }
            }

            _entities.SetLocalCharacter(new Aion2CharacterInfo((int)id, name, classCode, level, equipment, timestamp,
                ServerId: BinaryPrimitives.ReadUInt16LittleEndian(frame[after..])));
            return;
        }
    }

    /// <summary>
    /// The full equipment list the game sends at login (verified against the in-game window: belt
    /// +4 and amulet +3 came out exactly): one entry per item - item id (u32), <c>01 00 00 00</c>,
    /// four zero bytes, <c>0b</c>, slot index, then a block of zeros whose first non-zero byte
    /// (within 24 bytes) is the enchant level. Entries carry more (stones, rolled stats) that is not
    /// decoded.
    /// </summary>
    private void DecodeEquipment(ReadOnlySpan<byte> frame)
    {
        var items = new List<Aion2EquippedItem>();
        var seen = new HashSet<int>();
        for (int p = 2; p + 14 < frame.Length; p++)
        {
            if (frame[p + 4] != 1 || frame[p + 5] != 0 || frame[p + 6] != 0 || frame[p + 7] != 0 || frame[p + 12] != 0x0b)
            {
                continue;
            }

            int itemId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]));
            int slot = frame[p + 13];
            if (Aion2ItemCatalog.Find(itemId) is null || !seen.Add(slot))
            {
                continue;
            }

            int enchant = 0;
            // The enchant sits 22-23 bytes after the slot index; the next non-zero byte of a plain
            // item only starts at 36 (an unrelated value), so the window stops before that.
            for (int k = p + 14; k < Math.Min(frame.Length, p + 14 + 24); k++)
            {
                if (frame[k] != 0)
                {
                    enchant = frame[k] <= 30 ? frame[k] : 0;
                    break;
                }
            }

            items.Add(new Aion2EquippedItem(slot, itemId, enchant));
        }

        if (items.Count > 0)
        {
            _entities.SetLocalEquipment(items.OrderBy(i => i.SlotIndex).ToList());
        }
    }

    /// <summary>
    /// The activated Daevanion nodes (login): opcode | board count (u8) | per board: board id (u32),
    /// node count (u8), that many node ids (u32 each; the board's start node is among them). The ids
    /// are the same numbers the game's node table uses (board 11 -> 110001...).
    /// </summary>
    private void DecodeDaevanion(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 3)
        {
            return;
        }

        int boardCount = frame[2];
        int p = 3;
        var boards = new List<Aion2DaevanionBoard>();
        for (int b = 0; b < boardCount; b++)
        {
            if (p + 5 > frame.Length)
            {
                return;
            }

            int boardId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]));
            int count = frame[p + 4];
            p += 5;
            if (p + count * 4 > frame.Length)
            {
                return;
            }

            var ids = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                ids.Add(unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + i * 4)..])));
            }

            p += count * 4;
            boards.Add(new Aion2DaevanionBoard(boardId, ids));
        }

        if (boards.Count > 0 && p == frame.Length)
        {
            _entities.SetLocalDaevanion(boards);
        }
    }

    /// <summary>
    /// The skill list sent at login: per entry the skill id (u32) followed by the total level, the
    /// trained base level and bonus bytes (total = base + bonuses, e.g. 12 = 10 + 2). Only entries
    /// whose id is a known skill are taken.
    /// </summary>
    private void DecodeSkills(ReadOnlySpan<byte> frame, DateTime timestamp, int opcode)
    {
        var skills = new List<Aion2SkillEntry>();
        var seen = new HashSet<int>();
        IReadOnlyDictionary<int, string> names = Aion2SkillNames.Load();
        for (int p = 4; p + 8 < frame.Length; p++)
        {
            int id = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]));
            if (id < 1_000_000 || frame[p - 1] != 0x01 && frame[p - 1] != 0x05 || !names.ContainsKey(id) || !seen.Add(id))
            {
                continue;
            }

            int level = frame[p + 4];
            int baseLevel = frame[p + 5];
            if (level is < 1 or > 60 || baseLevel > level)
            {
                continue;
            }

            skills.Add(new Aion2SkillEntry(id, level, baseLevel));
        }

        if (skills.Count > 0)
        {
            _entities.SetLocalSkills(skills);
            _entities.NoteSkillFrame(timestamp, opcode);
        }
    }

    /// <summary>
    /// One skill entry of the local player, sent at login and when a preset or a level changes (layouts by SkeeveTV, docs/protocol/skill-frames.md section 3,
    /// total = base + bonuses on 2635 of 2635 entries): 0x1338 = 01 | id u32 | 01 | id u32 | total level | base level | bonuses (20 bytes);
    /// 0x0F38 (a variant) = 01 | id u32 | total level | base level | bonuses (15 bytes). Updates that one skill in the directory; the rest of the list stays.
    /// </summary>
    private void DecodeSkillEntry(ReadOnlySpan<byte> frame, DateTime timestamp, int opcode, bool variant)
    {
        int idAt = 3, levelAt = variant ? 7 : 12;
        if (frame.Length < levelAt + 2 || frame[2] != 1 || !variant && frame[7] != 1)
        {
            return;
        }

        // 0x1338 names the skill twice (the same id in every frame seen); the second is the one taken.
        int id = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[(variant ? idAt : 8)..]));
        int level = frame[levelAt];
        int baseLevel = frame[levelAt + 1];
        if (id >= 1_000_000 && level == 0 && baseLevel == 0)
        {
            _entities.Power.NoteSkill(timestamp, id, 0); // all its points taken back: a cause of a power change, no entry of the skill list
            return;
        }

        if (id < 1_000_000 || level is < 1 or > 60 || baseLevel > level)
        {
            return;
        }

        _entities.UpdateLocalSkill(new Aion2SkillEntry(id, level, baseLevel), timestamp);
        _entities.NoteSkillFrame(timestamp, opcode);
    }

    /// <summary>A variant skill taken away (0x1038, layout by SkeeveTV): opcode | id u32.</summary>
    private void DecodeSkillRemoved(ReadOnlySpan<byte> frame, DateTime timestamp, int opcode)
    {
        if (frame.Length != 6)
        {
            return;
        }

        int id = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[2..]));
        if (id >= 1_000_000)
        {
            _entities.RemoveLocalSkill(id);
            _entities.NoteSkillFrame(timestamp, opcode);
        }
    }

    /// <summary>
    /// The game's acknowledgement of a skill the local player used (0x0138, layout by SkeeveTV, docs/protocol/skill-frames.md section 1; only ever sent
    /// for the player's own skills): opcode | 00 cc dd | skill u32. <c>00 00 00</c> = accepted; <c>00 cc 18</c> = refused with code cc (a key pressed during an
    /// animation, mostly). Anything else is left alone.
    /// </summary>
    private void DecodeSkillReceipt(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        if (frame.Length != 9 || frame[2] != 0)
        {
            return;
        }

        int skillId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[5..]));
        if (frame[3] == 0 && frame[4] == 0)
        {
            _entities.Own.NoteUse(timestamp, skillId, accepted: true, rejectCode: 0);
        }
        else if (frame[4] == 0x18)
        {
            _entities.Own.NoteUse(timestamp, skillId, accepted: false, rejectCode: frame[3]);
        }
    }

    /// <summary>
    /// A cast (0x0238, layout by SkeeveTV, docs/protocol/combat-frames.md): actor varint | 1 byte | skill u32 | sequence | aim flags | target varint, the
    /// windup's layout without its duration. Every actor casts with it; only the settled local player's is kept, for the target it names.
    /// </summary>
    private void DecodeOwnCast(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long actor) || actor is < 1 or > 10_000_000 || p + 7 > frame.Length)
        {
            return;
        }

        p += 1;
        int skillId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]));
        NoteDramataCast((int)actor, skillId, timestamp);
        if (!_entities.IsSettledLocalPlayer((int)actor))
        {
            return;
        }

        p += 4 + 2; // sequence, aim flags
        long target = 0;
        if (!TryReadVarint(frame, ref p, out target))
        {
            target = 0;
        }

        _entities.Own.NoteCast(timestamp, skillId, (int)Math.Clamp(target, 0, 10_000_000));
        _entities.NoteOwnAim((int)Math.Clamp(target, 0, 10_000_000));
    }

    /// <summary>
    /// The local player's whole stat table (0x4936, layout by SkeeveTV: opcode | 00 00 | varint n | n x (stat id u16 LE, value i32 LE) | 8 bytes; no entity,
    /// it is only ever the own character's). Sent at login, at every zone change and when an attribute moves, always whole (134 to 144 ids in 25 of Stacy's
    /// recordings, 2026-11-09 to 11-27) and with the parts the 0x4A36 updates never carry: 104 + 318 (accuracy), 430 (crit resist +), 116 + 312 (evasion) and
    /// the six main attributes (ids 1..6). It is the table the game's stat window is made from (Stacy, 2026-11-29: the forge's crit resist and accuracy
    /// were off without it). A table without the attributes is a stand-in the game puts on in some places (2026-11-27 11:24, 62 ids, 24 850 HP): it
    /// goes into the live table, never into the character's stat sheet. A frame that does not read to its last byte is ignored.
    /// </summary>
    private void DecodeStatSheet(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 4;
        if (frame.Length < 6 || frame[2] != 0 || frame[3] != 0 || !TryReadVarint(frame, ref p, out long count) || count is < 1 or > 1000 || frame.Length != p + count * 6 + 8)
        {
            return;
        }

        var values = new List<(int Id, int Value)>((int)count);
        for (long i = 0; i < count; i++, p += 6)
        {
            values.Add((BinaryPrimitives.ReadUInt16LittleEndian(frame[p..]), BinaryPrimitives.ReadInt32LittleEndian(frame[(p + 2)..])));
        }

        _entities.NoteStatSheet(timestamp, values);
    }

    /// <summary>
    /// The local player's stats (0x4A36, layout by SkeeveTV, docs/protocol/skill-frames.md section 4; all 5186 frames of his recordings read to their end):
    /// opcode | entity varint | count (1) | count x (stat id u16 LE, value i32 LE) | 8 bytes. The first frame after a login or a zone change is the whole table,
    /// later ones carry only what changed (70 % have no entry at all). Merged into the directory's table. A frame that does not read to its last byte,
    /// or is about another entity, is ignored.
    /// </summary>
    private void DecodeOwnStats(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long entity) || entity is < 1 or > 10_000_000 || p >= frame.Length)
        {
            return;
        }

        int count = frame[p++];
        if (count == 0 || frame.Length != p + count * 6 + 8)
        {
            return;
        }

        var changes = new List<(int Id, int Value)>(count);
        for (int i = 0; i < count; i++, p += 6)
        {
            changes.Add((BinaryPrimitives.ReadUInt16LittleEndian(frame[p..]), BinaryPrimitives.ReadInt32LittleEndian(frame[(p + 2)..])));
        }

        _entities.Power.NoteStats(timestamp, (int)entity, changes);

        // The whole table is the first frame after a login, often before the character is recognised: keep it until it is (2026-10-23, the table was
        // always partial and the comparison called missing stats different).
        if (_entities.IsSettledLocalPlayer((int)entity))
        {
            _entities.NoteLocalStats(timestamp, changes);
        }
        else
        {
            _entities.NotePendingStats((int)entity, timestamp, changes);
        }
    }

    /// <summary>
    /// A debuff put on (0x2A38) or renewed (0x2B38) on a player by a non-player (monster, boss): kept for the healers' cleanse mark (<see cref="Aion2PartyDebuffs"/>).
    /// Same layout as <see cref="DecodeOwnEffect"/>: target varint | for "on": 01 | type | instance varint | effect id u32 | duration u32 | stays-on u32 | 8 bytes | caster varint.
    /// </summary>
    private void DecodePartyDebuff(ReadOnlySpan<byte> frame, DateTime timestamp, bool renewed)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long target) || target is < 1 or > 10_000_000 || p + 2 > frame.Length || !_entities.IsKnownPlayer((int)target))
        {
            return;
        }

        if (!renewed && frame[p++] != 1)
        {
            return;
        }

        p++; // type
        if (!TryReadVarint(frame, ref p, out long instance) || p + 20 > frame.Length)
        {
            return;
        }

        uint effect = BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]);
        uint duration = BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 4)..]);
        uint stays = BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 8)..]);
        p += 20;
        if (!TryReadVarint(frame, ref p, out long caster) || caster is < 1 or > 10_000_000 || effect is < 10 or > 2_999_999_999u || _entities.IsKnownPlayer((int)caster))
        {
            return;
        }

        _entities.Debuffs.NoteOn(timestamp, (int)target, (int)instance, effect, stays != 0 ? -1 : (int)Math.Min(duration, 86_400_000u));
        if (!renewed)
        {
            NoteDramataEffect(effect, (int)target, timestamp);
        }
    }

    // Dying Dramata's Nest (patch of 23 December 2026, Stacy's hard runs of that day): three mechanics have no windup frame of their own.
    // The link is an effect on two players (16053771 on one, 16053772 on the other, 10 s at most, damage every 0.6 to 0.9 s) until they break it
    // (16053770); each of them then carries 16053712 or 16053714 and must take its bubble within 3 s (who did not took 22,500, 14:24:43).
    // The eggs left at the end of Durvati's cast 1604330 hatch about 7.6 s after it began: 2921009 the small ones (they break the pillars), 2921011 the big ones.
    private int _nayatman, _durvati;

    private void NoteDramataSpawn(int entity, int npcId, DateTime timestamp)
    {
        if (npcId is 2300154 or 2310508 or 2300508)
        {
            _nayatman = entity;
        }
        else if (npcId is 2300155 or 2310509 or 2300509)
        {
            _durvati = entity;
        }
        else if (npcId == 2921009 && _durvati != 0)
        {
            _entities.Casts.NoteShown(new CastNotice(_durvati, Ui.BossCastBarData.DramataHatch, 0, timestamp, 8000), _entities.LocalPlayerId, TimeSpan.FromSeconds(20));
        }
    }

    /// <summary>Two casts of the nest's bosses that only the cast frame (0x0238) tells: Durvati's Draupnir (1604140: the waves 1604145 leave 1.5 s later and
    /// hit from +2.9 to +4.4 s) and Nayatman's link (1605370, up to 2.3 s before the effect is on the two players).</summary>
    private void NoteDramataCast(int actor, int skill, DateTime timestamp)
    {
        if (skill == 1604140)
        {
            _entities.Casts.NoteWindup(new CastNotice(actor, skill, 0, timestamp, 1600));
        }
        else if (skill == 1605370)
        {
            _nayatman = actor;
            _entities.Casts.NoteShown(new CastNotice(actor, Ui.BossCastBarData.DramataLink, 0, timestamp, 12_000), _entities.LocalPlayerId, TimeSpan.FromSeconds(4));
        }
    }

    private void NoteDramataEffect(uint effect, int target, DateTime timestamp)
    {
        if (_nayatman == 0)
        {
            return;
        }

        switch (effect)
        {
            case 16053771 or 16053772:
                _entities.Casts.NoteShown(new CastNotice(_nayatman, Ui.BossCastBarData.DramataLink, target, timestamp, 10_000), _entities.LocalPlayerId, TimeSpan.FromSeconds(4));
                break;
            case 16053770 or 16053712 or 16053714:
                _entities.Casts.EndShown(Ui.BossCastBarData.DramataLink); // the bubble has no call: it always follows the link (Stacy, 2026-12-25: « le reste on sait quand même »)
                break;
        }
    }

    /// <summary>Effects that ended on an entity (0x2C38, layout in <see cref="DecodeOwnEffectEnd"/>): the cleanse mark goes as soon as the debuff does.</summary>
    private void DecodePartyEffectEnd(ReadOnlySpan<byte> frame)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long target) || target is < 1 or > 10_000_000 || p >= frame.Length)
        {
            return;
        }

        int count = frame[p++];
        if (count is < 1 or > 64)
        {
            return;
        }

        var ended = new List<int>(count);
        for (int i = 0; i < count && p < frame.Length; i++)
        {
            int type = frame[p++];
            if (!TryReadVarint(frame, ref p, out long instance) || p >= frame.Length)
            {
                break;
            }

            ended.Add((int)instance);
            p += 1; // reason
            if (type == 7)
            {
                if (!TryReadVarint(frame, ref p, out _) || p + 8 > frame.Length)
                {
                    break;
                }

                p += 8;
            }
            else if (type != 0)
            {
                break;
            }
        }

        if (ended.Count > 0)
        {
            _entities.Debuffs.NoteEnd((int)target, ended);
        }
    }

    /// <summary>
    /// An effect put on (0x2A38) or renewed (0x2B38) on the local player, for the dummy test (layout by SkeeveTV, see <see cref="DecodeEffectPlace"/>): target varint |
    /// for "on": 01 | type | instance varint | effect id u32 | duration u32 | stays-on u32 | 8 bytes. Effects on anybody else are not kept.
    /// </summary>
    /// <summary>The scripted 9,999,999 a player gets from himself (see DecodeDamage).</summary>
    internal const int SelfStrikeSkill = 9971;

    /// <summary>REPLAY_NPCS=1: every monster the game announces, with the time.</summary>
    private static readonly bool LogNpcs = Environment.GetEnvironmentVariable("REPLAY_NPCS") == "1";

    /// <summary>REPLAY_OPCODES=8E56,038C (or *): the raw frames of these opcodes, to look up what an action in the game sent.</summary>
    private static readonly string LogOpcodes = Environment.GetEnvironmentVariable("REPLAY_OPCODES") ?? "";

    /// <summary>Replay only (REPLAY_TICKETS=1): prints the ticket counters as the game sends them, to name a new one.</summary>
    internal static bool LogTickets = Environment.GetEnvironmentVariable("REPLAY_TICKETS") == "1";

    /// <summary>Replay only (REPLAY_SELFDEBUFF=1): prints each debuff the crowd-control alert sees.</summary>
    internal static bool TraceSelfDebuffs = Environment.GetEnvironmentVariable("REPLAY_SELFDEBUFF") == "1";

    private void DecodeOwnEffect(ReadOnlySpan<byte> frame, DateTime timestamp, bool renewed)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long target) || target is < 1 or > 10_000_000 || p + 2 > frame.Length || !_entities.IsSettledLocalPlayer((int)target))
        {
            return;
        }

        if (!renewed && frame[p++] != 1)
        {
            return;
        }

        p++; // type
        if (!TryReadVarint(frame, ref p, out long instance) || p + 20 > frame.Length)
        {
            return;
        }

        uint effect = BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]);
        if (effect is < 10 or > 2_999_999_999u)
        {
            return;
        }

        if (!renewed)
        {
            // duration u32 | stays-on u32 | 8 bytes | caster varint: the crowd-control alert (any caster but the player himself)
            uint duration = BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 4)..]);
            uint stays = BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 8)..]);
            int q = p + 20;
            bool fromSelf = TryReadVarint(frame, ref q, out long caster) && caster > 0 && _entities.IsLocalPlayer((int)caster);
            _entities.SelfDebuffs.NoteOn(timestamp, (int)instance, effect, duration, stays != 0, fromSelf);
            if (TraceSelfDebuffs && stays == 0 && !fromSelf && Aion2PartyDebuffs.IsDebuff(effect))
            {
                Console.WriteLine($"selfdebuff {timestamp:HH:mm:ss.fff} effect {effect} {Aion2PartyDebuffs.NameOf(effect)} {duration} ms caster {caster} {(_entities.NameFor((int)caster) ?? "?")}");
            }
        }

        _entities.Own.NoteEffectOn(timestamp, (int)instance, (int)Math.Min(effect, int.MaxValue), renewed);
    }

    /// <summary>
    /// Effects that ended on an entity (0x2C38, layout by SkeeveTV, docs/protocol/combat-frames.md): target varint | count (1) | per effect: type (0 or 7) | instance
    /// varint | reason (1) | for type 7: by varint, skill u32, 4 bytes. Taken for the local player when the frame reads to its last byte; the effect is found
    /// by its instance, as put on.
    /// </summary>
    private void DecodeOwnEffectEnd(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long target) || target is < 1 or > 10_000_000 || p >= frame.Length || !_entities.IsSettledLocalPlayer((int)target))
        {
            return;
        }

        int count = frame[p++];
        if (count is < 1 or > 64)
        {
            return;
        }

        var ended = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            if (p >= frame.Length)
            {
                return;
            }

            int type = frame[p++];
            if (!TryReadVarint(frame, ref p, out long instance) || p >= frame.Length)
            {
                return;
            }

            p += 1; // reason
            if (type == 7)
            {
                if (!TryReadVarint(frame, ref p, out _) || p + 8 > frame.Length)
                {
                    return;
                }

                p += 8;
            }
            else if (type != 0)
            {
                return;
            }

            ended.Add((int)instance);
        }

        if (p != frame.Length)
        {
            return;
        }

        foreach (int instance in ended)
        {
            _entities.Own.NoteEffectEnd(timestamp, instance);
        }

        _entities.SelfDebuffs.NoteEnd(ended);
    }

    /// <summary>
    /// What a "player appeared" frame says about the player after the name: a class code
    /// (<c>4 * class id + faction bit</c>, see <see cref="Aion2SkillNames.ClassFromCode"/>) and the
    /// visible equipment, entries of item id (u32), <c>00</c>, slot index (1-12), <c>00</c>.
    /// </summary>
    private void ReadSeenProfile(ReadOnlySpan<byte> frame, int id, int afterName)
    {
        if (afterName + 4 > frame.Length)
        {
            return;
        }

        int code = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[afterName..]));
        // In the 1 against 1 arena the low bits of the code are not a faction (2026-11-24 captures: class code 7 = class 1 with bits 3, class code 16 = class 4 with bits 0; the real power sits at the
        // usual place, 207106 and 202984 against the own 206720): the class is kept whatever the bits, the faction only when they say Elyos or Asmodian
        // 4 codes per class (4 * class id + 1..4, the official pcId order): a code that is a multiple of 4 is the LAST of its class, not the first of the next (04/12/2026: an Assassin, code 20, was shown as a Spiritmaster)
        int classOfCode = code % 4 == 0 ? (code - 1) / 4 : code / 4;
        int? classId = Aion2SkillNames.IsClassId(classOfCode) && code > 0 && (code % 4 is 1 or 2 || code < 40) ? classOfCode : null;
        int? faction = classId is null || code % 4 is not (1 or 2) ? null : code % 4;

        var gear = new List<Aion2EquippedItem>();
        var slots = new HashSet<int>();
        for (int q = afterName + 4; q + 8 <= frame.Length; q++)
        {
            int itemId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(frame[q..]));
            if (frame[q + 4] == 0 && frame[q + 5] is >= 1 and <= 12 && frame[q + 6] == 0
                && Aion2ItemCatalog.Find(itemId) is not null && slots.Add(frame[q + 5]))
            {
                gear.Add(new Aion2EquippedItem(frame[q + 5], itemId));
            }
        }

        int? power = ReadSeenCombatPower(frame);
        if (classId is not null || gear.Count > 0 || power is not null)
        {
            _entities.SetSeenProfile(id, new Aion2SeenProfile(classId, faction, gear.OrderBy(g => g.SlotIndex).ToList(), power));
        }
    }

    /// <summary>
    /// The combat power of a "player appeared" frame (SkeeveTV, MIT): a 4-byte number nine bytes before the end of the frame (ten in one case seen), read where
    /// it is plausible (20,000 to 4,000,000). In the 10 against 10 arena it is the same fixed 397228 for everybody. Null when no position fits.
    /// </summary>
    private static int? ReadRosterCombatPower(ReadOnlySpan<byte> frame, int afterName)
    {
        // SkeeveTV (MIT): 16 bytes behind the end of the name is a 04, then the number as a u32; one byte further when a marker byte sits in between.
        foreach (int offset in stackalloc[] { 16, 17 })
        {
            int marker = afterName + offset;
            if (marker + 5 > frame.Length || frame[marker] != 0x04)
            {
                continue;
            }

            uint value = BinaryPrimitives.ReadUInt32LittleEndian(frame[(marker + 1)..]);
            if (value is >= 5_000 and <= 4_000_000)
            {
                return (int)value;
            }
        }

        return null;
    }

    private static int? ReadSeenCombatPower(ReadOnlySpan<byte> frame)
    {
        foreach (int back in stackalloc[] { 9, 10, 8, 11 })
        {
            int at = frame.Length - back;
            if (at < 0 || at + 4 > frame.Length)
            {
                continue;
            }

            uint value = BinaryPrimitives.ReadUInt32LittleEndian(frame[at..]);
            if (value is >= 20_000 and <= 4_000_000)
            {
                return (int)value;
            }
        }

        return null;
    }

    /// <summary>
    /// The party roster (0x0297, re-sent every few seconds while in a party; 0x0197 is a list of
    /// other parties). Each member: server id (u16) | length-prefixed name | a small u32 (not the class
    /// code of the other frames: 32 for a Cleric, 24 for an Elementalist) | level (u32). Found by that shape rather than by the server id 18 05 (Kaisinel) it used to require,
    /// which missed every member of another server - verified on three captures (2026-10-02):
    /// Psefon 30, Boulenbouche 45, Daidai 31, ScareNight, Destinyy 30, across servers 1303 and 2301.
    /// The party list of 0x0297 also tells which players are in the local player's group.
    /// <summary>A monster's stagger bar: opcode | entity (varint) | 03 01 | max (u32) | current (u32) | 1 byte - or | 00 03 when it breaks.</summary>
    private void DecodeStagger(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long entity) || entity is < 1 or > 10_000_000 || p + 2 > frame.Length)
        {
            return;
        }

        if (frame[p] == 3 && frame[p + 1] == 1 && frame.Length >= p + 10)
        {
            uint max = BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 2)..]);
            uint current = BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 6)..]);
            if (max is > 0 and <= 1_000_000 && current <= max)
            {
                _entities.Stagger.Note(new StaggerReading(timestamp, (int)entity, (int)current, (int)max, false));
            }
        }
        else if (frame[p] == 0 && frame[p + 1] == 3)
        {
            _entities.Stagger.Note(new StaggerReading(timestamp, (int)entity, 0, 0, true));
        }
    }

    /// </summary>
    /// <summary>
    /// The party list <c>0x0092</c>: per member a record with a 36-character id string, then <c>server u16 (17 05 = 1303) | name length u8 | name | class code u32</c>, then the legion
    /// name and the rest. Only the names are read: they make the party, so the Group tab and the PvP tab know who belongs to it (the meter showed the player alone,
    /// 2026-10-29: "je ne vois que moi dans l'onglet"). A frame whose records give no name leaves the party as it was.
    /// </summary>
    private void DecodePartyList(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        var members = new List<string>();
        for (int i = 2; i + 3 < frame.Length; i++)
        {
            // the member's server (u16) in front of his name: 17 05 is Vaizel (1303), 27 05 Ariel's 1319... Only 17 05 was read, so
            // in a group of several servers everyone else was missed (Stacy, 2026-12-10: "on peut pas analyser les gens" before a fight)
            int server = BinaryPrimitives.ReadUInt16LittleEndian(frame[i..]);
            if (server is < 1000 or > 9999 || !TryReadName(frame, i + 2, out string name, minLength: 2))
            {
                continue;
            }

            int after = i + 3 + frame[i + 2];
            if (after + 4 > frame.Length || BinaryPrimitives.ReadUInt32LittleEndian(frame[after..]) is 0 or > 80)
            {
                continue;
            }

            if (!members.Contains(name))
            {
                members.Add(name);
                _entities.NoteRosterName(name);
                _entities.NoteRosterServer(name, server);
            }

            i = after + 3;
        }

        if (members.Count > 0)
        {
            _entities.NoteParty(members, timestamp);
        }
    }

    private void DecodeRoster(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        var members = new List<string>();
        for (int i = 2; i + 1 < frame.Length; i++)
        {
            if (!TryReadName(frame, i, out string name, minLength: 2))
            {
                continue;
            }

            // The length prefix counts bytes: "Azaëde" is 6 characters and 7 bytes, and counting
            // characters dropped every accented member from the party (Canyon Urugugu, 2026-10-03).
            int after = i + 1 + frame[i];
            if (after + 8 > frame.Length || frame[after + 1] != 0 || frame[after + 2] != 0 || frame[after + 3] != 0
                || frame[after + 5] != 0 || frame[after + 6] != 0 || frame[after + 7] != 0)
            {
                continue;
            }

            int level = frame[after + 4];
            if (frame[after] == 0 || level is < 1 or > 60)
            {
                continue;
            }

            members.Add(name);
            _entities.NoteRosterName(name);
            // the member's server, the u16 just before his name (1303 Vaizel...): Aion 2 Forge's group page reads the right character with it
            if (frame[0] == 0x02 && frame[1] == 0x97 && i >= 4)
            {
                _entities.NoteRosterServer(name, BinaryPrimitives.ReadUInt16LittleEndian(frame[(i - 2)..]));
            }

            if (frame[0] == 0x02 && frame[1] == 0x97 && Aion2SkillNames.ClassFromRosterCode(frame[after]) is string className)
            {
                _entities.NotePartyClass(name, className);
            }

            if (frame[0] == 0x02 && frame[1] == 0x97 && ReadRosterCombatPower(frame, after) is int rosterPower)
            {
                _entities.NotePartyPower(name, rosterPower);
            }

            i = after + 7;
        }

        if (frame[0] == 0x02 && frame[1] == 0x97 && members.Count > 0)
        {
            _entities.NoteParty(members, timestamp);
        }
    }

    /// <summary>A plausible character name at <paramref name="at"/>: a length byte (3-24) followed
    /// by that many UTF-8 bytes that are all letters or digits (no spaces, no control bytes).</summary>
    private static bool TryReadName(ReadOnlySpan<byte> frame, int at, out string name, int minLength = 3)
    {
        name = "";
        if (at >= frame.Length)
        {
            return false;
        }

        int length = frame[at];
        if (length < minLength || length > 24 || at + 1 + length > frame.Length)
        {
            return false;
        }

        string candidate;
        try
        {
            candidate = new UTF8Encoding(false, true).GetString(frame.Slice(at + 1, length));
        }
        catch (ArgumentException)
        {
            return false;
        }

        foreach (char c in candidate)
        {
            if (!char.IsLetterOrDigit(c))
            {
                return false;
            }
        }

        name = candidate;
        return true;
    }

    private void DecodeNickname(ReadOnlySpan<byte> frame, IReadOnlyDictionary<string, FieldSpec> fields, bool littleEndian)
    {
        if (TryReadInt(frame, fields, "objectId", littleEndian, out long objectId)
            && TryReadString(frame, fields, "name", littleEndian, out string? name) && name.Length > 0)
        {
            _entities.Register((int)objectId, name);
        }
    }

    private void DecodeKill(ReadOnlySpan<byte> frame, DateTime timestamp, IReadOnlyDictionary<string, FieldSpec> fields, bool littleEndian)
    {
        if (!TryReadInt(frame, fields, "victimId", littleEndian, out long victimId))
        {
            return;
        }

        int? killer = TryReadInt(frame, fields, "killerId", littleEndian, out long killerId) ? (int)killerId : null;
        bool victimIsPlayer = TryReadInt(frame, fields, "victimIsPlayer", littleEndian, out long flag) ? flag != 0 : victimId > 0;
        _kills.Add(new KillEvent(timestamp, killer, (int)victimId, victimIsPlayer));
        NoteRankKill(timestamp, killer, (int)victimId, victimIsPlayer);
    }

    /// <summary>A player killed by the local player or one of their summons: the ranking points that follow are that kill's (Aion2RankPoints).
    /// The own id is the one of this moment (it changes with the zone: the 2026-12-08 recording had 14224 at the kills, 12421 at the end).</summary>
    private void NoteRankKill(DateTime timestamp, int? killer, int victim, bool victimIsPlayer)
    {
        int own = _entities.LocalPlayerId;
        if (!victimIsPlayer || killer is not int k || own <= 0 || (k != own && _entities.SummonOwnerOf(k) != own))
        {
            return;
        }

        string? className = _entities.SeenProfileOf(victim) is { ClassId: int classId } ? Aion2SkillNames.ClassFromCode(classId * 4 + 1) : null;
        Aion2RankPoints.NoteOwnKill(timestamp, _entities.NameFor(victim), className);
    }

    private void DecodeAvoid(ReadOnlySpan<byte> frame, DateTime timestamp, IReadOnlyDictionary<string, FieldSpec> fields, bool littleEndian)
    {
        if (!TryReadInt(frame, fields, "sourceId", littleEndian, out long sourceId)
            || !TryReadInt(frame, fields, "targetId", littleEndian, out long targetId)
            || !TryReadInt(frame, fields, "kind", littleEndian, out long kind))
        {
            return;
        }

        AvoidKind avoidKind = kind switch { 1 => AvoidKind.Parry, 2 => AvoidKind.Block, 3 => AvoidKind.Resist, _ => AvoidKind.Dodge };
        _avoids.Add(new AvoidEvent(timestamp, (int)sourceId, (int)targetId, avoidKind));
    }

    private static bool TryReadInt(ReadOnlySpan<byte> frame, IReadOnlyDictionary<string, FieldSpec> fields, string name, bool littleEndian, out long value)
    {
        value = 0;
        if (!fields.TryGetValue(name, out FieldSpec? spec) || frame.Length < spec.Offset + spec.Size)
        {
            return false;
        }

        value = spec.Signed ? ReadSigned(frame, spec, littleEndian) : (long)ReadUnsigned(frame, spec, littleEndian);
        return true;
    }

    private static bool TryReadString(ReadOnlySpan<byte> frame, IReadOnlyDictionary<string, FieldSpec> fields, string name, bool littleEndian, out string value)
    {
        value = "";
        if (!fields.TryGetValue(name, out FieldSpec? spec) || frame.Length < spec.Offset + 2)
        {
            return false;
        }

        // Default: 2-byte character count followed by UTF-16LE; "utf8z" = zero-terminated UTF-8.
        if (string.Equals(spec.Encoding, "utf8z", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<byte> tail = frame[spec.Offset..];
            int end = tail.IndexOf((byte)0);
            value = Encoding.UTF8.GetString(end < 0 ? tail : tail[..end]);
            return true;
        }

        int chars = littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(frame[spec.Offset..]) : BinaryPrimitives.ReadUInt16BigEndian(frame[spec.Offset..]);
        int start = spec.Offset + 2;
        if (chars > 512 || frame.Length < start + chars * 2)
        {
            return false;
        }

        value = Encoding.Unicode.GetString(frame.Slice(start, chars * 2));
        return true;
    }

    private static ulong ReadUnsigned(ReadOnlySpan<byte> frame, FieldSpec spec, bool littleEndian)
    {
        ReadOnlySpan<byte> bytes = frame.Slice(spec.Offset, spec.Size);
        return spec.Size switch
        {
            1 => bytes[0],
            2 => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes),
            4 => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes),
            _ => littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : BinaryPrimitives.ReadUInt64BigEndian(bytes),
        };
    }

    private static long ReadSigned(ReadOnlySpan<byte> frame, FieldSpec spec, bool littleEndian)
    {
        ReadOnlySpan<byte> bytes = frame.Slice(spec.Offset, spec.Size);
        return spec.Size switch
        {
            1 => (sbyte)bytes[0],
            2 => littleEndian ? BinaryPrimitives.ReadInt16LittleEndian(bytes) : BinaryPrimitives.ReadInt16BigEndian(bytes),
            4 => littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(bytes) : BinaryPrimitives.ReadInt32BigEndian(bytes),
            _ => littleEndian ? BinaryPrimitives.ReadInt64LittleEndian(bytes) : BinaryPrimitives.ReadInt64BigEndian(bytes),
        };
    }

    /// <summary>"An env object appears" (0x3436): entity varint, 2 bytes, env id u32, x and y floats - only the Hidden Cubes are
    /// kept (Aion2HiddenCubes). Layout as SkeeveTV reads it, checked on the 2026-10-10 recording (cube 1200039 at -110539, -90642).</summary>
    private void DecodeEnvSpawn(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (_cubes is null || !TryReadVarint(frame, ref p, out long entityId) || frame.Length < p + 18)
        {
            return;
        }

        long envId = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 2)..]);
        float x = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 6)..]);
        float y = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 10)..]);
        float z = frame.Length >= p + 18 ? System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(frame[(p + 14)..]) : float.NaN;
        _cubes.NoteSpawn(unchecked((int)entityId), envId, x, y, timestamp, z);
    }

    /// <summary>"An NPC is gone" (0x4236): entity varint, then two bytes. A cast it was winding up is over.</summary>
    private void DecodeNpcRemove(ReadOnlySpan<byte> frame)
    {
        int p = 2;
        if (TryReadVarint(frame, ref p, out long entityId))
        {
            _guards?.NoteRemoved(unchecked((int)entityId));
            _entities.Casts.NoteGone(unchecked((int)entityId));
        }
    }

    /// <summary>
    /// A skill being wound up (0x0938), layout by SkeeveTV (Aion-DPS-Meter, MIT; verified there on two debug recordings,
    /// 2026-10-12: 404 frames read to their end, the damage of the same skill by the same caster follows ~0.6 s after the
    /// cast has ended): opcode | caster (varint) | 1 byte | skill id (u32 LE) | 1 byte | aim flags (1) | target (varint) |
    /// facing (f32, degrees) | if aim flags &amp; 2: x, y, z (f32) | cast time in ms (varint) | tail. Stacy's recordings agree:
    /// the 2026-10-02 Krao Cave and Canyon Urugugu runs and the 2026-10-05 21:11 one hold 500+ of them, Ultimate Berk's,
    /// Guardian Captain Raur's and Divine Auldor's among them (SelfCheckBossCast).
    /// </summary>
    private void DecodeWindup(ReadOnlySpan<byte> frame, DateTime timestamp)
    {
        int p = 2;
        if (!TryReadVarint(frame, ref p, out long actor) || actor is < 1 or > 10_000_000 || p + 8 > frame.Length)
        {
            return;
        }

        p += 1;
        uint skill = BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]);
        p += 4;
        if (skill is < 1 or > 300_000_000)
        {
            return;
        }

        byte aimFlags = frame[p + 1];
        p += 2;
        if (!TryReadVarint(frame, ref p, out long target) || target is < 0 or > 10_000_000 || p + 4 > frame.Length)
        {
            return;
        }

        float facing = BinaryPrimitives.ReadSingleLittleEndian(frame[p..]);
        p += 4;
        if (!float.IsFinite(facing) || Math.Abs(facing) > 720)
        {
            return;
        }

        if ((aimFlags & 2) != 0)
        {
            if (p + 12 > frame.Length)
            {
                return;
            }

            p += 12; // where the skill is aimed: not used by the bar
        }

        if (!TryReadVarint(frame, ref p, out long ms) || ms is < 50 or > 120_000)
        {
            return;
        }

        _entities.Casts.NoteWindup(new CastNotice((int)actor, (int)skill, (int)target, timestamp, (int)ms));
    }

    /// <summary>"An env object is gone" (0x3536): entity varint, then a reason.</summary>
    private void DecodeEnvRemove(ReadOnlySpan<byte> frame)
    {
        int p = 2;
        if (_cubes is not null && TryReadVarint(frame, ref p, out long entityId))
        {
            _cubes.NoteRemoved(unchecked((int)entityId));
        }
    }
}
