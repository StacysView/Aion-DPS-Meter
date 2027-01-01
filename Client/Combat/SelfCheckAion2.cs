using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using AionDPS.Aion2;
using AionDPS.Aion2.Capture;
using AionDPS.Aion2.Protocol;
using AionDPS.Combat.Sources;
using AionDPS.Data;
using AionDPS.Ui;

namespace AionDPS.Combat;

/// <summary>
/// Self-checks for the combat-source seam and the Aion 2 machinery that can be verified without
/// a running game: the Chat.log source must behave exactly like the parser it wraps, TCP
/// reassembly must survive reordering and retransmission, and the data-driven decoder must turn a
/// synthetic protocol description into the right events. Run from SelfCheck.Run().
/// </summary>
public static class SelfCheckAion2
{
    public static bool Run()
    {
        bool ok = true;
        ok &= RunCombatSourceSeamScenario();
        ok &= RunTcpReassemblerScenario();
        ok &= RunBigLoginBundleScenario();
        ok &= RunAion2ProtocolScenario();
        ok &= RunPlayerClass();
        ok &= RunAion2RealCaptureScenario();
        ok &= RunAion2BundleScenario();
        ok &= RunAion2NoDamageFrameScenario();
        ok &= RunAion2SummonOwnerScenario();
        ok &= RunAion2NamedSummonScenario();
        ok &= RunAion2GuildScenario();
        ok &= RunAion2PartyByClassScenario();
        ok &= RunAion2PartyLeftScenario();
        ok &= RunAion2AccentAndLeftoverSummonScenario();
        ok &= RunAion2SpiritBasicAttackScenario();
        ok &= RunAion2ShieldIsNoSummonScenario();
        ok &= RunAion2TwoSorcerersScenario();
        ok &= RunAion2StrangerSummonScenario();
        ok &= RunAion2ReusedIdSpawnScenario();
        ok &= RunAion2DotTickScenario();
        ok &= RunAion2ShieldShareScenario();
        ok &= RunAion2RegenerationHealScenario();
        ok &= RunAion2HiddenCubeScenario();
        ok &= RunAion2FlightPositionScenario();
        ok &= RunAion2LongBoostFieldScenario();
        ok &= RunAion2HitPointsScenario();
        ok &= RunAion2RetrySplitScenario();
        ok &= RunHpCheckScenario();
        ok &= RunAion2BossSelfHealScenario();
        ok &= RunAion2DebuffHitsScenario();
        ok &= RunAion2UsefulHealScenario();
        ok &= RunBossFightScenario();
        ok &= RunDeathsScenario();
        ok &= RunAion2SoloLocalNameScenario();
        ok &= RunAion2NamesScenario();
        ok &= RunAion2MidStreamScenario();
        ok &= RunAion2CharacterScenario();
        ok &= RunAion2LocalIdMovedScenario();
        ok &= RunAion2LoginListsScenario();
        ok &= RunAion2CharacterStoreScenario();
        ok &= RunAion2SeenProfileScenario();
        ok &= RunAion2ArenaProfileScenario();
        ok &= RunAion2BossSpawnScenario();
        ok &= RunClassCatalogScenario();
        ok &= RunSkillNameLanguageScenario();
        ok &= RunSettingsMigrationScenario();
        ok &= RunAion2PetCatalogScenario();
        ok &= RunAion2PetZonesScenario();
        ok &= RunAion2PetCollectionScenario();
        ok &= RunAion2PetLevelRaisedScenario();
        ok &= RunPetsViewScenario();
        ok &= RunAion2WorldMapsScenario();
        ok &= RunAion2PlayerPositionScenario();
        ok &= RunPetTrackerViewScenario();
        ok &= RunPetShopScenario();
        ok &= RunPetTiersAndCubeWayScenario();
        return ok;
    }

    /// <summary>
    /// A shop tab frame (0x9156) in SkeeveTV's layout (MIT): opcode, tab byte, five bytes, then offers of offer id u32,
    /// item id u32, quantity u64 (1), discount class u8, 0x5d, price before u64, price after u64. The built frames drive the state machine; the real ones of 2026-10-17 19:58:39 pin the layout. Built because neither
    /// SkeeveTV's repository nor Stacy's recordings held a shop frame at first, so this one is built from his
    /// documented layout with real shop item ids of pets.json, to cover tabs and offers the real ones lack.
    /// </summary>
    private static string ShopTabFrame(byte tab, params (uint Item, long Price)[] offers)
    {
        var frame = new List<byte> { 0x91, 0x56, tab, 0x00, 0x00, 0x00, 0x00, (byte)offers.Length };
        uint offerId = 7001;
        foreach ((uint item, long price) in offers)
        {
            var offer = new byte[34];
            BinaryPrimitives.WriteUInt32LittleEndian(offer, offerId++);
            BinaryPrimitives.WriteUInt32LittleEndian(offer.AsSpan(4), item);
            BinaryPrimitives.WriteUInt64LittleEndian(offer.AsSpan(8), 1);
            offer[16] = 0;
            offer[17] = 0x5D;
            BinaryPrimitives.WriteInt64LittleEndian(offer.AsSpan(18), price);
            BinaryPrimitives.WriteInt64LittleEndian(offer.AsSpan(26), price);
            frame.AddRange(offer);
        }

        frame.AddRange(new byte[4]);
        return Convert.ToHexString(frame.ToArray());
    }

    /// <summary>
    /// The in-game pet shop (<see cref="Aion2PetShop"/>, SkeeveTV's 1.1.2 / 1.3.1, MIT): a shop tab through the real
    /// framing, the opcode table and the decoder opens the shop with the pets it offers (each pet once, other items left
    /// out, the special tab first); a walk of more than 3 m away from where the player stood closes it (and it stays
    /// closed when he comes back, until the next tab), so does the end of its five minutes. The list's rows carry the
    /// player's own level and souls of each pet (the 2026-10-16 login list), the ones he lacks first.
    /// </summary>
    private static bool RunPetShopScenario()
    {
        Console.WriteLine("[selftest] Pet shop (map hidden, list of the shop's pets):");
        const string teleportZone = "213602000000F203000070234000000000002BDCF24795FE79C700F43446EE5780420200000000000000000000000000";
        // pets.json "shop": 534760189 = 1190, 534760154 = 1123, 534760095 = 1096, 534760040 = 1041, 534760203 = 1161; 999999 is no pet.
        string petTab = ShopTabFrame(0x68, (534760189, 80000), (534760154, 90000), (999999, 5000), (534760095, 70000), (534760189, 80000));
        string specialTab = ShopTabFrame(0x65, (534760040, 70000), (534760203, 80000));
        string skinTab = ShopTabFrame(0x67, (999998, 30000));
        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        bool family = Aion2Protocol.Load().FamilyOf(0x9156) == OpcodeFamily.PetShop;
        uint seq = 100;
        void Feed(string hex)
        {
            byte[] wire = WireFrame(hex);
            source.Ingest(Segment(seq, wire));
            seq += (uint)wire.Length;
        }

        foreach (string hex in new[] { PetLoginList, teleportZone })
        {
            Feed(hex);
        }

        DateTime now = DateTime.UtcNow;
        (float X, float Y) at = source.Position.Last is { } last ? (last.X, last.Y) : (0, 0);
        bool closedFirst = source.Shop.OpenOffers(now, at).Count == 0;
        int changes = 0;
        source.Shop.Changed += () => changes++;
        Feed(petTab);
        Feed(specialTab);
        Feed(skinTab);
        IReadOnlyList<Aion2ShopPet> offers = source.Shop.OpenOffers(DateTime.UtcNow, at);
        bool read = changes == 3 && offers.Select(o => o.PetId).SequenceEqual(new[] { 1041, 1161, 1190, 1123, 1096 })
            && offers.Take(2).All(o => o.Tab == Aion2PetShop.TabSpecial) && offers.Skip(2).All(o => o.Tab == Aion2PetShop.TabPets)
            && offers.First(o => o.PetId == 1123).Price == 90000;
        bool rejected = !Aion2PetShop.TryParse(Convert.FromHexString(ShopTabFrame(0x66, (534760189, 80000))), out _, out _)
            && !Aion2PetShop.TryParse(Convert.FromHexString(petTab)[..30], out _, out _)
            && Aion2PetShop.TryParse(Convert.FromHexString(skinTab), out int skins, out var none) && skins == Aion2PetShop.TabSkins && none.Count == 0;

        // The rows: the player's own level and souls of each, the ones he lacks first, then by level.
        IReadOnlyList<ShopRow> rows = PetTrackerView.BuildShop(offers, source.Pets, "en");
        var states = source.Pets.Pets;
        bool rowsOk = rows.Count == 4 && rows.All(r => r.PetId != 1161) && rows.All(r => r.Name.Length > 0 && !r.Name.StartsWith('#'))
            && rows.All(r => r.Level == (states.GetValueOrDefault(r.PetId)?.Level ?? 0) && r.Souls == (states.GetValueOrDefault(r.PetId)?.Souls ?? 0))
            && rows.All(r => r.Source == Aion2PetZones.SourceOf(r.PetId));
        // A pet no monster drops leads the shop list, then one only Altgard drops, then the farmed ones (Stacy, 2026-10-18).
        IReadOnlyList<ShopRow> mixed = PetTrackerView.BuildShop(
            [new Aion2ShopPet(1098, Aion2PetShop.TabPets, 70000), new Aion2ShopPet(1193, Aion2PetShop.TabPets, 80000), new Aion2ShopPet(1122, Aion2PetShop.TabPets, 70000)],
            new Aion2PetCollection(), "en");
        rowsOk &= mixed.Select(r => r.PetId).SequenceEqual(new[] { 1122, 1193, 1098 });
        // The advice (Stacy, 2026-11-17): one boss, shop only, or 5 spawn points or fewer = recommended, unless at the top level; Altgard/dungeon = a note.
        bool advice = ShopAdvice.Of(PetSource.BossOnly, 1, 1) is { Recommended: true, ReasonKey: "PetShop.Why.Boss" }
            && ShopAdvice.Of(PetSource.BossOnly, 1, 3) is { Recommended: false, ReasonKey: null }
            && ShopAdvice.Of(PetSource.ShopOnly, 0, 0).Recommended
            && ShopAdvice.Of(PetSource.Farm, 5, 2) is { Recommended: true, ReasonKey: "PetShop.Why.FewPoints", Points: 5 }
            && ShopAdvice.Of(PetSource.AltgardOnly, 4, 0) is { Recommended: true, ReasonKey: "PetShop.Why.FewPoints" }
            && ShopAdvice.Of(PetSource.Farm, 1, 0) is { Recommended: true, ReasonKey: "PetShop.Why.OneSpawn" }
            && ShopAdvice.Of(PetSource.Farm, 2, 0) is { Recommended: true, ReasonKey: "PetShop.Why.FewPoints", Points: 2 }
            && ShopAdvice.Of(PetSource.Farm, 6, 0) is { Recommended: false, ReasonKey: null }
            && ShopAdvice.Of(PetSource.AltgardOnly, 36, 0) is { Recommended: false, ReasonKey: "PetShop.AltgardOnly" }
            && ShopAdvice.Of(PetSource.Dungeon, 0, 1) is { Recommended: false, ReasonKey: "PetShop.Dungeon" };
        // Elite Guardite (one boss) leads a shop where a farmed pet comes first in the game's order.
        IReadOnlyList<ShopRow> withBoss = PetTrackerView.BuildShop(
            [new Aion2ShopPet(1098, Aion2PetShop.TabPets, 70000), new Aion2ShopPet(1206, Aion2PetShop.TabPets, 70000)], new Aion2PetCollection(), "en");
        // (Elite Guardite is of the Various family, which the shop list no longer offers: only the farmed pet is left.)
        advice &= withBoss.Count == 1 && withBoss[0].PetId == 1098 && withBoss.All(r => r.PetId != 1206);
        Console.WriteLine($"  -> shop advice: one boss, shop only, 5 spawn points or fewer recommended and listed first, not at the top level: {advice}");
        rowsOk &= advice;

        // Closed by a walk of more than 3 m (2 m keeps it), and closed still when he comes back; a new tab opens it again.
        bool near = source.Shop.OpenOffers(DateTime.UtcNow, (at.X + 200, at.Y)).Count == 5;
        bool walkedOff = source.Shop.OpenOffers(DateTime.UtcNow, (at.X + 200, at.Y + 300)).Count == 0;
        bool stillClosed = source.Shop.OpenOffers(DateTime.UtcNow, at).Count == 0;
        Feed(petTab);
        bool reopened = source.Shop.OpenOffers(DateTime.UtcNow, at).Count == 5;
        // Five minutes after the newest tab the shop is closed even where he stands.
        bool expired = source.Shop.OpenOffers(DateTime.UtcNow + TimeSpan.FromMinutes(6), at).Count == 0;
        // A place unknown at the tab: the first known one counts.
        var shop = new Aion2PetShop();
        shop.NoteTab(Aion2PetShop.TabPets, offers.Skip(2).ToList(), now, null);
        bool anchored = shop.OpenOffers(now, (1000, 1000)).Count == 3 && shop.OpenOffers(now, (1100, 1000)).Count == 3
            && shop.OpenOffers(now, (1400, 1000)).Count == 0;
        // Closed by its menu closing while he stands still (Stacy, 2026-11-17), until the next tab.
        shop.NoteTab(Aion2PetShop.TabPets, offers.Skip(2).ToList(), now, (1000, 1000));
        shop.Close();
        anchored &= shop.OpenOffers(now, (1000, 1000)).Count == 0;
        shop.NoteTab(Aion2PetShop.TabPets, offers.Skip(2).ToList(), now, (1000, 1000));
        anchored &= shop.OpenOffers(now, (1000, 1000)).Count == 3;

        // The layout on Stacy's own recording (2026-10-17 19:58:39, Black Cloud shop opened, pet tab clicked): the special tab
        // with 2 pets, the pet tab with 10, prices as the shop shows them.
        bool realSpecial = Aion2PetShop.TryParse(Convert.FromHexString("9156650ABDAD01009EE7D11F0100000000000000025D005307000000000080200500000000005520AF0100D2D0EF1F0100000000000000015DD09D000000000000407E000000000000E5AE0100B34BEE1F0100000000000000015D00A60E000000000000B80B00000000006CB101006ACADF1F0100000000000000005DA086010000000000905F010000000000D1AD010091C0D11F0100000000000000005D80EE36000000000040703100000000005520AE01009E49EE1F0100000000000000015D80A903000000000000EE0200000000001FAF010077D0EF1F0100000000000000005DD09D000000000000088E000000000000B0B1010094CADF1F0100000000000000005DA086010000000000905F01000000000010AF0100E2CFEF1F0100000000000000005DD09D000000000000088E0000000000000517B10100CD56F11F0100000000000000035DD47B000000000000EA3D0000000000000049054BA101000000000000"), out int realTab1, out var realPets1)
            && realTab1 == Aion2PetShop.TabSpecial && realPets1.Select(o => o.PetId).SequenceEqual(new[] { 1043, 1117 }) && realPets1.All(o => o.Price == 90000);
        bool realPets = Aion2PetShop.TryParse(Convert.FromHexString("9156680ADFD4010063CADF1F0100000000000000035DA08601000000000050C30000000000005521D50100A8CADF1F0100000000000000015DA086010000000000803801000000000013D501009ACADF1F0100000000000000015DA0860100000000008038010000000000CED401004ECADF1F0100000000000000035DA08601000000000050C300000000000055D50100BBCADF1F0100000000000000025DA086010000000000701101000000000055C2D4010042CADF1F0100000000000000015DA086010000000000803801000000000003D5010088CADF1F0100000000000000005DA086010000000000905F01000000000035D50100DFCADF1F0100000000000000005DA086010000000000905F010000000000F0D4010074CADF1F0100000000000000025DA086010000000000701101000000000005EFD4010073CADF1F0100000000000000025DA08601000000000070110100000000000049054BA101000000000000"), out int realTab2, out var realPets2)
            && realTab2 == Aion2PetShop.TabPets && realPets2.Count == 10 && realPets2[0].PetId == 1036 && realPets2[0].Price == 50000
            && realPets2.Last().PetId == 1052 && realPets2.Last().Price == 70000;
        read &= realSpecial && realPets;
        // The appearance tab of Stacy's own recording (2026-11-19 13:25, ten skins): the weapon skins are kept with their weapon - two bows, a dagger,
        // a mace - the armour and jewel skins are not; an Elementalist's weapon is the orb (none in that tab), a Ranger's the bow.
        bool realSkins = Aion2PetShop.TryParse(Convert.FromHexString("9156670ACCFC01002C4BEE1F0100000000000000015D00A60E000000000000B80B00000000005517FF01000757F11F0100000000000000005DD09D000000000000088E00000000000035FF0100CB56F11F0100000000000000005D80D5040000000000C0590400000000001BFF01007B56F11F0100000000000000025D603501000000000090D800000000000025FD0100D3D0EF1F0100000000000000015DD47B00000000000010630000000000005515FF0100CD56F11F0100000000000000025DD47B000000000000AE560000000000001CFC01009C49EE1F0100000000000000015D80A903000000000000EE02000000000043FC0100E34AEE1F0100000000000000005D80A9030000000000C04B0300000000000AFD010023D1EF1F0100000000000000015DD09D000000000000407E00000000000005CFFC01002F4BEE1F0100000000000000015D00A60E000000000000B80B0000000000807CE4F3A101000000000000"), out int skinTab2, out var noPets, out var weaponSkins)
            && skinTab2 == Aion2PetShop.TabSkins && noPets.Count == 0
            && string.Join(",", weaponSkins.Select(k => k.Weapon)) == "Bow,Bow,Dagger,Mace" && weaponSkins[0].Price == 768000
            && Aion2PetShop.WeaponOfClass(Aion2SkillNames.ClassFromCode(21)) == "Orb" && Aion2PetShop.WeaponOfClass("Ranger") == "Bow"
            && Aion2PetShop.WeaponOfSkin(535710110) == "Orb";
        var skinShop = new Aion2PetShop();
        skinShop.NoteTab(Aion2PetShop.TabSkins, [], now, (0, 0), realSkins ? weaponSkins : []);
        realSkins &= skinShop.OpenSkins(now, (0, 0)).Count == 4 && skinShop.OpenOffers(now, (0, 0)).Count == 0;
        Console.WriteLine($"  -> skins of the appearance tab: {realSkins} ({string.Join(",", weaponSkins.Select(k => k.Weapon))})");
        read &= realSkins;
        Console.WriteLine($"  -> family {family}, closed before {closedFirst}, read {read} ({string.Join(",", offers.Select(o => o.PetId))}), rejected {rejected}, rows {rowsOk} ({string.Join(", ", rows.Select(r => $"{r.PetId} L{r.Level} {r.Souls}"))})");
        Console.WriteLine($"  -> near {near}, walked off {walkedOff}, still closed {stillClosed}, reopened {reopened}, expired {expired}, anchored {anchored}");
        Console.WriteLine("  -> NOTE: the shop frame is built from SkeeveTV's layout, not captured - a recording of the open shop must confirm it");
        return family && closedFirst && read && rejected && rowsOk && near && walkedOff && stillClosed && reopened && expired && anchored;
    }

    /// <summary>The three tiers' bar of a pet (5 | 25 | 75 souls) and the arrow towards the nearest Hidden Cube in the
    /// overlay's footer (map north up, the world's y growing downwards as the pet map draws it).</summary>
    private static bool RunPetTiersAndCubeWayScenario()
    {
        Console.WriteLine("[selftest] Pet tiers bar and the way to a Hidden Cube:");
        double[] Fills(int level, int souls) => [Ui.PetLook.TierFill(level, souls, 0), Ui.PetLook.TierFill(level, souls, 1), Ui.PetLook.TierFill(level, souls, 2)];
        bool tiers = Fills(0, 0).SequenceEqual([0.0, 0, 0]) && Fills(0, 3).SequenceEqual([0.6, 0, 0])
            && Fills(1, 12).SequenceEqual([1.0, 0.48, 0]) && Fills(2, 30).SequenceEqual([1.0, 1, 0.4])
            && Fills(3, 0).SequenceEqual([1.0, 1, 1]) && Fills(1, 99).SequenceEqual([1.0, 1, 0]);

        string Way(float dx, float dy) => Aion2HiddenCubes.Direction(1000, 2000, 1000 + dx, 2000 + dy);
        bool ways = Way(0, -500) == "↑" && Way(500, -500) == "↗" && Way(500, 0) == "→" && Way(500, 500) == "↘"
            && Way(0, 500) == "↓" && Way(-500, 500) == "↙" && Way(-500, 0) == "←" && Way(-500, -500) == "↖"
            && Way(100, -1000) == "↑" && Way(1000, -300) == "→";

        var cubes = new Aion2HiddenCubes();
        DateTime at = DateTime.UtcNow;
        bool none = cubes.Nearest(0, 0, at) is null;
        cubes.NoteSpawn(1, 1200039, 5000, 0, at);
        cubes.NoteSpawn(2, 1200040, -1000, 1000, at);
        bool nearest = cubes.Nearest(0, 0, at) is { } n && n.X == -1000 && n.Y == 1000 && Aion2HiddenCubes.Direction(0, 0, n.X, n.Y) == "↙";
        // The arrival chime counts each new cube once: not a repeated spawn of the same entity, not another env object.
        cubes.NoteSpawn(2, 1200040, -1000, 1000, at);
        cubes.NoteSpawn(3, 1234567, 0, 0, at);
        int twice = cubes.Arrivals;
        cubes.NoteRemoved(1);
        cubes.NoteSpawn(1, 1200039, 5000, 0, at);
        bool arrivals = twice == 2 && cubes.Arrivals == 3;

        // The enemy guards (Aion2Guards) from the 2026-10-17 17:03:10 recording: a militia guard (npc 2930819) announced at the
        // Coldwind Shelter camp in Verteron (0x4136: its place two bytes after the npc id), then gone (0x4236) 9 s later.
        const string guardSpawn = "4136E284010C200083B82C00000265772045F78BAB4700EA1E470D8B884009030180DAC40980DAC4096400000064000000000000000000000000000000000000000000000050C3000001000000000000000000000000000000000000000302110181969800FFFFFFFFFFFFFFFF8075D52ABB030000E284010104D2BA1D45ED7BAB4700E31E47110284969800FFFFFFFFFFFFFFFF8075D52ABB030000E2840101D2BA1D45ED7BAB4700E31E4701002D000000DB24FCA700";
        const string guardGone = "4236E284010001";
        var guardDecoder = new Aion2FrameDecoder(Aion2Protocol.Load(), new Aion2EntityDirectory(), null, null, null, new Aion2Guards());
        var guards = (Aion2Guards)typeof(Aion2FrameDecoder).GetField("_guards", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(guardDecoder)!;
        guardDecoder.Decode(Convert.FromHexString(guardSpawn), at).ToList();
        IReadOnlyList<(float X, float Y)> seen = guards.Live(at);
        guardDecoder.Decode(Convert.FromHexString(guardGone), at).ToList();
        bool guardOk = seen.Count == 1 && Math.Abs(seen[0].X - 2567) < 2 && Math.Abs(seen[0].Y - 87832) < 2 && guards.Live(at).Count == 0
            && Aion2Guards.IsGuard(2930819) && !Aion2Guards.IsGuard(2100952);
        var friendly = new Aion2Guards();
        friendly.NoteSpawn(7, 2100952, 100, 100, at);
        guardOk &= friendly.Live(at).Count == 0;

        // Ghost beeps (Stacy, 2026-10-17): a cube far from the player's fresh place is dropped, and a zone frame (a loading
        // screen) forgets the cubes and guards of the last place.
        var far = new Aion2HiddenCubes();
        far.NoteSpawn(1, 1200039, 0, 0, at);
        far.NoteSpawn(2, 1200040, 50000, 0, at);
        far.NoteSpawn(3, 1200039, 12000, 0, at); // 110 m from the player: as far as the game announces one, kept
        far.DropFar(1000, 0);
        bool dropped = far.Live(at).Count == 2 && far.Live(at).All(c => c.X != 50000);
        var zoneCubes = new Aion2HiddenCubes();
        var zoneGuards = new Aion2Guards();
        var zoneDecoder = new Aion2FrameDecoder(Aion2Protocol.Load(), new Aion2EntityDirectory(), null, new Aion2PlayerPosition(), zoneCubes, zoneGuards);
        zoneCubes.NoteSpawn(1, 1200039, 0, 0, at);
        zoneGuards.NoteSpawn(1, 2930819, 0, 0, at);
        zoneDecoder.Decode(Convert.FromHexString("213601000000F2030000A1209200000000001A0618C72D58204800EA984662AC77430000000000000000000000460000"), at).ToList();
        bool zoneClears = zoneCubes.Live(at).Count == 0 && zoneGuards.Live(at).Count == 0;
        bool enemyMaps = Aion2Guards.IsEnemyMap("World_D_A") && Aion2Guards.IsEnemyMap("World_D_B") && !Aion2Guards.IsEnemyMap("World_L_A")
            && !Aion2Guards.IsEnemyMap("Abyss_Reshanta_A") && !Aion2Guards.IsEnemyMap(null);

        Console.WriteLine($"  -> tiers {tiers}, 8 ways {ways}, nearest cube {none}/{nearest}, arrivals {arrivals}, guard seen then gone {guardOk}, far cube dropped {dropped}, zone clears {zoneClears}, guards only on Altgard/Morheim {enemyMaps}");
        return tiers && ways && none && nearest && arrivals && guardOk && dropped && zoneClears && enemyMaps;
    }

    private static bool RunCombatSourceSeamScenario()
    {
        Console.WriteLine("[selftest] Combat-source seam (FakeCombatSource):");
        var fake = new FakeCombatSource();
        int you = fake.Entities.LocalPlayerId;
        fake.Enqueue(new DamageEvent(DateTime.UtcNow, you, fake.IdOf("Dummy"), 10, IsHeal: false));
        bool fakePausedDiscards = fake.Poll(true).IsEmpty && fake.Poll(false).IsEmpty;
        fake.Enqueue(new DamageEvent(DateTime.UtcNow, you, fake.IdOf("Dummy"), 10, IsHeal: false));
        bool fakeDelivers = fake.Poll(false).Damage.Count == 1 && fake.Entities.IsLocalPlayer(you);
        string? command = null;
        fake.CommandReceived += (_, c, _) => command = c;
        fake.RaiseCommand("Aahz", "pause", "");
        Console.WriteLine($"  -> FakeCombatSource honours pause and delivers queued batches: {fakePausedDiscards && fakeDelivers}");
        Console.WriteLine($"  -> chat commands reach subscribers: {command == "pause"}");
        return fakePausedDiscards && fakeDelivers && command == "pause";
    }

    private static readonly FrameLayout TestLayout = new(LengthOffset: 0, LengthSize: 2, LittleEndian: true, LengthIncludesHeader: true, HeaderSize: 4, OpcodeOffset: 2, OpcodeSize: 2, MaxFrameLength: 4096);

    private static byte[] Frame(ushort opcode, params byte[] body)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(frame, (ushort)frame.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), opcode);
        body.CopyTo(frame, 4);
        return frame;
    }

    private static TcpSegment Segment(uint seq, byte[] bytes) =>
        new(new DateTime(2026, 9, 22, 20, 0, 0, DateTimeKind.Utc), "10.0.0.1:7777", "192.168.0.2:50000", seq, bytes, FromServer: true);

    /// <summary>
    /// Real frames from the 2026-09-30 EU capture (game server port 13328), each annotated with what
    /// the in-game combat log showed for that hit. Goes through the shipped opcodes.json, the
    /// varint framing and the real decoder - the regression test for the calibration.
    /// </summary>
    private static bool RunAion2RealCaptureScenario()
    {
        Console.WriteLine("[selftest] Aion 2 real capture (varint framing + damage frame, shipped opcodes.json):");
        // (frame body incl. opcode, expected amount, expected crit, expected heal, expected skill)
        (string Hex, long Amount, bool Crit, bool Heal, string Skill)[] frames =
        {
            ("04388484030600be08fe26a8004f02000002433baf4101000000ba4ffd020100", 381, false, false, "Keen Strike"),
            ("04388484032600be08fe26a8005703000002433baf4101000000ba4fcc0401020100", 588, true, false, "Keen Strike"),
            ("04388484032600be080e4ea8004b02000002837dbe4101000000ba4fb00301010100", 432, false, false, "Rupture Strike"),
            ("0438be080400be0857fcb2004a020792ea4501000000ba4f410100", 65, false, true, "Blood Absorption"),
        };

        var wire = new List<byte>();
        foreach (var f in frames)
        {
            byte[] body = Convert.FromHexString(f.Hex);
            // Record = LEB128(length) + body, where length = body.Length + 4 (total = length + prefix - 4).
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        Aion2Protocol protocol = Aion2Protocol.Load();
        using var source = new Aion2PacketCombatSource(protocol);
        source.Ingest(Segment(1000, wire.ToArray()));
        CombatBatch batch = source.Poll(false);

        bool calibrated = protocol.IsCalibrated && protocol.ServerPorts.Contains(13328);
        bool count = batch.Damage.Count == frames.Length;
        bool all = count;
        for (int i = 0; count && i < frames.Length; i++)
        {
            DamageEvent ev = batch.Damage[i];
            bool match = ev.Amount == frames[i].Amount && ev.IsCritical == frames[i].Crit && ev.IsHeal == frames[i].Heal && ev.Skill == frames[i].Skill;
            Console.WriteLine($"  -> frame {i}: {ev.Skill} {ev.Amount}{(ev.IsCritical ? " crit" : "")}{(ev.IsHeal ? " heal" : "")} (expected {frames[i].Skill} {frames[i].Amount}): {match}");
            all &= match;
        }

        bool classNamed = count && source.Entities.NameFor(batch.Damage[0].SourceObjectId) is string name && name.StartsWith("Player #", StringComparison.Ordinal)
            && source.Entities is Aion2EntityDirectory dir && dir.ClassOf(batch.Damage[0].SourceObjectId) == "Gladiator";
        Console.WriteLine($"  -> calibrated, port 13328 known: {calibrated}; {frames.Length} frames decoded: {count}");
        Console.WriteLine($"  -> an unnamed player is shown as \"Player #id\" (the class is the icon's job) and its class is Gladiator: {classNamed}");
        return calibrated && all && classNamed;
    }

    /// <summary>A real bundle frame (opcode 0xFFFF, LZ4 block) from the same capture: twenty inner
    /// frames of which ten use the damage opcode and four are real hits (the other six are the
    /// no-damage companion frames, see <see cref="RunAion2NoDamageFrameScenario"/>). Before bundles
    /// were unpacked those hits were silently missing - roughly 40 % of all damage frames in a real
    /// session.</summary>
    private static bool RunAion2BundleScenario()
    {
        Console.WriteLine("[selftest] Aion 2 bundle frame (LZ4) from a real capture:");
        const string bundleHex = "ffff08020000ff13200438b81c0400ec1b5e7d14011a02c3f8006c01000000c24e87080100200438f81b1d000150c40701001e1d0015003a0015c43a000c1b002700c51b004f200438ea53000212cd53001fea530007071b000c53001fe153000212b353001fe1530007071b00095300f100332a38f81b011335ade5cc0ae02e0001006065a020f4a0019e00f0090c5e7d1401004f576fc60aa7724600c021440d0e92f81b012e0090160538f81b09ec1b354a0120c00b2a0080332a38ea1b0113391f000f4d001415ea4d0010ea4d0010394d00118d77004f332a38e19a001c15e14d0010e14d00019a0011854d00b00e0036857120f4a0010000";
        long[] expected = { 1031, 964, 973, 947 };

        // LZ4 sanity: a literal-only block round-trips, a bad back-reference is rejected.
        bool lz4Literal = Aion2Lz4.TryDecompress(new byte[] { 0x30, 1, 2, 3 }, 3, out byte[] lit) && lit.SequenceEqual(new byte[] { 1, 2, 3 });
        bool lz4Rejects = !Aion2Lz4.TryDecompress(new byte[] { 0x11, 9, 0x05, 0x00 }, 10, out _);

        byte[] body = Convert.FromHexString(bundleHex);
        var wire = new List<byte>();
        int length = body.Length + 4;
        while (length >= 0x80)
        {
            wire.Add((byte)(length & 0x7f | 0x80));
            length >>= 7;
        }

        wire.Add((byte)length);
        wire.AddRange(body);

        Aion2Protocol protocol = Aion2Protocol.Load();
        using var source = new Aion2PacketCombatSource(protocol);
        source.Ingest(Segment(9000, wire.ToArray()));
        CombatBatch batch = source.Poll(false);

        bool bundleKnown = protocol.BundleOpcode == 0xFFFF;
        bool amounts = batch.Damage.Select(e => e.Amount).SequenceEqual(expected);
        bool oneActor = batch.Damage.Select(e => e.SourceObjectId).Distinct().Count() == 1;
        Console.WriteLine($"  -> LZ4 literal block decodes / bad back-reference is rejected: {lz4Literal && lz4Rejects}");
        Console.WriteLine($"  -> shipped opcodes.json names the bundle opcode: {bundleKnown}");
        Console.WriteLine($"  -> all {expected.Length} damage frames inside the bundle are decoded with their real amounts: {amounts}");
        Console.WriteLine($"  -> they belong to one actor: {oneActor}");
        return lz4Literal && lz4Rejects && bundleKnown && amounts && oneActor;
    }

    /// <summary>
    /// Damage-opcode frames whose first flag byte lacks bit 0x04 carry no damage block - only a 1-4
    /// "amount" that is really a counter. Real frames from a Krao Cave capture (2026-10-02, Ultimate
    /// Berk, a Spiritmaster): each real hit is followed by one or two such frames, and counting them
    /// doubled the hit counts (Combustion 68 instead of the 35 the in-game combat analyzer showed,
    /// Elemental Fusion 8 instead of 4) and diluted every crit rate.
    /// </summary>
    private static bool RunAion2NoDamageFrameScenario()
    {
        Console.WriteLine("[selftest] Aion 2 damage-opcode frames without a damage block (real Krao Cave frames):");
        (string Hex, long? Amount, bool Crit, string Skill)[] frames =
        {
            ("0438E1AD010600C522E0B7F80011020000028BD3276101000000A85ADA3E0100", 8026, false, "Elemental Fusion"),
            ("0438C5220000C522E2B7F8000F0253D4276101000000A85A0100", null, false, "Elemental Fusion"),
            ("0438C5220000C522E0B7F800110295D3276102000000A85A0200", null, false, "Elemental Fusion"),
            ("0438A5C7012600C522102DF90036030000014B9A556101000000A85A8D1701A7020100", 2957, true, "Dimensional Control"),
            ("0438E1AD010000C522102DF90014024C9A556101000000A85A0100", null, false, "Dimensional Control"),
            ("0438A9A6010400C522E046F6009D038BAF336001000000A85AA50F0100", 1957, true, "Jointstrike: Curse"),
            ("0438A9A6010000C522E046F6009D028DAF336001000000A85A0100", null, false, "Jointstrike: Curse"),
            ("0438A9A6010000C52240C0F40072020D199B5F01000000A85A0100", null, false, "Combustion"),
            ("043885AE010400D92440C0F40009020B199B5F010000009656E7040100", 615, false, "Combustion"),
        };

        var wire = new List<byte>();
        foreach (var f in frames)
        {
            byte[] body = Convert.FromHexString(f.Hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        source.Ingest(Segment(5000, wire.ToArray()));
        CombatBatch batch = source.Poll(false);

        var hits = frames.Where(f => f.Amount is not null).ToList();
        bool onlyHits = batch.Damage.Count == hits.Count;
        bool all = onlyHits;
        for (int i = 0; onlyHits && i < hits.Count; i++)
        {
            DamageEvent ev = batch.Damage[i];
            bool match = ev.Amount == hits[i].Amount && ev.IsCritical == hits[i].Crit && ev.Skill == hits[i].Skill && !ev.IsHeal;
            Console.WriteLine($"  -> hit {i}: {ev.Skill} {ev.Amount}{(ev.IsCritical ? " crit" : "")} (expected {hits[i].Skill} {hits[i].Amount}): {match}");
            all &= match;
        }

        Console.WriteLine($"  -> {frames.Length} frames, only the {hits.Count} with a damage block become hits ({batch.Damage.Count}): {onlyHits}");
        return all;
    }

    /// <summary>
    /// Summoned spirits get a new entity id at every summon; their spawn frame names the summoner.
    /// Real frames from a Canyon Urugugu capture (2026-10-02, Divine Auldor) with three
    /// Spiritmasters in the party: a Water Spirit of Destinyy (id 10894) and a Fire Spirit of the
    /// local player (id 3279). Their hits must land on their summoners - the in-game combat analyzer
    /// lists them under the player, and with this the local player's 320 hits / 48 % crit / per-skill
    /// totals on Auldor match it exactly. A monster names itself as owner, which also clears a
    /// summon whose id the server hands out again.
    /// </summary>
    private static bool RunAion2SummonOwnerScenario()
    {
        Console.WriteLine("[selftest] Aion 2 summoned spirits credited to their summoner (real Canyon Urugugu frames):");
        const string waterSpiritSpawn = "4136A5AE011F1000C18E2C0000020028A04500788245008031440E86B1437AFC01DF28DF2819070000190700000000000000000000000000005892010064000000F04902000100000000000000A08601000000000090D00300010111010F329A09FFFFFFFFFFFFFFFF8075D52ABB0300008E5509022B5A9B45CADA7B4590C525440702068E2A000002CD00C4040000D0003D0100001E000000E31D030000";
        const string fireSpiritSpawn = "4136B7DD011F1000B28E2C00400200E8E44500F06B4500806C443AAF7D4366B40198639863630B0000630B000000000000000000000000000060B2010064000000F04902000100000000000000A08601000000000000E20400010101110144AA9809FFFFFFFFFFFFFFFF8075D52ABB030000CF190E02FB71E7451296784571BE6044070206CF0C000002CD005A000000D000300100002D000000DD1D030000";
        const string waterSpiritHit = "0438EC91010600A5AE01BB86010002020000024FA09800010000009E5A690100";
        const string waterSpiritSpawnHeal = "0438A5AE010400A5AE01343F030101025CB04465010000009E5AB0DB060100";
        const string fireSpiritCrit = "0438EC91012600B7DD01AE8601000503000002D99A980001000000C0528B0501410100";
        // The same spawn frame with the owner field naming the entity itself: an ordinary monster.
        string reusedAsMonster = waterSpiritSpawn.Replace("8075D52ABB0300008E55", "8075D52ABB030000A5AE01", StringComparison.Ordinal);

        static byte[] Wire(params string[] hexes)
        {
            var wire = new List<byte>();
            foreach (string hex in hexes)
            {
                byte[] body = Convert.FromHexString(hex);
                int length = body.Length + 4;
                while (length >= 0x80)
                {
                    wire.Add((byte)(length & 0x7f | 0x80));
                    length >>= 7;
                }

                wire.Add((byte)length);
                wire.AddRange(body);
            }

            return wire.ToArray();
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        byte[] first = Wire(waterSpiritSpawn, fireSpiritSpawn, waterSpiritHit, waterSpiritSpawnHeal, fireSpiritCrit);
        source.Ingest(Segment(7000, first));
        CombatBatch batch = source.Poll(false);

        bool owners = dir.SummonOwnerOf(22309) == 10894 && dir.SummonOwnerOf(28343) == 3279;
        bool waterToDestinyy = batch.Damage.Count == 2 && batch.Damage[0].SourceObjectId == 10894 && batch.Damage[0].Amount == 105 && !batch.Damage[0].IsHeal;
        bool spawnHealDropped = batch.Damage.Count == 2 && !batch.Damage.Any(d => d.IsHeal);
        bool fireToLocal = batch.Damage.Count == 2 && batch.Damage[1].SourceObjectId == 3279 && batch.Damage[1].Amount == 651 && batch.Damage[1].IsCritical;

        source.Ingest(Segment(7000 + (uint)first.Length, Wire(reusedAsMonster, waterSpiritHit)));
        CombatBatch after = source.Poll(false);
        bool reuseCleared = dir.SummonOwnerOf(22309) is null && after.Damage.Count == 1 && after.Damage[0].SourceObjectId == 22309;

        Console.WriteLine($"  -> spawn frames name the summoners (Destinyy 10894, local 3279): {owners}");
        Console.WriteLine($"  -> the Water Spirit's 105 is credited to Destinyy: {waterToDestinyy}");
        Console.WriteLine($"  -> the spirit's own spawn heal is no heal of its summoner's: {spawnHealDropped}");
        Console.WriteLine($"  -> the Fire Spirit's 651 crit is credited to the local player: {fireToLocal}");
        Console.WriteLine($"  -> the id respawning as a monster is no longer anybody's summon: {reuseCleared}");
        return owners && waterToDestinyy && spawnHealDropped && fireToLocal && reuseCleared;
    }

    /// <summary>
    /// Damage-over-time ticks (opcode 0x0538), real frames from the Krao Cave capture (2026-10-02,
    /// Ultimate Berk). Without them the local player's Jointstrike: Curse read 9,367 (its direct
    /// hits only) against the in-game analyzer's 21,547; its 23 ticks add exactly the missing
    /// 12,180. Only ticks with a damage amount and a skill id, dealt to someone else, count.
    /// </summary>
    private static bool RunAion2DotTickScenario()
    {
        Console.WriteLine("[selftest] Aion 2 damage-over-time ticks (real Krao Cave frames):");
        (string Hex, long? Amount, int Actor, int Target, string? Skill)[] frames =
        {
            ("0538D490020AC522108BAF3360A804E046F600", 552, 4421, 34900, "Jointstrike: Curse"),
            ("0538D490020AD924248BAF3360C901E046F600", 201, 4697, 34900, "Jointstrike: Curse"),
            ("0538C5220AD49002F402E71327076AE0771B00", 106, 34900, 4421, null),
            // A player's tick on itself (flags 0x0B: damage, heal and skill fields) - not damage dealt.
            ("0538833A0B833A91015FB2FC0BFF03AA01DDAF1E00", null, 0, 0, null),
            // Heal-only (0x09) and no-amount (0x08) ticks.
            ("0538D92409833A240BED006CBA02407D1401", null, 0, 0, null),
            // A Chanter's Recuperation on a party member: the same 0x0a shape as a damage tick, but
            // a heal - once counted as damage, it made the whole party read as enemies.
            ("0538D9240A833A490BED006C4D407D1401", null, 0, 0, null),
            // The same Recuperation as a direct hit on a member the meter has not seen cast yet.
            ("0438D9240400833A407D140105020BED006C010000008256B4020100", null, 0, 0, null),
            ("0538C52208C522EC0195D32761E2B7F800", null, 0, 0, null),
        };

        var wire = new List<byte>();
        foreach (var f in frames)
        {
            byte[] body = Convert.FromHexString(f.Hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        source.Ingest(Segment(6000, wire.ToArray()));
        CombatBatch batch = source.Poll(false);

        var ticks = frames.Where(f => f.Amount is not null).ToList();
        bool recuperationIsHeal = batch.Damage.Count(e => e.IsHeal && !e.IsTick && e.Skill == "Recuperation" && e.Amount == 308) == 1;
        batch = batch with { Damage = batch.Damage.Where(e => !e.IsHeal).ToList() };
        bool onlyTicks = batch.Damage.Count == ticks.Count;
        bool all = onlyTicks;
        for (int i = 0; onlyTicks && i < ticks.Count; i++)
        {
            DamageEvent ev = batch.Damage[i];
            bool match = ev.Amount == ticks[i].Amount && ev.SourceObjectId == ticks[i].Actor && ev.TargetObjectId == ticks[i].Target && !ev.IsHeal && ev.IsTick
                && (ticks[i].Skill is null || ev.Skill == ticks[i].Skill);
            Console.WriteLine($"  -> tick {i}: {ev.SourceObjectId} -> {ev.TargetObjectId} {ev.Skill} {ev.Amount} (expected {ticks[i].Actor} -> {ticks[i].Target} {ticks[i].Amount}): {match}");
            all &= match;
        }

        // Jointstrike: Curse on Ultimate Berk as the in-game analyzer lists it: 6 hits, 21,547 damage
        // (here: two casts and three ticks) - the ticks raise the total, not the hit count.
        DateTime at = new(2026, 10, 2, 11, 52, 4);
        var curse = new List<DamageEvent>
        {
            new(at, 4421, 34900, 1739, false, "Jointstrike: Curse", IsCritical: true),
            new(at.AddSeconds(10), 4421, 34900, 1957, false, "Jointstrike: Curse"),
            new(at.AddSeconds(1), 4421, 34900, 552, false, "Jointstrike: Curse", IsTick: true),
            new(at.AddSeconds(2), 4421, 34900, 552, false, "Jointstrike: Curse", IsTick: true),
            new(at.AddSeconds(11), 4421, 34900, 528, false, "Jointstrike: Curse", IsTick: true),
        };
        SkillUsage usage = SkillBreakdown.For(curse).Single();
        bool ticksNotHits = usage.Hits == 2 && usage.CritHits == 1 && usage.Total == 1739 + 1957 + 552 + 552 + 528 && usage.Min == 1739 && usage.Max == 1957;

        Console.WriteLine($"  -> {frames.Length} tick frames, only the {ticks.Count} damage ticks dealt to another entity count ({batch.Damage.Count}): {onlyTicks}");
        Console.WriteLine($"  -> in the skill breakdown ticks add to the total but not to hits/crits/min/max: {ticksNotHits}");
        Console.WriteLine($"  -> a Recuperation hit on a member not yet seen casting is a heal, not damage: {recuperationIsHeal}");

        // Recuperation's own ticks, rebuilt from the values logged on the Krao Cave capture: announced 334 (0x09), then 83 per tick (0x0b) while
        // the amount field counts down what is left - each tick is a heal of 83.
        string[] hot =
        {
            "0538862D09833A240BED006CCE02407D1401",
            "0538862D0B833A240BED006CFB0153407D1401",
            "0538862D0B833A240BED006CA80153407D1401",
        };
        var hotWire = new List<byte>();
        foreach (string hex in hot)
        {
            byte[] body = Convert.FromHexString(hex);
            hotWire.Add((byte)(body.Length + 4));
            hotWire.AddRange(body);
        }

        using var hotSource = new Aion2PacketCombatSource(Aion2Protocol.Load());
        hotSource.Ingest(Segment(8000, hotWire.ToArray()));
        var hotEvents = hotSource.Poll(false).Damage;
        bool hotTicks = hotEvents.Count == 2 && hotEvents.All(e => e.IsHeal && e.IsTick && e.Amount == 83 && e.Skill == "Recuperation");
        Console.WriteLine($"  -> Recuperation's ticks are heals of 83 each, the announcement is no heal: {hotTicks}");
        // Nayatman's helper mends him (2026-12-30 17:38:12): 3,349,995 announced, then five ticks of 669,999, the last one in the shape of a damage tick.
        // The boss's hit points went down by that much less than the group hit; read as damage, the ticks put 7,369,989 on him.
        string[] mend =
        {
            "053888EB05098A8406AC0113A04607EBBBCC0128CF1200",
            "053888EB050B8A8406AC0113A04607BCC9A301AFF22828CF1200",
            "053888EB050B8A8406AC0113A046078DD77AAFF22828CF1200",
            "053888EB050B8A8406AC0113A04607DEE451AFF22828CF1200",
            "053888EB050B8A8406AC0113A04607AFF228AFF22828CF1200",
            "053888EB050A8A8406AC0113A04607AFF22828CF1200",
        };
        // Wave Armor throws a monster's blow back (flags 0x4a): the skill that set it off stands between the amount and the skill.
        const string thrownBack = "053891AF054AFC108701EC560244F6022CD51200781AAE00";
        var mendWire = new List<byte>();
        foreach (string hex in mend.Append(thrownBack))
        {
            byte[] body = Convert.FromHexString(hex);
            mendWire.Add((byte)(body.Length + 4));
            mendWire.AddRange(body);
        }

        using var mendSource = new Aion2PacketCombatSource(Aion2Protocol.Load());
        mendSource.Ingest(Segment(9000, mendWire.ToArray()));
        var mendEvents = mendSource.Poll(false).Damage;
        var mended = mendEvents.Where(e => e.TargetObjectId == 95624).ToList();
        bool mends = mended.Count == 5 && mended.All(e => e.IsHeal && e.IsTick && e.SourceObjectId == 95624 && e.Amount == 669_999);
        var back = mendEvents.Where(e => e.TargetObjectId != 95624).ToList();
        bool reflected = back.Count == 1 && !back[0].IsHeal && back[0].IsTick && back[0].Amount == 374 && back[0].SourceObjectId == 2172 && back[0].Skill == "Wave Armor";
        // Two more heals in the shape of a blow. Necromancer Duanka's helper (2026-12-21 17:45:29): one hit frame of 1,140,480, 5 % of his hit points - the
        // game's table says HpHealRatio. Thamon (2026-12-16 20:44): in his phase every hit heals him by four times as much, also a hit of a player's
        // equipment (100014), which has no class; what a player's own effect does to him stays damage.
        var healDirectory = new Aion2EntityDirectory();
        healDirectory.NoteClass(158774, "Spiritmaster");
        healDirectory.RegisterNpc(217782, 2920111);
        healDirectory.SetSummonOwner(158773, 158774); // the spirit strikes, its owner wears the equipment
        var healDecoder = new Aion2FrameDecoder(Aion2Protocol.Load(), healDirectory);
        DamageEvent[] Decoded(string hex) => healDecoder.Decode(Convert.FromHexString(hex), new DateTime(2026, 12, 21, 17, 45, 29, DateTimeKind.Local)).ToArray();
        bool direct = Decoded("0438B6A50D0400B1E8057185180009023020940901000000904E80CE450100") is [{ IsHeal: true, Amount: 1_140_480, SourceObjectId: 217782, TargetObjectId: 217782 }];
        bool phase = Decoded("053892E1040AB5D8092543889009A475AE860100") is [{ IsHeal: true, Amount: 15_012, SourceObjectId: 77970, TargetObjectId: 77970 }]
            && Decoded("053892E1040AB5D80925039C9800A475AE860100") is [{ IsHeal: false, Amount: 15_012, SourceObjectId: 158774 }];
        mends &= direct && phase;
        Console.WriteLine($"  -> a boss's heal in one hit frame (Duanka, 1,140,480): {direct}; Thamon's heal set off by a player's equipment: {phase}");
        Console.WriteLine($"  -> a helper mending its boss is a heal of 669,999 five times, never damage: {mends}");
        Console.WriteLine($"  -> the blow Wave Armor throws back counts, 374: {reflected}");
        return all && ticksNotHits && recuperationIsHeal && hotTicks && mends && reflected;
    }

    /// <summary>
    /// The hit-point frame (0x008d), real frames from the solo Krao Cave run with a wipe (2026-10-02):
    /// Ultimate Berk worn down to 98,804, back to 123,000 under the same entity id for the retry,
    /// then hit again. Also a player's frame that mixes 4-byte stats with the 8-byte hit points, and
    /// a stats-only frame that carries no hit points at all.
    /// </summary>
    private static bool RunAion2HitPointsScenario()
    {
        Console.WriteLine("[selftest] Aion 2 hit points and boss reset (real Krao Cave frames):");
        DateTime t = new(2026, 10, 2, 12, 48, 45, DateTimeKind.Local);
        (double Seconds, string Hex)[] frames =
        {
            (0.0, "008DCE8D0102010008DD010000000000"),   // Berk 122,120
            (34.2, "008DCE8D01020100F481010000000000"),  // Berk 98,804 - the failed attempt ends
            (34.8, "008DCE8D0102010078E0010000000000"),  // Berk 123,000 - reset for the retry
            (56.8, "008DCE8D0102010093DD010000000000"),  // Berk 122,259
            (57.0, "008DCF19030201900A000003D89E01000100BD24000000000000"), // player 3279: 9,405 among 4-byte stats
            (57.1, "008DCF19030508CD0700000A60B201000BF04902000CA08601000D00E2040001075B1B000000000000"), // no current HP
        };

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        uint seq = 4000;
        foreach (var (seconds, hex) in frames)
        {
            byte[] body = Convert.FromHexString(hex);
            byte[] record = new byte[body.Length + 1];
            record[0] = (byte)(body.Length + 4);
            body.CopyTo(record, 1);
            source.Ingest(new TcpSegment(t.AddSeconds(seconds), "10.0.0.1:7777", "192.168.0.2:50000", seq, record, FromServer: true));
            seq += (uint)record.Length;
        }

        const int Berk = 18126;
        var berk = dir.HitPoints.SamplesAround(Berk, t, t.AddMinutes(1));
        bool readings = berk.Select(s => s.Hp).SequenceEqual(new long[] { 122_120, 98_804, 123_000, 122_259 });
        bool maximum = dir.HitPoints.HighestSeen(Berk) == 123_000;
        bool oneReset = dir.HitPoints.ResetsOf(Berk) is [var reset] && reset == t.AddSeconds(34.8);
        var player = dir.HitPoints.SamplesAround(3279, t, t.AddMinutes(1));
        bool playerHp = player.Count == 1 && player[0].Hp == 9_405;

        // A pull broken off at once (Afflicted Bakarma, 2026-12-21 20:07): 97 % left, out of combat, full again. The same rise without leaving combat is a heal.
        DateTime[] ResetsOfShortPull(bool leaves)
        {
            var pulled = new Aion2EntityDirectory();
            var decoder = new Aion2FrameDecoder(Aion2Protocol.Load(), pulled);
            foreach (var (seconds, hex) in new (double, string)[]
                     {
                         (-14.65, "008DD8F40102010040E7970400000000"), // 77,064,000: full
                         (-13.9, "218DD8F4010101A40C049AA2010000"),    // into combat
                         (-0.1, "008DD8F401020100F3CE780400000000"),   // 75,026,163
                         (0, leaves ? "218DD8F4010000" : ""),          // out of combat
                         (0, "008DD8F40102010059A0780400000000"),      // the last blow is still told after it
                         (0.05, "008DD8F40102010040E7970400000000"),   // full
                         (0.1, "008DD8F40102010011DC970400000000"),    // a straggler takes 2,863 off the full boss (as on 2026-12-18 22:47:16)
                         (26.1, "218DD8F4010101E5A8049AA2010000"),     // the real pull
                         (26.2, "008DD8F401020100BEBE970400000000"),
                     })
            {
                if (hex.Length > 0)
                {
                    decoder.Decode(Convert.FromHexString(hex), t.AddSeconds(100 + seconds));
                }
            }

            return pulled.HitPoints.ResetsOf(31320).ToArray();
        }

        bool shortPull = ResetsOfShortPull(leaves: true) is [var again] && again == t.AddSeconds(125.1) && ResetsOfShortPull(leaves: false).Length == 0;
        Console.WriteLine($"  -> Berk's readings 122,120 / 98,804 / 123,000 / 122,259: {readings}");
        Console.WriteLine($"  -> highest seen = its full health, 123,000: {maximum}");
        Console.WriteLine($"  -> exactly one reset, when it came back to full for the retry: {oneReset}");
        Console.WriteLine($"  -> a player's hit points behind 4-byte stats (9,405), a stats-only frame adds nothing: {playerHp}");
        // The same id again after a kill: the first reading comes with the first blow, so the new run begins with it, not after it.
        var respawned = new Aion2HitPoints();
        foreach (var (seconds, hp) in new[] { (0, 1_000L), (10, 0L), (60, 1_000L) })
        {
            respawned.Note(1, t.AddSeconds(seconds), hp);
            respawned.NoteCombat(1, inCombat: hp > 0, t.AddSeconds(seconds));
        }

        shortPull &= respawned.ResetsOf(1) is [var born] && born == t.AddSeconds(60);

        // The full reading that comes in the instant of a wipe's last blow is the reset, not hit points the boss had back in the run.
        var wipe = Combat.HpCheck.Evaluate(new[] { (t, 1_000L), (t.AddSeconds(1), 900L), (t.AddSeconds(2), 700L), (t.AddSeconds(2), 1_000L) },
            new[] { new DamageEvent(t, 2, 1, 50, false, "Strike"), new DamageEvent(t.AddSeconds(1), 2, 1, 100, false, "Strike"), new DamageEvent(t.AddSeconds(2), 2, 1, 200, false, "Strike") }, 1_000);
        shortPull &= wipe is { Lost: 300, Counted: 300, Killed: false };
        var straggler = Combat.HpCheck.Evaluate(new[] { (t, 1_000L), (t.AddSeconds(1), 900L), (t.AddSeconds(2), 700L), (t.AddSeconds(2.05), 1_000L), (t.AddSeconds(4), 990L) },
            new[] { new DamageEvent(t.AddSeconds(1), 2, 1, 100, false, "Strike"), new DamageEvent(t.AddSeconds(2), 2, 1, 200, false, "Strike"), new DamageEvent(t.AddSeconds(4), 2, 1, 10, false, "Strike") }, 1_000);
        shortPull &= straggler is { Lost: 200, Counted: 200, Killed: false };
        Console.WriteLine($"  -> a pull broken off at 97 % is a reset when the boss left combat, and only then: {shortPull}");
        return readings && maximum && oneReset && playerHp && shortPull;
    }

    /// <summary>
    /// The solo Krao Cave wipe (2026-10-02) as the meter's run split sees it: the failed attempt on
    /// Ultimate Berk 12:48:45-12:49:19 (24,196 damage), the reset to full health at 12:49:20.519, and
    /// the retry 12:49:42-12:49:57 (127,372, the kill) - 22 s apart, well inside the 120 s silence
    /// rule, so only the reset keeps them from being one 151,568-damage fight against 123,000 HP.
    /// </summary>
    private static bool RunAion2RetrySplitScenario()
    {
        Console.WriteLine("[selftest] Aion 2 wipe and retry on one boss id become two runs:");
        const int Berk = 18126, You = 11707;
        DateTime day = new(2026, 10, 2, 0, 0, 0, DateTimeKind.Local);
        var hits = new List<DamageEvent>
        {
            new(day.Add(TimeSpan.Parse("12:48:45.7")), You, Berk, 12_000, false),
            new(day.Add(TimeSpan.Parse("12:49:19.9")), You, Berk, 12_196, false),
            new(day.Add(TimeSpan.Parse("12:49:42.5")), You, Berk, 60_000, false),
            new(day.Add(TimeSpan.Parse("12:49:57.6")), You, Berk, 67_372, false),
        };
        var reset = new[] { day.Add(TimeSpan.Parse("12:49:20.519")) };

        var withoutReset = AionDPS.History.FightSegmenter.Segment(hits, Berk);
        var withReset = AionDPS.History.FightSegmenter.Segment(hits, Berk, resets: reset);
        bool mergedBefore = withoutReset.Count == 1 && withoutReset[0].Hits.Sum(h => h.Amount) == 151_568;
        bool split = withReset.Count == 2 && withReset[0].Hits.Sum(h => h.Amount) == 24_196 && withReset[1].Hits.Sum(h => h.Amount) == 127_372;
        // A reset before the first hit or after the last one splits nothing.
        bool outsideIgnored = AionDPS.History.FightSegmenter.Segment(hits.Take(2), Berk, resets: reset).Count == 1;

        Console.WriteLine($"  -> by silence alone both attempts are one fight of 151,568: {mergedBefore}");
        Console.WriteLine($"  -> with the reset: 24,196 then 127,372: {split}");
        Console.WriteLine($"  -> a reset outside a run's hits splits nothing: {outsideIgnored}");
        return mergedBefore && split && outsideIgnored;
    }

    /// <summary>
    /// The guard against wrong totals, on Ultimate Berk's real hit points from the solo Krao Cave
    /// retry (2026-10-02): 122,259 -> 103,698 -> 0. Hits that add up to what it lost match; the same
    /// hits counted twice, or a missing hit, are called out; and both attempts summed together (the
    /// old merge) are flagged as more damage than the boss has hit points.
    /// </summary>
    /// <summary>
    /// A boss fight is the boss and its adds (ids from the Draupnir capture, 2026-10-02 23:00:
    /// Transcendent Bakarma 21098, its add Phantasmal Lakshmi 32812, a trash mob 900 before the
    /// pull). Hits on adds between the first and last hit on the boss count, the trash before and
    /// an add killed after do not; DPS runs over the boss's time; the first hit on the boss, or on
    /// the boss after a wipe, starts a new pull - not while another boss is still being fought.
    /// </summary>
    private static bool RunBossFightScenario()
    {
        Console.WriteLine("[selftest] Boss fight = boss + adds; reset at the pull:");
        const int Boss = 21098, Add = 32812, Trash = 900, You = 2657;
        DateTime t = new(2026, 10, 2, 23, 8, 25, DateTimeKind.Local);
        var trash = new DamageEvent(t.AddSeconds(-30), You, Trash, 500, false);
        var events = new List<DamageEvent>
        {
            trash,
            new(t, You, Boss, 1_000, false),
            new(t.AddSeconds(50), You, Add, 1_000, false),
            new(t.AddSeconds(100), You, Boss, 2_000, false),
            new(t.AddSeconds(120), You, Add, 700, false),
        };
        bool IsBoss(int id) => id == Boss;
        bool IsMonster(int id) => id is Add or Trash;

        var shown = BossFight.ShownHits(events, Boss, null, null, IsBoss, IsMonster);
        bool fightOk = shown.Count == 3 && shown.Sum(e => e.Amount) == 4_000;
        bool trashAlone = BossFight.ShownHits(events, Trash, null, null, IsBoss, IsMonster) is { Count: 1 } only && only[0] == trash;
        bool dpsOk = BossFight.Dps(shown, Boss, You) is double dps && Math.Abs(dps - 40) < 1e-9;

        var bossHit = new List<DamageEvent> { new(t, You, Boss, 1_000, false) };
        bool newPull = BossFight.StartsNewPull(bossHit, new[] { trash }, IsBoss, _ => null, _ => false);
        bool samePull = !BossFight.StartsNewPull(new List<DamageEvent> { events[3] }, events.Take(3).ToList(), IsBoss, _ => null, _ => false);
        bool afterWipe = BossFight.StartsNewPull(new List<DamageEvent> { events[3] }, events.Take(3).ToList(), IsBoss, _ => t.AddSeconds(60), _ => false);
        bool twoBosses = !BossFight.StartsNewPull(bossHit, new[] { trash }, IsBoss, _ => null, _ => true);
        bool emptyMeter = !BossFight.StartsNewPull(bossHit, Array.Empty<DamageEvent>(), IsBoss, _ => null, _ => false);

        Console.WriteLine($"  -> boss + add inside the fight, trash before and add after left out: {fightOk}; other targets alone: {trashAlone}");
        Console.WriteLine($"  -> DPS 4,000 over the boss's 100 s = 40: {dpsOk}");
        Console.WriteLine($"  -> new pull on the first boss hit: {newPull}, not mid-fight: {samePull}, again after a wipe: {afterWipe}, not with another boss alive: {twoBosses}, not on an empty meter: {emptyMeter}");
        return fightOk && trashAlone && dpsOk && newPull && samePull && afterWipe && twoBosses && emptyMeter;
    }

    /// <summary>
    /// Deaths from a player's hit points (the solo Krao Cave wipe, 2026-10-02: Boulenbouche 3154
    /// at 0 at 12:49:20.372, Ultimate Berk's 345 "Attack" in the same packet). A reading at 0 after
    /// one above it is a death, readings still at 0 are the same death, a revive and another 0 is a
    /// second; the killing blow is the last hit within three seconds before.
    /// </summary>
    private static bool RunDeathsScenario()
    {
        Console.WriteLine("[selftest] Deaths from hit points (solo Krao Cave wipe):");
        const int You = 3154, Berk = 18126;
        DateTime t = new(2026, 10, 2, 12, 49, 20, 372, DateTimeKind.Local);
        var readings = new List<(DateTime, long)>
        {
            (t.AddSeconds(-3), 1_200), (t.AddSeconds(-1), 345), (t, 0), (t.AddSeconds(2), 0),
            (t.AddSeconds(30), 9_405), (t.AddSeconds(60), 0),
        };
        var blow = new DamageEvent(t, Berk, You, 345, false, "Attack");
        var hits = new List<DamageEvent> { new(t.AddSeconds(-2), Berk, You, 855, false, "Attack"), blow };
        var deaths = Deaths.Find(You, readings, hits);
        bool two = deaths.Count == 2 && deaths[0].At == t && deaths[1].At == t.AddSeconds(60);
        bool killer = deaths.Count == 2 && deaths[0].KillingBlow == blow && deaths[1].KillingBlow is null;
        Console.WriteLine($"  -> two deaths (the second after a revive), not three: {two}; killed by Berk's 345, the second by nothing seen: {killer}");
        return two && killer;
    }

    private static bool RunHpCheckScenario()
    {
        Console.WriteLine("[selftest] HP check (counted damage against hit points lost, real Berk readings):");
        const int Berk = 18126, You = 11707;
        DateTime t = new(2026, 10, 2, 12, 49, 42, 518, DateTimeKind.Local);
        var readings = new List<(DateTime, long)> { (t, 122_259), (t.AddSeconds(2.2), 103_698), (t.AddSeconds(15), 0) };
        var hits = new List<DamageEvent>
        {
            new(t, You, Berk, 741, false),                  // already in the first reading
            new(t.AddSeconds(1), You, Berk, 12_487, false),
            new(t.AddSeconds(2.2), You, Berk, 6_074, false), // same packet as the second reading
            new(t.AddSeconds(15), You, Berk, 108_000, false), // the killing blow, overkill included
        };

        HpCheckResult? match = HpCheck.Evaluate(readings, hits, 123_000);
        HpCheckResult? doubled = HpCheck.Evaluate(readings, hits.Append(hits[1]).ToList(), 123_000);
        HpCheckResult? missing = HpCheck.Evaluate(readings, hits.Where((_, i) => i != 1).ToList(), 123_000);
        var merged = hits.Prepend(new DamageEvent(t.AddSeconds(-50), You, Berk, 24_196, false)).ToList();
        HpCheckResult? overFull = HpCheck.Evaluate(readings, merged, 123_000);

        bool matchOk = match is { Verdict: HpCheckVerdict.Match, Lost: 18_561, Counted: 18_561, Killed: true, OverFullHealth: false };
        bool doubledOk = doubled is { Verdict: HpCheckVerdict.Excess };
        bool missingOk = missing is { Verdict: HpCheckVerdict.Missing };
        bool overFullOk = overFull is { OverFullHealth: true };
        bool noReadings = HpCheck.Evaluate(new List<(DateTime, long)>(), hits, 0) is null;

        // A shield phase (Transcendent Bakarma, 2026-10-02 23:09): no reading for 15 s, 976 HP
        // lost while 252,502 damage was shown - the game counts it, the check sets it aside.
        var phaseReadings = new List<(DateTime, long)> { (t, 1_000_000), (t.AddSeconds(1), 990_000), (t.AddSeconds(16), 989_024), (t.AddSeconds(17), 979_024) };
        var phaseHits = new List<DamageEvent>
        {
            new(t, You, Berk, 500, false),
            new(t.AddSeconds(0.5), You, Berk, 10_000, false),
            new(t.AddSeconds(8), You, Berk, 252_502, false),
            new(t.AddSeconds(17), You, Berk, 10_000, false),
        };
        bool phaseOk = HpCheck.Evaluate(phaseReadings, phaseHits, 1_000_000) is { Verdict: HpCheckVerdict.Match, Shielded: 252_502, OverFullHealth: false };

        Console.WriteLine($"  -> 18,561 HP lost between two readings, 18,561 counted: match, kill seen: {matchOk}");
        Console.WriteLine($"  -> a hit counted twice reads as too much: {doubledOk}; a missed hit as too little: {missingOk}");
        Console.WriteLine($"  -> the failed attempt summed in: more damage than the boss's 123,000 HP: {overFullOk}");
        Console.WriteLine($"  -> no hit-point readings, no verdict: {noReadings}");
        Console.WriteLine($"  -> damage during a shield phase (hit points frozen) set aside: {phaseOk}");
        return matchOk && doubledOk && missingOk && overFullOk && noReadings && phaseOk;
    }

    /// <summary>Solo, the local player is only ever inferred (no party roster, no frame naming it):
    /// its row must carry the name from Settings rather than "Player #id".</summary>
    /// <summary>The class shown for another player (Stacy, 2026-12-31: a mage in PvP not shown as one).</summary>
    private static bool RunPlayerClass()
    {
        var dir = new Aion2EntityDirectory();
        // the group's shared Gladiator effect lands first: a player, of a class not known yet, then a Cleric however often it lands
        dir.NoteClass(1, "Gladiator", shared: true);
        bool sharedOnly = dir.ClassOf(1) is null && dir.IsKnownPlayer(1) && dir.NameFor(1) == "Player #1";
        dir.NoteClass(1, "Cleric");
        for (int i = 0; i < 9; i++)
        {
            dir.NoteClass(1, "Gladiator", shared: true);
        }

        bool cleric = dir.ClassOf(1) == "Cleric";
        // an id used again: ten hits of a Cleric, then a Sorcerer appears under it
        for (int i = 0; i < 10; i++)
        {
            dir.NoteClass(2, "Cleric");
        }

        dir.SetSeenProfile(2, new Aion2SeenProfile(6, 1, []));
        bool reused = dir.ClassOf(2) == "Sorcerer";
        // announced and not a hit yet: known already; and an announcement of the player before gives way to five hits of another class, not to one
        dir.SetSeenProfile(3, new Aion2SeenProfile(6, 1, []));
        bool announced = dir.ClassOf(3) == "Sorcerer";
        dir.NoteClass(3, "Ranger");
        announced &= dir.ClassOf(3) == "Sorcerer";
        for (int i = 0; i < 4; i++)
        {
            dir.NoteClass(3, "Ranger");
        }

        bool stale = dir.ClassOf(3) == "Ranger";
        Console.WriteLine($"[selftest] class of a player: shared effect {sharedOnly && cleric}, id used again {reused}, announced before the first hit {announced}, old announcement {stale}");
        return sharedOnly && cleric && reused && announced && stale;
    }

    private static bool RunAion2SoloLocalNameScenario()
    {
        Console.WriteLine("[selftest] Aion 2 solo: the local player shows the configured name:");
        var dir = new Aion2EntityDirectory();
        dir.SetConfiguredLocalName("Boulenbouche");
        dir.NoteClass(6326, "Elementalist");
        bool named = dir.InferLocalPlayer() == 6326 && dir.NameFor(6326) == "Boulenbouche" && dir.IsLocalPlayer(6326);
        Console.WriteLine($"  -> the only unnamed caster, 6326, is shown as Boulenbouche: {named}");

        // In the open world strangers around are unnamed casters too, and one hitting more than you
        // made the guess fail. Detailed stats go to the local player alone: real frames from the solo
        // Krao Cave capture (entity 11707), after a stranger (9999) out-casts it ten to one.
        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var crowd = (Aion2EntityDirectory)source.Entities;
        crowd.SetConfiguredLocalName("Boulenbouche");
        crowd.NoteClass(11707, "Elementalist");
        for (int i = 0; i < 10; i++)
        {
            crowd.NoteClass(9999, "Ranger");
        }

        bool strangerWasGuessed = crowd.InferLocalPlayer() == 9999;
        var wire = new List<byte>();
        foreach (string hex in new[] { "008DBB5B010103508B0100", "008DBB5B010101500B0000", "008DBB5B01010612DF0400",
                     "008DBB5B010103508B0100", "008DBB5B010101500B0000", "008DBB5B01010612DF0400" })
        {
            byte[] body = Convert.FromHexString(hex);
            wire.Add((byte)(body.Length + 4));
            wire.AddRange(body);
        }

        source.Ingest(Segment(9500, wire.ToArray()));
        bool statsDecide = crowd.InferLocalPlayer() == 11707 && crowd.NameFor(11707) == "Boulenbouche" && crowd.NameFor(9999) == "Player #9999";
        Console.WriteLine($"  -> in a crowd the detailed-stats frames pick the local player over a busier stranger: {strangerWasGuessed && statsDecide}");
        return named && strangerWasGuessed && statsDecide;
    }

    /// <summary>
    /// A Cleric's Divine Aura (Canyon Urugugu capture, 2026-10-02): its spawn frame names itself as
    /// owner but carries the Cleric's name, "Psefon", right after the type bytes. Its hits must be
    /// Psefon's once Psefon's id is known - they used to make an extra "Player #id" row.
    /// </summary>
    private static bool RunAion2NamedSummonScenario()
    {
        Console.WriteLine("[selftest] Aion 2 summon announced by its owner's name (real Divine Aura frames):");
        const string auraSpawn = "4136C3CD011F000106507365666F6EC0902C00400200B8D3450090624500005F44D235EC41FF1401C620C620620800006208000000000000000000000000000010D0010064000000F04902000100000000000000A08601000000000090D00300010101110181969800FFFFFFFFFFFFFFFF8075D52ABB030000C3CD01010200B8D3450090624500005F44070206FE10000002CD00A0000000D000360100001E00000000";
        const string auraHit = "0438EC91010600C3CD0150B00501020200000193D3386601000000BC50C2070100";
        var wire = new List<byte>();
        foreach (string hex in new[] { auraSpawn, auraHit })
        {
            byte[] body = Convert.FromHexString(hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        dir.Register(4350, "Psefon");
        source.Ingest(Segment(9900, wire.ToArray()));
        var hits = source.Poll(false).Damage;
        bool credited = hits.Count == 1 && hits[0].SourceObjectId == 4350 && hits[0].Amount == 962 && dir.SummonOwnerOf(26307) == 4350;
        Console.WriteLine($"  -> the Divine Aura's 962 is Psefon's: {credited}");
        return credited;
    }

    /// <summary>
    /// A Sorcerer's summon, and a monster that only looks like one (Draupnir capture, 2026-10-02,
    /// party with one Sorcerer, MaRio = 15422). Phantasmal Lakshmi (39081) strikes MaRio's Steel
    /// Barrier: a tick frame naming the monster with MaRio's Sorcerer effect. That made Lakshmi
    /// "MaRio's summon" and her blows on the party his damage. The Bittercold Wind (25323) that MaRio
    /// summons next, hitting Lakshmi with a Sorcerer skill, is his.
    /// </summary>
    private static bool RunAion2ShieldIsNoSummonScenario()
    {
        Console.WriteLine("[selftest] Aion 2 shield tick vs Sorcerer summon (real Draupnir frames):");
        const string lakshmiSpawn = "4136A9B1020C2200014123000002B9331CC7DC0BA3C6005C28C600600142001701E0C65BE0C65B640000006400000000000000000000000000000000000000000000000000000001000000000000000000000000000000000000000603110181969800FFFFFFFFFFFFFFFF8075D52ABB030000A9B1020128B9331CC7DC0BA3C6005C28C6110284969800FFFFFFFFFFFFFFFF8075D52ABB030000A9B10201B9331CC7DC0BA3C6005C28C61103BC060000FFFFFFFFFFFFFFFF8075D52ABB030000A9B10205B9331CC7DC0BA3C6005C28C601002D0000000301EE020000EE020000B67153BE00";
        const string barrierTick = "0538BE780AA9B102C4020B535C5AEA02C052E700";
        const string windSpawn = "4136EBC5011F00004B8E2C004002B9331CC7DC0BA3C6005C28C648E9AE43C3F801B645B6457A0D00007A0D0000000000000000000000000000508B010064000000F04902000100000000000000A08601000000000000E20400010101110181969800FFFFFFFFFFFFFFFF8075D52ABB030000EBC5010102B9331CC7DC0BA3C6005C28C60702063E3C000002CD008C050000D000310100002D00000000";
        const string windHit = "0438A9B1021400EBC5018227E9000302D36E135B01000000F2529105010100";
        var wire = new List<byte>();
        foreach (string hex in new[] { lakshmiSpawn, barrierTick, windSpawn, windHit })
        {
            byte[] body = Convert.FromHexString(hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        dir.Register(15422, "MaRio");
        dir.NoteClass(15422, "Sorcerer");
        dir.NoteParty(new[] { "MaRio" }, new DateTime(2026, 9, 22, 20, 0, 0, DateTimeKind.Utc));
        source.Ingest(Segment(9900, wire.ToArray()));
        var hits = source.Poll(false).Damage;
        bool lakshmiStaysMonster = dir.SummonOwnerOf(39081) is null && dir.IsKnownMonster(39081)
            && !hits.Any(h => h.SourceObjectId == 15422 && h.TargetObjectId == 15422);
        bool windIsMaRios = hits.Any(h => h.SourceObjectId == 15422 && h.TargetObjectId == 39081 && h.Skill == "Bittercold Wind")
            && dir.SummonOwnerOf(25323) == 15422;
        Console.WriteLine($"  -> Lakshmi stays a monster: {lakshmiStaysMonster}, Bittercold Wind is MaRio's: {windIsMaRios}");
        return lakshmiStaysMonster && windIsMaRios;
    }

    /// <summary>
    /// Two Sorcerers in one party (Draupnir capture, 2026-10-02 23:00): Lumy (15882) and Aurulio
    /// (16061) both summon Bittercold Winds on the same monster (46522). Each cast is announced by a
    /// no-damage frame just before the wind appears, and each wind strikes with its owner's variant
    /// of the skill (Lumy 1528024x, Aurulio 1528003x). Frames in capture order.
    /// </summary>
    private static bool RunAion2TwoSorcerersScenario()
    {
        Console.WriteLine("[selftest] Aion 2 two Sorcerers' summons (real Draupnir frames):");
        const string monsterSpawn = "4136BAEB020C22000341230000028B6CCCC64DE0044600C8D7C50098B24300FE01E0C65BE0C65B640000006400000000000000000000000000000000000000000000000000000001000000000000000000000000000000000000000603110181969800FFFFFFFFFFFFFFFF8075D52ABB030000BAEB0201288B6CCCC64DE0044600C8D7C5110284969800FFFFFFFFFFFFFFFF8075D52ABB030000BAEB02018B6CCCC64DE0044600C8D7C51103BC060000FFFFFFFFFFFFFFFF8075D52ABB030000BAEB02058B6CCCC64DE0044600C8D7C501002D0000000301EE020000EE0200000E7253C500";
        const string lumyCast = "0438BAEB0200008A7C7028E9004B02D5CB135B020000008A640200";
        const string lumyWindSpawn = "4136FC80011F0000D2902C004002B1E2BDC649CAFD4500B8D8C5D61EC340560401D24BD24B5A0E00005A0E0000000000000000000000000000E4B5010064000000F04902000100000000000000A086010000000000CE180500010101110181969800FFFFFFFFFFFFFFFF8075D52ABB030000FC80010102B1E2BDC649CAFD4500B8D8C50702060A3E000002CD001A090000D000330100002D00000000";
        const string lumyWindHit = "0438BAEB021400FC80017328E9000203F7CC135B010000008A64C30C010100";
        const string aurulioCast = "0438BAEB020000BD7D9E27E900CF02CD79135B020000009E550200";
        const string aurulioWindSpawn = "4136E3A3021F00000A8F2C004002B1E2BDC649CAFD4500B8D8C5E7420543C35E01EF3FEF3FD00E0000D00E0000000000000000000000000000508B010064000000F04902000100000000000000A08601000000000000E20400010101110181969800FFFFFFFFFFFFFFFF8075D52ABB030000E3A3020102B1E2BDC649CAFD4500B8D8C5070206BD3E000002CD00AA000000D0003C0100002D00000000";
        const string aurulioWindHit = "0438BAEB020400E3A302A127E9000203EF7A135B010000009E55DC070100";
        var wire = new List<byte>();
        foreach (string hex in new[] { monsterSpawn, lumyCast, lumyWindSpawn, lumyWindHit, aurulioCast, aurulioWindSpawn, aurulioWindHit })
        {
            byte[] body = Convert.FromHexString(hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        dir.Register(15882, "Lumy");
        dir.Register(16061, "Aurulio");
        dir.NoteClass(15882, "Sorcerer");
        dir.NoteClass(16061, "Sorcerer");
        dir.NoteParty(new[] { "Lumy", "Aurulio" }, new DateTime(2026, 9, 22, 20, 0, 0, DateTimeKind.Utc));
        source.Ingest(Segment(9900, wire.ToArray()));
        var hits = source.Poll(false).Damage;
        bool lumys = hits.Any(h => h.SourceObjectId == 15882 && h.Skill == "Bittercold Wind") && dir.SummonOwnerOf(16508) == 15882;
        bool aurulios = hits.Any(h => h.SourceObjectId == 16061 && h.Skill == "Bittercold Wind") && dir.SummonOwnerOf(37347) == 16061;
        Console.WriteLine($"  -> Lumy's wind is Lumy's: {lumys}, Aurulio's wind is Aurulio's: {aurulios}");
        return lumys && aurulios;
    }

    /// <summary>
    /// Entity ids are reused, and a monster's spawn frame does not always carry the owner block (World
    /// boss "Cursed Sword", 2026-10-08 14:34): this add (17584) spawns without it, then strikes a player
    /// (5203). The meter had run since the morning, when the id was one of the local player's spirits -
    /// summoned under one of his earlier combat ids (663). The stale owner stayed, the add's blows went to
    /// that old id, still named after him, and the overlay showed a second "Boulenbouche" (7,417 damage
    /// from 9 blows on other players). A spawn is a new entity: without an owner block it is nobody's.
    /// </summary>
    private static bool RunAion2ReusedIdSpawnScenario()
    {
        Console.WriteLine("[selftest] Aion 2 monster spawned under a former summon's id (real world boss frames):");
        const string monsterSpawn =
            "4136B089010C30009CB5230000023B4478456933144500C066C40088A44300EA01E0FA20E0FA20640000006400000000000000000000000000000000" +
            "000000F4010000F4010000010000000000000000000000000000000000000006000601001400000006FD0A00CA9D36E700";
        const string monsterHit =
            "0438D3280600B0890144A9120002020000029B1E4A0701000000904EF0030100";
        var wire = new List<byte>();
        foreach (string hex in new[] { monsterSpawn, monsterHit })
        {
            byte[] body = Convert.FromHexString(hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        dir.Register(663, "Boulenbouche");
        dir.NoteClass(663, "Elementalist");
        dir.SetSummonOwner(17584, 663);
        source.Ingest(Segment(9900, wire.ToArray()));
        var hits = source.Poll(false).Damage;
        bool monsters = hits.Count == 1 && hits[0].SourceObjectId == 17584 && hits[0].TargetObjectId == 5203;
        bool noOwner = dir.SummonOwnerOf(17584) is null && dir.IsKnownMonster(17584);
        Console.WriteLine($"  -> the blow is the monster's, not the old id's: {monsters}, nobody's summon any more: {noOwner}");
        return monsters && noOwner;
    }

    /// <summary>
    /// A Bittercold Wind summoned by a Sorcerer outside the party (World boss "Cursed Sword",
    /// 2026-10-08 14:34): the cast (2919, variant 1528012), the wind (44482) spawning 50 ms later with
    /// no owner of its own, its first blow. With the Sorcerer named and the party known, the wind used to
    /// be refused its owner - a stranger - and showed as a player of its own: some twenty "Player #id"
    /// rows in the Raid view, one per wind. The closest caster of the variant is the owner, stranger or not.
    /// </summary>
    private static bool RunAion2StrangerSummonScenario()
    {
        Console.WriteLine("[selftest] Aion 2 summon of a player outside the party (real world boss frames):");
        const string cast =
            "0438A0EE010000E716F827E900CC03F59C135B02000000B46A0200";
        const string windSpawn =
            "4136C2DB025F0000CD902C004002348AA145A84CA8C4004067C4947601420417019D88019D88015712000057120000000000000000000000000000CC" +
            "36020064000000F04902000100000000000000A08601000000000070320700010101110181969800FFFFFFFFFFFFFFFF8075D52ABB030000C2DB0201" +
            "02348AA145A84CA8C4004067C4070206670B0000B500000000001705064775696C646501000200000000000000000000000000000002CD00D2050000" +
            "D000600100002D00000000";
        const string windHit =
            "04388788011400C2DB02FB27E9000202179E135B01000000B46AB018010100";
        var wire = new List<byte>();
        foreach (string hex in new[] { cast, windSpawn, windHit })
        {
            byte[] body = Convert.FromHexString(hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        dir.Register(2919, "Sorcier");
        dir.NoteClass(2919, "Sorcerer");
        dir.NoteParty(new[] { "Boulenbouche" }, new DateTime(2026, 10, 8, 12, 0, 0, DateTimeKind.Utc));
        source.Ingest(Segment(9900, wire.ToArray()));
        var hits = source.Poll(false).Damage;
        bool sorcerers = hits.Count == 1 && hits[0].SourceObjectId == 2919 && hits[0].Skill == "Bittercold Wind";
        bool owner = dir.SummonOwnerOf(44482) == 2919;
        Console.WriteLine($"  -> the wind's blow is the Sorcerer's: {sorcerers}, the wind is his: {owner}");
        return sorcerers && owner;
    }

    /// <summary>
    /// A shield's share of a blow (Krao Cave expedition 2026-10-02 11:36, Auldor 2026-10-05 00:22): the
    /// game sends a tick naming the player's shield with the share it took (actor = the monster, target =
    /// the player), then at once the hit with the blow's FULL amount. Both counted, damage taken grew by
    /// the share (about 8 % over twelve captures). The hit points say what was lost: 5,968 -> 5,511 for a
    /// blow of 676 of which Protection Circle took 219, and 14,734 -> 11,129 for 12,328 of which Guarding
    /// Seal took 8,723. Frames in capture order: hit points, tick, hit, its no-damage notice, hit points.
    /// </summary>
    /// <summary>
    /// The Cleric's Light of Regeneration is a heal wherever it lands. In a 5v5 arena (2026-10-13 23:54)
    /// its first ticks came before anyone there had cast a class skill, so neither side was a known
    /// player yet and "player on player" could not tell: each tick counted as damage, and of its
    /// amount field - the heal still to come, 4,341 - not of the tick's own heal, 310 (30,812 of
    /// "damage" for one Cleric). The skill family now says it - as Skeeve's 0.24.2 did. Real frames.
    /// </summary>
    /// <summary>Frames framed for the wire as the game sends them: a varint length (body + 4) before each body.</summary>
    private static byte[] Wire(params string[] hexBodies)
    {
        var wire = new List<byte>();
        foreach (string hex in hexBodies)
        {
            byte[] body = Convert.FromHexString(hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        return wire.ToArray();
    }

    private static bool RunAion2FlightPositionScenario()
    {
        Console.WriteLine("[selftest] Aion 2 the player's place in flight and on the ground (real frames of 2026-10-17 and 2026-10-16):");
        var protocol = Aion2Protocol.Load();
        var directory = new Aion2EntityDirectory();
        var position = new Aion2PlayerPosition();
        var decoder = new Aion2FrameDecoder(protocol, directory, null, position);
        directory.LocalPlayerId = 43385;
        DateTime at = new(2026, 10, 17, 10, 21, 59, DateTimeKind.Utc);
        decoder.Decode(Convert.FromHexString("2937F9D202026605D047C56E2D48864DBC46E6E31A44FBA521443A85DE43DF2001"), at).ToList();
        bool flight = position.Last is { } f && Math.Abs(f.X - 106507) < 1 && Math.Abs(f.Y - 177595) < 1;
        decoder.Decode(Convert.FromHexString("2A37F9D2021E414BF8B4BD23445EAF3B44952DACC2C62201"), at).ToList();
        bool gliding = position.IsGliding(at.AddMilliseconds(200));
        var ahead = position.Predicted(at.AddMilliseconds(500));
        bool glides = ahead is { } a && Math.Abs(a.X - (106507 + 655.0 * 0.5)) < 2 && Math.Abs(a.Y - (177595 + 750.7 * 0.5)) < 2;
        bool stops = position.Predicted(at.AddSeconds(3)) is { } still && Math.Abs(still.X - 106507) < 1;
        Console.WriteLine($"  -> in flight (one byte before the place): {flight}; velocity read: {gliding}; arrow 0.5 s ahead at {ahead?.X:F0} / {ahead?.Y:F0}: {glides}; stale velocity ignored: {stops}");
        directory.LocalPlayerId = 3301;
        decoder.Decode(Convert.FromHexString("2937E51903031518DA47DD9A52C7C0147C463DF2BCC3E52DC2C44C397E4247B6"), at.AddSeconds(5)).ToList();
        bool ground = position.Last is { } g && Math.Abs(g.X - 111664) < 1 && Math.Abs(g.Y - -53915) < 1;
        Console.WriteLine($"  -> on the ground (two bytes before the place): {ground}");
        return flight && gliding && glides && stops && ground;
    }

    private static bool RunAion2HiddenCubeScenario()
    {
        Console.WriteLine("[selftest] Aion 2 Hidden Cube announced and gone (real frames of 2026-10-10 and 2026-10-16):");
        const string cube = "3436BCB8020400A74F120084E5D7C7EE08B1C7008CE146000000000000B4400101068B7E8F25A10100000000000000000000AB7DD84A070000";
        const string gather = "3436B8D60204006CE3160000585FC740720C48008881460000000000000000010106F6A67346A1010000000000000000000088D390B2070000";
        const string gone = "3536BCB802040300";
        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        byte[] first = Wire(cube, gather);
        source.Ingest(Segment(100, first));
        DateTime at = new(2026, 9, 22, 20, 0, 1, DateTimeKind.Utc);
        var live = source.Cubes.Live(at);
        bool seen = live.Count == 1 && Math.Abs(live[0].X - -110539) < 1 && Math.Abs(live[0].Y - -90642) < 1;
        double? meters = source.Cubes.NearestMeters(-110539 + 1000, -90642, at);
        Console.WriteLine($"  -> one cube (the gathering spot ignored) at -110539, -90642: {seen}; 10 m away from x+1000: {meters:F1}");
        source.Ingest(Segment(100 + (uint)first.Length, Wire(gone)));
        bool removed = source.Cubes.Live(at).Count == 0;
        bool curve = Aion2HiddenCubes.BeepInterval(60) == 2.0 && Aion2HiddenCubes.BeepInterval(3) == 0.15 && Aion2HiddenCubes.BeepInterval(0.5) == 0.15
            && Aion2HiddenCubes.BeepInterval(200) == 2.0 && Math.Abs(Aion2HiddenCubes.BeepInterval(31.5) - 1.075) < 0.001;
        bool expires = source.Cubes.Live(at.AddMinutes(10)).Count == 0;
        Console.WriteLine($"  -> gone after its removal frame: {removed}; beep every 2 s at 60 m, 0.15 s at 3 m: {curve}; an old cube expires: {expires}");
        return seen && meters is > 9.99 and < 10.01 && removed && curve && expires;
    }

    private static bool RunAion2RegenerationHealScenario()
    {
        Console.WriteLine("[selftest] Aion 2 Light of Regeneration is a heal (real arena frames):");
        string[] ticks =
        {
            "0538D5470B8605681378DD65F521B60252C60401",
            "0538BC1C0B8605721378DD65A722B90252C60401",
        };
        var wire = new List<byte>();
        foreach (string hex in ticks)
        {
            byte[] body = Convert.FromHexString(hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        source.Ingest(Segment(100, wire.ToArray()));
        var events = source.Poll(false).Damage;
        bool heals = events.Count == 2 && events.All(e => e.IsHeal && e.SkillId == 17090130 && e.SourceObjectId == 646)
            && events.Select(e => (e.TargetObjectId, e.Amount)).SequenceEqual(new[] { (9173, 310L), (3644, 313L) });
        Console.WriteLine($"  -> Cleric 646's two ticks heal 9173 for 310 and 3644 for 313, no damage of 4,341 / 4,391: {heals}");
        return heals;
    }

    private static bool RunAion2ShieldShareScenario()
    {
        Console.WriteLine("[selftest] Aion 2 shield's share of a blow (real Krao Cave / Auldor frames):");
        string[] circle =
        {
            "008DF60B0201005017000000000000",
            "0538F60B0A968402850113B7A36FDB0112CC1D01",
            "0438F60B4600968402C6BD120007020000026321520701000000904EA4050113B7A36F0100",
            "0438F60B0000968402C6BD120007026421520701000000904E0100",
            "008DF60B0201008715000000000000",
        };
        string[] seal =
        {
            "008D96300201008E39000000000000",
            "053896300ACEEE03920A2FF5FE4B9344B18CC200",
            "043896304400CEEE031A6E18001D023D028B0902000000904EA860012FF5FE4B0200",
            "043896300001CEEE031A6E18001D063E028B0902000000904E01064DF4000200",
            "008D9630020100792B000000000000",
        };

        bool ok = true;
        foreach ((string[] frames, int player, string shield) in new[] { (circle, 1526, "Protection Circle"), (seal, 6166, "Guarding Seal") })
        {
            var wire = new List<byte>();
            foreach (string hex in frames)
            {
                byte[] body = Convert.FromHexString(hex);
                int length = body.Length + 4;
                while (length >= 0x80)
                {
                    wire.Add((byte)(length & 0x7f | 0x80));
                    length >>= 7;
                }

                wire.Add((byte)length);
                wire.AddRange(body);
            }

            using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
            var dir = (Aion2EntityDirectory)source.Entities;
            dir.NoteClass(player, "Templar");
            source.Ingest(Segment(9900, wire.ToArray()));
            var taken = source.Poll(false).Damage.Where(e => e.TargetObjectId == player && !e.IsHeal).ToList();
            var hp = dir.HitPoints.SamplesAround(player, DateTime.MinValue, DateTime.MaxValue);
            long lost = hp.Count == 2 ? hp[0].Hp - hp[1].Hp : -1;
            bool asLost = taken.Count == 1 && taken[0].Amount == lost;
            bool noShieldBlow = taken.All(e => e.Skill != shield);
            Console.WriteLine($"  -> {shield}: damage taken {taken.Sum(e => e.Amount):N0} = hit points lost {lost:N0}: {asLost}, the share is no blow of its own: {noShieldBlow}");
            ok &= asLost && noShieldBlow;
        }

        return ok;
    }

    /// <summary>
    /// The field between a hit's count and its damage is a varint, not two bytes (Necromancer Duanka,
    /// 2026-10-10 14:18). It reads like a damage multiplier - 10000 for most hits, 12900 or so with a
    /// buff - and past 16383 it takes three bytes: under the Ranger's buffs (16400), the damage was read
    /// from that third byte and every such hit came out as 1. The HP check fell to 96.5 % (Duanka) and
    /// 97.9 % (Watchdog Kwapo); the hits were missing only while the buffs ran. Four clean sequences:
    /// the boss's hit points, one such hit, the hit points again - lost exactly the hit's damage.
    /// </summary>
    private static bool RunAion2LongBoostFieldScenario()
    {
        Console.WriteLine("[selftest] Aion 2 hit with a three-byte boost field (real Duanka frames):");
        string[][] sequences =
        {
            new[] { "008DA1DE01020100D3175B0000000000", "0438A1DE010400A2576886E100DE03AB80185801000000908001C30C0100", "008DA1DE0102010090115B0000000000" },
            new[] { "008DA1DE010201001F285A0000000000", "0438A1DE013400A25786D0DA00E1036374795501000000908001B0170104AB02AB02AB02AB020100", "008DA1DE010201006F1C5A0000000000" },
            new[] { "008DA1DE010201006FF8590000000000", "0438A1DE013400A25786D0DA00E1026D747955020000009080019E0C01049C019C019C019C010200", "008DA1DE0102010051F2590000000000" },
            new[] { "008DA1DE0102010040ED590000000000", "0438A1DE010600A257079CE000E502040000C7F2BC5701000000908001BF080100", "008DA1DE0102010001E9590000000000" },
        };

        const int duanka = 28449;
        bool ok = true;
        foreach (string[] frames in sequences)
        {
            var wire = new List<byte>();
            foreach (string hex in frames)
            {
                byte[] body = Convert.FromHexString(hex);
                int length = body.Length + 4;
                while (length >= 0x80)
                {
                    wire.Add((byte)(length & 0x7f | 0x80));
                    length >>= 7;
                }

                wire.Add((byte)length);
                wire.AddRange(body);
            }

            using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
            var dir = (Aion2EntityDirectory)source.Entities;
            source.Ingest(Segment(9900, wire.ToArray()));
            var hits = source.Poll(false).Damage.Where(e => e.TargetObjectId == duanka && !e.IsHeal).ToList();
            var hp = dir.HitPoints.SamplesAround(duanka, DateTime.MinValue, DateTime.MaxValue);
            long lost = hp.Count == 2 ? hp[0].Hp - hp[1].Hp : -1;
            bool exact = hits.Count == 1 && hits[0].Amount == lost;
            Console.WriteLine($"  -> {(hits.Count == 1 ? hits[0].Skill : "?")}: damage {hits.Sum(e => e.Amount):N0} = hit points lost {lost:N0}: {exact}");
            ok &= exact;
        }

        return ok;
    }

    /// <summary>
    /// A player's guild on a server other than Kaisinel (Draupnir capture, 2026-10-02 22:35): the
    /// nickname frame of Miliria (16372) carries her server id 1303 (17 05) and her guild
    /// "Convèrgence" further on. The frame is its real prefix, cut after the guild name.
    /// </summary>
    private static bool RunAion2GuildScenario()
    {
        Console.WriteLine("[selftest] Aion 2 guild behind the server id (real Draupnir nickname frame, server 1303):");
        const string nickname = "4536F47F0320A00107074D696C697269611E00000001028012869FD3C63950104700CB0947753F804366B601F142F1420A0C00000A0C00000000000000000000B0940100B094010000000000F049020001000000A0860100A086010084DE010000E2040001000000017FD3CC011705EA000000000017050C436F6E76C3A87267656E636501000200";
        byte[] body = Convert.FromHexString(nickname);
        var wire = new List<byte>();
        int length = body.Length + 4;
        while (length >= 0x80)
        {
            wire.Add((byte)(length & 0x7f | 0x80));
            length >>= 7;
        }

        wire.Add((byte)length);
        wire.AddRange(body);

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        source.Ingest(Segment(9900, wire.ToArray()));
        source.Poll(false);
        bool ok = dir.NameFor(16372) == "Miliria" && dir.GuildOf(16372) == "Convèrgence";
        Console.WriteLine($"  -> Miliria of guild Convèrgence: {ok}");

        // A player without a guild (Jungkook, 3999, Draupnir capture 23:00): no guild run in the frame, and the
        // bytes near its end that look like "server id + name" ("odd") are no guild.
        const string noGuild = "45369F1F0530A40107084A756E676B6F6F6B1100000001010892A84BE347FD81C3C7C01134467AE0B0438FFB181395443D8802C398BFCF4101B41ACD4E64090000640900000000000000000000B8B40100B8B4010048580000F049020001000000A0860100A08601000A1400005C120500017FD3CC01A96B220117050A1111E1FA2B08FFFFFFFFFFFFFFFF8075D52ABB0300009F1F04001E0CD147F387324700FEDA461116019C3308FFFFFFFFFFFFFFFF8075D52ABB0300009F1F031E0CD147F387324700FEDA46111D41A93608FFFFFFFFFFFFFFFF8075D52ABB0300009F1F031E0CD147F387324700FEDA46111E61153208FFFFFFFFFFFFFFFF8075D52ABB0300009F1F081E0CD147F387324700FEDA461121E12F3808FFFFFFFFFFFFFFFF8075D52ABB0300009F1F021E0CD147F387324700FEDA46112281B63908FFFFFFFFFFFFFFFF8075D52ABB0300009F1F021E0CD147F387324700FEDA46112321082F08FFFFFFFFFFFFFFFF8075D52ABB0300009F1F031E0CD147F387324700FEDA46113B81812D08FFFFFFFFFFFFFFFF8075D52ABB0300009F1F0C7D39DF47E2B03AC700504C46113CC18E3008FFFFFFFFFFFFFFFF8075D52ABB0300009F1F08B87D39DF47E2B03AC700504C46119704A1223508FFFFFFFFFFFFFFFF8075D52ABB0300009F1F07C2A4DE472F4E3BC700304C460FB7A793060A0100000000000000000000000000030000000000000000000000000EB688890C0A0200000000000000005758CA010003000000000000000000000000BB0E570F8B0C000300000000000000002860CA0100030000000000000000000000000E787B860C000400000000000000001D0ECA010003000000000000000000000000BB0E1802880C000500000000000000001E0ECA0100030000000000000000000000000EF8958C0C00060000000000000000098FCA010003000000000000000000000000BB0E9E1C8E0C000700000000000000000000000000030000000000000000000000000E82CA8F0C000800000000000000002B60CA010003000000000000000000000000BB0E785C7C12000900000000000000000000000000030000000000000000000000000E1EE37D12000A0000000000000000000000000003000000000000000000000000BB0E25317E12000B00000000000000000000000000030000000000000000000000000E00000000000C0000000000000000000000000000BB0E00000000000D00000000000000000000000000000E00000000000E00000000000000000000000000007B0E00000000000F00000000000000000000000000000E0801409403000000170504CD003C000000CE0048F4FFFFD00037010000270248F4FFFF2900000000000000DE020000DE020C80646456646456643072646E6464641664647864646464647488644C64646464646464648C9794947C64645A64649C31646D799465206F3B64656464345465657952746F64655B6F786465977952649C799F30276488486C00006464646664646464646451977F6464646457B96C7201010201010264646479736766FF0026FF4D00220D0D271A1A64FFFFFFFFFFFF0000FFFFFF591C1C650202020202023C28660000006F32549A825EC766300F0683006773493C64006E6E5B1C0A3D3C006E8484846E6F0066260D0D460000680A0808500000006F571F1F6E6F00006E7E7E7E6F6F006F0100002900006A3D30233D000066380B0DAC0079056EFFFFFF6E6F0065200C083D6C190C036F6464650D0E0E";
        byte[] noGuildBody = Convert.FromHexString(noGuild);
        var noGuildWire = new List<byte>();
        int noGuildLength = noGuildBody.Length + 4;
        while (noGuildLength >= 0x80)
        {
            noGuildWire.Add((byte)(noGuildLength & 0x7f | 0x80));
            noGuildLength >>= 7;
        }

        noGuildWire.Add((byte)noGuildLength);
        noGuildWire.AddRange(noGuildBody);
        source.Ingest(Segment(9900 + (uint)wire.Count, noGuildWire.ToArray()));
        source.Poll(false);
        bool none = dir.NameFor(3999) == "Jungkook" && dir.GuildOf(3999) is null;
        Console.WriteLine($"  -> Jungkook without a guild gets none: {none}");
        return ok && none;
    }

    /// <summary>
    /// The meter started inside a dungeon (Draupnir capture replayed from 23:08:20, 2026-10-02):
    /// the real party roster names Butterfinger, Lumy, Aurulio, Keraut and Boulenbouche with their
    /// class codes (32 Cleric, 26/27 Sorcerer, 10 Templar, 21 Elementalist). Keraut, Lumy and
    /// Aurulio are named, the local player is Boulenbouche, and the Cleric 3415 fights the boss
    /// unnamed: being the party's only Cleric without an id, it is Butterfinger. A Cleric that
    /// used two skills only (a summon whose owner is unknown) does not count.
    /// </summary>
    private static bool RunAion2PartyByClassScenario()
    {
        Console.WriteLine("[selftest] Aion 2 party member named by class (real Draupnir roster):");
        const string roster = "0297B86E030009466C7574736368696505DF2709000003F1AC030000000009FF0203051E01F1AC0300000000090C42757474657266696E676572200000002D000000F30200000009D61004D396000000000000000F0000000000000001011E024CBE030000001505044C756D791A0000002D000000EA0300001505D61004D8CC00000000000000470000000000000001011E03627003000000000907417572756C696F1B0000002D000000E20300000009D61004E3AF000000000000004B0000000000000001011E04D730040000001505064B65726175740A0000002D00000083030000071505D6100417B100000000000000200000000000000001011E05068E0300000017050C426F756C656E626F75636865150000002D000000910400001705D6100423D70000000000000034000000000000000101000A";
        byte[] body = Convert.FromHexString(roster);
        var wire = new List<byte>();
        int length = body.Length + 4;
        while (length >= 0x80)
        {
            wire.Add((byte)(length & 0x7f | 0x80));
            length >>= 7;
        }

        wire.Add((byte)length);
        wire.AddRange(body);

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        dir.SetConfiguredLocalName("Boulenbouche");
        dir.Register(8485, "Keraut");
        dir.Register(15882, "Lumy");
        dir.Register(16061, "Aurulio");
        foreach ((int id, string cls) in new[] { (8485, "Templar"), (15882, "Sorcerer"), (16061, "Sorcerer"), (2657, "Elementalist"), (3415, "Cleric"), (39712, "Cleric") })
        {
            dir.NoteClass(id, cls);
        }

        for (int i = 0; i < 10; i++)
        {
            dir.NoteDetailedStats(2657);
        }

        source.Ingest(Segment(9900, wire.ToArray()));
        source.Poll(false);
        const int Boss = 21098;
        dir.NoteMonsterHit(8485, Boss, 12060140);
        dir.NoteMonsterHit(39712, Boss, 17150002);
        dir.NoteMonsterHit(39712, Boss, 17150003);
        bool notYet = dir.NameFor(3415) == "Player #3415";
        foreach (int skill in new[] { 17730001, 17010000, 17020000, 17040000 })
        {
            dir.NoteMonsterHit(3415, Boss, skill);
        }

        bool named = dir.NameFor(3415) == "Butterfinger" && dir.NameFor(39712) == "Player #39712";
        Console.WriteLine($"  -> unnamed until the Cleric is told from a summon: {notYet}; then Butterfinger, the summon left alone: {named}");
        return notYet && named;
    }

    // The party roster of the Canyon Urugugu run (2026-10-03): Azaëde, Boulenbouche, Kayzia, Knouo, Saydo.
    private const string CanyonUruguguRoster = "0297723205001244C3A97061727420696D6DC3A9646961742E05CC2709000003038C030000001705FF0203051E01038C03000000170507417A61C3AB6465220000002D000000D60500001705D210048F1901000000000000320000000000000001011E02068E0300000017050C426F756C656E626F75636865150000002D000000780500001705D21004BEF900000000000000370000000000000001011E03E14E030000001705064B61797A69611E0000002D000000060700001705D21004A149010000000000003C0000000000000001011E04AC8603000000FD08054B6E6F756F100000002D000000AB05000001FD08D210040718010000000000004400000000000000010200050000000000000000000000000000000000000000000400000000000000000000000004";

    /// <summary>
    /// Canyon Urugugu, recording started mid-fight (2026-10-03): the real party roster lists Azaëde,
    /// a name of 6 characters and 7 bytes - counting characters dropped her from the party. And a
    /// Divine Aura (46606) whose spawn was never seen hits Divine Auldor (36047): the party's only
    /// Cleric, Kayzia (250), owns it.
    /// </summary>
    private static bool RunAion2AccentAndLeftoverSummonScenario()
    {
        Console.WriteLine("[selftest] Aion 2 accented party member and a summon from before the recording (real Canyon Urugugu frames):");
        const string auraHit = "0438CF990224008EEC0286B10501020293D3386601000000DA65A516029D029D020100";
        var wire = new List<byte>();
        foreach (string hex in new[] { CanyonUruguguRoster, auraHit })
        {
            byte[] body = Convert.FromHexString(hex);
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        dir.Register(250, "Kayzia");
        dir.NoteClass(250, "Cleric");
        source.Ingest(Segment(9900, wire.ToArray()));
        var hits = source.Poll(false).Damage;
        bool azaede = dir.PartyNames.Contains("Aza\u00EBde") && dir.PartyNames.Contains("Kayzia");
        bool aura = hits.Count == 1 && hits[0].SourceObjectId == 250 && dir.SummonOwnerOf(46606) == 250;
        Console.WriteLine($"  -> Azaëde in the party: {azaede}; the Divine Aura's hit is Kayzia's: {aura}");
        return azaede && aura;
    }

    /// <summary>
    /// Canyon Urugugu again (2026-10-03, recording started mid-fight): Boulenbouche's Ancient Spirit
    /// (55023) hits Divine Auldor (36047) with its basic attack (100051), an id that names no class.
    /// Its first hit comes before anyone is known and stays its own; once the roster names
    /// Boulenbouche, the party's only Elementalist, the next one is his - and the first is handed
    /// over to him (Reattribute). Before, the spirit stayed a "Player #55023" row for the whole run.
    /// </summary>
    private static bool RunAion2SpiritBasicAttackScenario()
    {
        Console.WriteLine("[selftest] Aion 2 a spirit's basic attack from before the recording (real Canyon Urugugu frames):");
        const string spiritHit = "0438CF99020600EFAD03D3860100100204000279AA980001000000C66583080100";
        static byte[] Wire(params string[] frames)
        {
            var wire = new List<byte>();
            foreach (string hex in frames)
            {
                byte[] body = Convert.FromHexString(hex);
                int length = body.Length + 4;
                while (length >= 0x80)
                {
                    wire.Add((byte)(length & 0x7f | 0x80));
                    length >>= 7;
                }

                wire.Add((byte)length);
                wire.AddRange(body);
            }

            return wire.ToArray();
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        var aggregator = new LiveAggregator();
        byte[] first = Wire(spiritHit);
        source.Ingest(Segment(9900, first));
        aggregator.IngestEvents(source.Poll(false).Damage);
        bool unknownAtFirst = aggregator.Events.Count == 1 && aggregator.Events[0].SourceObjectId == 55023;

        dir.Register(24, "Boulenbouche");
        dir.NoteClass(24, "Elementalist");
        source.Ingest(Segment(9900 + (uint)first.Length, Wire(CanyonUruguguRoster, spiritHit)));
        var later = source.Poll(false).Damage;
        foreach ((int summon, int owner) in dir.DrainResolvedOwners())
        {
            aggregator.Reattribute(summon, owner);
        }

        aggregator.IngestEvents(later);
        bool his = later.Count == 1 && later[0].SourceObjectId == 24 && dir.SummonOwnerOf(55023) == 24;
        bool allHis = aggregator.Events.Count == 2 && aggregator.Events.All(ev => ev.SourceObjectId == 24);
        Console.WriteLine($"  -> first hit on the spirit itself: {unknownAtFirst}; the next is Boulenbouche's: {his}; both his in the end: {allHis}");
        return unknownAtFirst && his && allHis;
    }

    /// <summary>
    /// The boss that heals itself by what it takes (capture 2026-10-03 23:37, real frames in their
    /// order): a Drill Dart tick (189), its hit points 665,980, the tick of its own effect 160466011
    /// set off by the Ranger's Deadshot (122,788), the Deadshot itself (30,697), its hit points
    /// 758,071, a Rooting Eye (838). The 122,788 is the boss healing itself, not the Ranger's
    /// damage, and with it the HP check matches: 665,980 - 758,071 + 122,788 = 30,697 lost.
    /// </summary>
    private static bool RunAion2BossSelfHealScenario()
    {
        Console.WriteLine("[selftest] Aion 2 a boss healing itself by the hits it takes (real frames, 2026-10-03 23:37):");
        string[] frames =
        {
            "0538A2BC020AB4360D5699BE53BD012464D600",
            "008DA2BC020201007C290A0000000000",
            "0538A2BC020AB436175B849009A4BF0783C7D500",
            "0438A2BC023600B43683C7D500EE0280000118A1815301000000FA60E9EF0104FD17FD17FD17FD170100",
            "008DA2BC0202010037910B0000000000",
            "0438A2BC020600B436575FE100F002000001073E095801000000FA60C6060100",
        };

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        var events = new List<DamageEvent>();
        uint seq = 9900;
        DateTime at = new(2026, 10, 3, 21, 37, 10, DateTimeKind.Utc);
        foreach (string hex in frames)
        {
            byte[] body = Convert.FromHexString(hex);
            var wire = new List<byte>();
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
            source.Ingest(Segment(seq, wire.ToArray()) with { Timestamp = at });
            events.AddRange(source.Poll(false).Damage);
            seq += (uint)wire.Count;
            at = at.AddMilliseconds(50);
        }

        const int Boss = 40482, Ranger = 6964;
        bool heal = events.Any(e => e.IsHeal && e.SourceObjectId == Boss && e.TargetObjectId == Boss && e.Amount == 122_788);
        long rangerDamage = events.Where(e => !e.IsHeal && e.SourceObjectId == Ranger).Sum(e => e.Amount);
        var readings = dir.HitPoints.SamplesAround(Boss, DateTime.MinValue, DateTime.MaxValue).Select(s => (s.At, s.Hp)).ToList();
        HpCheckResult? check = HpCheck.Evaluate(readings, events.Where(e => e.TargetObjectId == Boss).ToList(), 869_128);
        bool matches = check is { Verdict: HpCheckVerdict.Match, Lost: 30_697, Counted: 30_697, Healed: 122_788 };
        Console.WriteLine($"  -> the 122,788 is the boss healing itself: {heal}; the Ranger's damage 189 + 30,697 + 838: {rangerDamage == 31_724}; HP check {check?.Ratio:P0}: {matches}");
        return heal && rangerDamage == 31_724 && matches;
    }

    /// <summary>
    /// Hits of skills the rDPS watchlist names as target debuffs are damage (real frames): Kayzia's
    /// Chain of Torment on the boss (2026-10-04 00:16, a critical 21,818) and a Templar's Taunt on
    /// the expedition boss (2026-10-02 11:36, 3,010). Both used to be dropped as buffs; with them
    /// the HP check of each fight reads 100.0 %.
    /// </summary>
    private static bool RunAion2UsefulHealScenario()
    {
        Console.WriteLine("[selftest] Aion 2 heals count only the hit points they filled (no overheal):");
        var hp = new AionDPS.Aion2.Aion2HitPoints();
        var useful = new AionDPS.Aion2.Aion2EffectiveHeal(hp, id => id == 7);
        DateTime t = new(2026, 12, 5, 11, 52, 0);
        void Read(long value, double s) { hp.Note(7, t.AddSeconds(s), value); useful.NoteReading(7, t.AddSeconds(s), value); }
        long Heal(int target, long amount, double s) => useful.Apply(new[] { new DamageEvent(t.AddSeconds(s), 3, target, amount, IsHeal: true) }).Sum(e => e.Amount);
        Read(30_000, 0);                    // full
        Read(20_000, 1);
        long a = Heal(7, 4_000, 1.1);       // 10,000 missing: all of it
        long b = Heal(7, 8_000, 1.2);       // 6,000 left missing
        long c = Heal(7, 5_000, 1.3);       // full: nothing
        useful.Apply(new[] { new DamageEvent(t.AddSeconds(1.4), 99, 7, 3_000, IsHeal: false) });
        long d = Heal(7, 5_000, 1.5);       // a blow of 3,000 since: 3,000
        long e = Heal(7, 5_000, 9);         // no reading for 8 s: raw
        long f = Heal(42, 5_000, 1.5);      // not a player (a boss healing itself): raw
        Read(0, 10);
        long g = Heal(7, 5_000, 10.1);      // dead: nothing
        bool ok = a == 4_000 && b == 6_000 && c == 0 && d == 3_000 && e == 5_000 && f == 5_000 && g == 0;
        Console.WriteLine($"  -> {a} {b} {c} {d} {e} {f} {g} (expected 4000 6000 0 3000 5000 5000 0): {ok}");
        return ok;
    }

    private static bool RunAion2DebuffHitsScenario()
    {
        Console.WriteLine("[selftest] Aion 2 hits of target-debuff skills are damage (real frames):");
        bool Decodes(string hex, int actor, int target, string skill, long amount)
        {
            using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
            byte[] body = Convert.FromHexString(hex);
            var wire = new List<byte>();
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
            source.Ingest(Segment(9900, wire.ToArray()));
            var hits = source.Poll(false).Damage;
            return hits.Count == 1 && !hits[0].IsHeal && hits[0].SourceObjectId == actor && hits[0].TargetObjectId == target
                && hits[0].Skill == skill && hits[0].Amount == amount;
        }

        bool chain = Decodes("04389D82021600F93EA07804014F038800018B1EBF6501000000DA65BAAA010100", 8057, 33053, "Chain of Torment", 21_818);
        bool taunt = Decodes("0438C5CE011600A829C0EFB8006A038000010BA73D4801000000D859C2170100", 5288, 26437, "Taunt", 3_010);
        Console.WriteLine($"  -> Chain of Torment 21,818 counted: {chain}; Taunt 3,010 counted: {taunt}");
        return chain && taunt;
    }

    /// <summary>Name, guild and local-player frames from real captures: the "player seen" frame
    /// (0x048d, your own entry from the 20:16 session) and the party roster + nickname frames (the
    /// 23:02 instance run; nickname frames are the real prefix of the frame, cut after the name).</summary>
    private static bool RunAion2NamesScenario()
    {
        Console.WriteLine("[selftest] Aion 2 names, guild and local player (real frames):");
        static byte[] Record(string hex)
        {
            byte[] body = Convert.FromHexString(hex);
            var wire = new List<byte>();
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
            return wire.ToArray();
        }

        Aion2Protocol protocol = Aion2Protocol.Load();

        // 1) Open world: one "player seen" frame names the combat id 1086 and its guild.
        using var world = new Aion2PacketCombatSource(protocol);
        world.Ingest(Segment(100, Record("048d8484030e4ea800be081805044161687a08416b617473756b69010000000000000100")));
        var worldEntities = (Aion2EntityDirectory)world.Entities;
        bool seenNamed = worldEntities.NameFor(1086) == "Aahz" && worldEntities.GuildOf(1086) == "Akatsuki";

        // 2) Configured own name marks the local player without any party.
        worldEntities.SetConfiguredLocalName("Aahz");
        bool configuredLocal = worldEntities.IsLocalPlayer(1086) && !worldEntities.IsLocalPlayer(1087);

        // 3) Party: roster lists five names; four members get nickname frames, the fifth - the
        //    local player, who casts Gladiator skills - is the one left over.
        using var party = new Aion2PacketCombatSource(protocol);
        const string rosterHex = "02971c590000134573206765687420736f666f7274206c6f732e05cb2709000003ae2e030000001805ff0103051e01ae2e0300000018050950656e63696c676f6e120000001e000000c40100001805d810048b5800000000000000210000000000000001011e02353b030000001805044161687a060000001e000000b10100001805d81004e25600000000000000570000000000000001011e03434a0300000018050a426f6168616e636f6f6b1e0000001e000000a10100001805d81004a44e00000000000000200000000000000001011e042b3003000000180509436172616d656c6c79220000001e00000070010000011805d810040749000000000000001c00000000000000010100050000000000000000000000000000000000000000000400000000000000000000000004";
        string[] nicknameHex =
        {
            "4536ea1b17b0a001070950656e63696c676f6e12000000",           // 3562 Pencilgon
            "4536b81c1730a001070a426f6168616e636f6f6b1e000000",         // 3640 Boahancook
            "4536e11b17b0a0010709436172616d656c6c7922000000",           // 3553 Caramelly (same layout, built like the two above)
        };
        var wire = new List<byte>(Record(rosterHex));
        foreach (string hex in nicknameHex)
        {
            wire.AddRange(Record(hex));
        }

        // The local player's own Gladiator hit (real frame, actor id 1086), so a known player
        // without a nickname frame exists.
        wire.AddRange(Record("04388484030600be08fe26a8004f02000002433baf4101000000ba4ffd020100"));
        party.Ingest(Segment(5000, wire.ToArray()));
        var partyEntities = (Aion2EntityDirectory)party.Entities;
        bool othersNamed = partyEntities.NameFor(3562) == "Pencilgon" && partyEntities.NameFor(3640) == "Boahancook" && partyEntities.NameFor(3553) == "Caramelly";
        bool localFromRoster = partyEntities.LocalPlayerId == 1086 && partyEntities.NameFor(1086) == "Aahz";
        // Shown, but not saved as the own name: only the own character record is trusted for that
        // (a leftover guess once saved a team mate's name once the roster was read on every server).
        bool learned = partyEntities.LearnedLocalName is null;

        Console.WriteLine($"  -> player-seen frame names the id and its guild (Aahz / Akatsuki): {seenNamed}");
        Console.WriteLine($"  -> the configured character name marks the local player: {configuredLocal}");
        Console.WriteLine($"  -> nickname frames name the other members: {othersNamed}");
        Console.WriteLine($"  -> the roster's leftover name is the local player's (Aahz), shown but not saved: {localFromRoster && learned}");
        return seenNamed && configuredLocal && othersNamed && localFromRoster && learned;
    }

    /// <summary>A capture that starts in the middle of a connection begins in the middle of a frame.
    /// The reassembler must find the next real frame boundary and decode from there on, instead of
    /// locking onto a bogus length and swallowing the rest (what a mid-session meter start did).</summary>
    private static bool RunAion2MidStreamScenario()
    {
        Console.WriteLine("[selftest] Aion 2 capture starting mid-connection:");
        string[] bodies =
        {
            "04388484030600be08fe26a8004f02000002433baf4101000000ba4ffd020100",
            "04388484032600be08fe26a8005703000002433baf4101000000ba4fcc0401020100",
            "04388484032600be080e4ea8004b02000002837dbe4101000000ba4fb00301010100",
            "0438be080400be0857fcb2004a020792ea4501000000ba4f410100",
        };
        var wire = new List<byte>();
        for (int round = 0; round < 6; round++)
        {
            foreach (string hex in bodies)
            {
                byte[] body = Convert.FromHexString(hex);
                int length = body.Length + 4;
                while (length >= 0x80)
                {
                    wire.Add((byte)(length & 0x7f | 0x80));
                    length >>= 7;
                }

                wire.Add((byte)length);
                wire.AddRange(body);
            }
        }

        Aion2Protocol protocol = Aion2Protocol.Load();
        int total = 24;
        var results = new List<(int Cut, int Events)>();
        foreach (int cut in new[] { 0, 3, 11, 25, 40 })
        {
            using var source = new Aion2PacketCombatSource(protocol);
            source.Ingest(Segment(7000, wire.Skip(cut).ToArray()));
            results.Add((cut, source.Poll(false).Damage.Count));
        }

        // From offset 0 everything decodes; from any cut the first frame is damaged, then sync
        // needs three frames in a row, so at most a few of the 24 may be lost - never most of them.
        bool clean = results[0].Events == total;
        bool recovers = results.Skip(1).All(r => r.Events >= total - 6);
        Console.WriteLine($"  -> decoded frames by cut offset (of {total}): {string.Join(", ", results.Select(r => $"{r.Cut}:{r.Events}"))}");
        Console.WriteLine($"  -> whole stream decodes / a mid-stream start loses at most the first few frames: {clean && recovers}");
        return clean && recovers;
    }

    /// <summary>
    /// A zone change gives the local player a new combat id (2026-10-11 16:46: a Water Spirit's two
    /// blows under the old id made a second "Boulenbouche" row). The real character record of
    /// <see cref="RunAion2CharacterScenario"/> (Aahz, 331), then the same record under a new id (2037,
    /// the id's varint changed): the spirit still out follows to the new id, the old id's events merge
    /// into it - one row - and the old id keeps neither the name nor the class (the server hands it to
    /// something else later).
    /// </summary>
    private static bool RunAion2LocalIdMovedScenario()
    {
        Console.WriteLine("[selftest] Aion 2 local player's new combat id after a zone change:");
        const string record = "3336cb025fa1c12837044161687a18050600000001210000000000000000000000b6ec460f8ac1900600010000000000000000000000000003000000000000000000000000990eb788890c000200000000000000000000000000030000000000000000000000000e570f8b0c00030000000000000000000000000003000000000000000000000000dd0e777b860c000400000000000000000000000000030000000000000000000000000e1702880c00050000000000000000000000000003000000000000000000000000dd0efe958c0c000600000000000000000000000000030000000000000000000000000e961c8e0c00070000000000000000000000000003000000000000000000000000dd0e36a38f0c000800000000000000000000000000030000000000000000000000000e7e5c7c1200090000000000000000000000000003000000000000000000000000dd0e2e0a7e12000a00000000000000000000000000030000000000000000000000000e2c0a7e12000b0000000000000000000000000003000000000000000000000000dd0e0000000000";
        byte[] Wire(string hex)
        {
            byte[] body = Convert.FromHexString(hex);
            var wire = new List<byte>();
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
            return wire.ToArray();
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        source.Ingest(Segment(100, Wire(record)));
        const int spirit = 5000, monster = 6000;
        dir.SetSummonOwner(spirit, 331);
        dir.DrainResolvedOwners();
        dir.NoteClass(331, "Gladiator");
        var at = new DateTime(2026, 10, 11, 16, 46, 18, DateTimeKind.Utc);
        var aggregator = new LiveAggregator();
        aggregator.IngestEvents(new[]
        {
            new DamageEvent(at, 331, monster, 957, IsHeal: false, "Water Spirit: Water Bomb", SkillId: 16010011),
            new DamageEvent(at.AddSeconds(0.5), monster, 331, 400, IsHeal: false, "Attack"),
        });

        string moved = "3336f50f" + record[8..];
        source.Ingest(Segment(100 + (uint)Wire(record).Length, Wire(moved)));
        bool newId = dir.LocalPlayerId == 2037 && dir.NameFor(2037) == "Aahz";
        bool spiritFollows = dir.SummonOwnerOf(spirit) == 2037;
        var drained = dir.DrainMovedIds();
        foreach ((int from, int to) in drained)
        {
            aggregator.MergeIds(from, to);
        }

        bool oneRow = drained.SequenceEqual(new[] { (331, 2037) })
            && aggregator.Events.All(ev => ev.SourceObjectId != 331 && ev.TargetObjectId != 331)
            && aggregator.Events.Count(ev => ev.SourceObjectId == 2037 || ev.TargetObjectId == 2037) == 2;
        bool oldIdFree = dir.NameFor(331) is null && !dir.IsKnownPlayer(331);
        // The overlay and the history count known players only: the new id is one at once, with the
        // class, not after the player's first spell there (30 s to 1 min in the 2026-10-10 capture,
        // the row gone meanwhile and the fight filed without them).
        bool stillPlayer = dir.IsKnownPlayer(2037) && dir.ClassOf(2037) == "Gladiator";
        // The same record again changes nothing.
        source.Ingest(Segment(100 + (uint)(Wire(record).Length * 2), Wire(moved)));
        bool once = dir.DrainMovedIds().Count == 0;
        Console.WriteLine($"  -> the new record makes 2037 the local player: {newId}; the spirit follows to it: {spiritFollows}");
        Console.WriteLine($"  -> the old id's blow and hit taken merge into 2037, one row: {oneRow}; the old id keeps no name or class: {oldIdFree}");
        Console.WriteLine($"  -> 2037 is a known player with the class at once: {stillPlayer}");
        Console.WriteLine($"  -> the same record again moves nothing: {once}");
        return newId && spiritFollows && oneRow && oldIdFree && stillPlayer && once;
    }

    /// <summary>The local player's own record (opcode 0x3336) from the 2026-10-01 capture: the real
    /// head (combat id, name, class, level) and the real item block, with the long middle section
    /// cut out. Level 33 and the eleven items match what the game showed.</summary>
    private static bool RunAion2CharacterScenario()
    {
        Console.WriteLine("[selftest] Aion 2 character record (name, level, equipment, local player):");
        byte[] body = Convert.FromHexString("3336cb025fa1c12837044161687a18050600000001210000000000000000000000b6ec460f8ac1900600010000000000000000000000000003000000000000000000000000990eb788890c000200000000000000000000000000030000000000000000000000000e570f8b0c00030000000000000000000000000003000000000000000000000000dd0e777b860c000400000000000000000000000000030000000000000000000000000e1702880c00050000000000000000000000000003000000000000000000000000dd0efe958c0c000600000000000000000000000000030000000000000000000000000e961c8e0c00070000000000000000000000000003000000000000000000000000dd0e36a38f0c000800000000000000000000000000030000000000000000000000000e7e5c7c1200090000000000000000000000000003000000000000000000000000dd0e2e0a7e12000a00000000000000000000000000030000000000000000000000000e2c0a7e12000b0000000000000000000000000003000000000000000000000000dd0e0000000000");
        var wire = new List<byte>();
        int length = body.Length + 4;
        while (length >= 0x80)
        {
            wire.Add((byte)(length & 0x7f | 0x80));
            length >>= 7;
        }

        wire.Add((byte)length);
        wire.AddRange(body);

        Aion2Protocol protocol = Aion2Protocol.Load();
        using var source = new Aion2PacketCombatSource(protocol);
        source.Ingest(Segment(300, wire.ToArray()));
        var entities = (Aion2EntityDirectory)source.Entities;
        Aion2CharacterInfo? character = entities.LocalCharacter;

        bool header = character is { Name: "Aahz", Level: 33, ClassCode: 6, CombatId: 331 };
        var names = character?.Equipment.Select(e => Aion2ItemCatalog.Find(e.ItemId)?.Name).ToList() ?? new List<string?>();
        bool gear = character?.Equipment.Count == 11 && names[0] == "Wind Breeze Greatsword" && names[1] == "Faith Helm" && names[10] == "Facade Earrings";
        bool local = entities.LocalPlayerId == 331 && entities.IsLocalPlayer(331) && entities.NameFor(331) == "Aahz";
        Console.WriteLine($"  -> name Aahz, class code 6, level 33, combat id 331: {header}");
        Console.WriteLine($"  -> eleven items, first Wind Breeze Greatsword, last Facade Earrings: {gear}");
        Console.WriteLine($"  -> the record makes id 331 the local player, named Aahz: {local}");
        return header && gear && local;
    }

    /// <summary>The two login lists from the 2026-10-01 relog: equipment (three real item entries -
    /// Noble Belt +4, Revelation Amulet +3 and the plain Faith Helm, exactly as the in-game window
    /// showed them) and the complete real skill list with its levels.</summary>
    private static bool RunAion2LoginListsScenario()
    {
        Console.WriteLine("[selftest] Aion 2 login lists (equipment with enchant, skill levels):");
        static byte[] Record(string hex)
        {
            byte[] body = Convert.FromHexString(hex);
            var wire = new List<byte>();
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
            return wire.ToArray();
        }

        Aion2Protocol protocol = Aion2Protocol.Load();
        using var source = new Aion2PacketCombatSource(protocol);
        var wire = new List<byte>(Record("1156ae00006000005174d40c01000000000000000b110000000000000000000000000004000000000000000000000000001100000011000000000000000000000300000000000000000000000000000000000000000159cba80000a1000001188a1201000000000000000b16000000000000000000000000030000000000000000000000000027000000160000000000000000000003000000000000000000000000000000000000000001147eb90000a90000b788890c01000000000000000b03000000000000000000000000000000000000000000000000000021000000000303000000000000000000000000000000000000000000353b0300000018050103000000000000000000000000000129009400000001290000000000029098b30001704ab30001029098b30000704ab30000000000015503"));
        wire.AddRange(Record("00513f01eb0300000101000000000000000000012d010000010100000000000000000001e9030000010100000000000000000001ea030000010100000000000000000001ec030000010100000000000000000001109ca800010100000000000000000001ed0300000101000000000000000000010075a8000c0c0000000000000000000160d0ab00040400000000000000000001ee030000010100000000000000000001d490ae000c0c000000000000000000015476a8000c0c000000000000000000015200a8000c0a02000000000000000001d070aa000c0a020000000000000000016023b300010100000000000000000001ef030000010100000000000000000001f0030000010100000000000000000001f10300000101000000000000000000016041ae000c0c0000000000000000000127a5ad000101000000000000000000014d0400000101000000000000000000016a5fa9000806020000000000000000014e040000010100000000000000000001b1040000010100000000000000000001b20400000101000000000000000000019045ac00010100000000000000000001b30400000101000000000000000000010ebfaa00090801000000000000000001401f000001010000000000000000000177230000010100000000000000000001c00db4000303000000000000000000056ac54a00010100000000000000000003017cc54a00010100000000000000000001e241ae000c0c00000000000000000001c0d8a70001010000000000000000000150a9ab0005050000000000000000000124d9a70001010000000000000000000120c3a800010100000000000000000001f0beaa00090801000000000000000001605fa900080602000000000000000001f570aa0001010000000000000000000100e6aa00010100000000000000000001a06cac00010100000000000000000001c56cac0001010000000000000000000130aeb20001010000000000000000000140d5b200010100000000000000000001b0e6b300010100000000000000000001801eac000707000000000000000000010057ad0007070000000000000000000130ccad00060600000000000000000001a0bfb300060600000000000000000001d0ffa7000c0a02000000000000000001e026a8000c0a02000000000000000001f04da8000c0c000000000000000000012472aa000c0a020000000000000000013428a8000c0a020000000000000000018071b3000605000001000000000000019098b300020100000100000000000001704ab30008070000010000000000000150fcb2000b0a00000100000000000001444fa8000c0c000000000000000000015aa9ab000505000000000000000000013accad000606000000000000000000"));
        wire.AddRange(Record("26e2030b0000001121ae0100d1ad0100d2ad0100d3ad0100e2ad0100f0ad0100f1ad0100ffad01000eae01000fae010010ae010011ae010012ae010030ae010031ae010032ae010033ae01000c0000000b31d50100e8d40100e9d40100ead40100ebd40100f7d4010005d5010006d5010014d5010023d5010032d501000d0000001041fc010032fc010033fc010034fc010035fc010036fc010037fc010046fc01004cfc01004dfc01004efc01004ffc010050fc01005bfc01006afc01006bfc0100"));
        source.Ingest(Segment(400, wire.ToArray()));
        var entities = (Aion2EntityDirectory)source.Entities;

        var gear = entities.LocalEquipment.ToDictionary(i => Aion2ItemCatalog.Find(i.ItemId)?.Name ?? "?", i => i.Enchant);
        bool equipment = gear.Count == 3 && gear.GetValueOrDefault("Noble Belt") == 4 && gear.GetValueOrDefault("Revelation Amulet") == 3 && gear.GetValueOrDefault("Faith Helm") == 0;

        var skills = entities.LocalSkills.ToDictionary(k => k.SkillId, k => k);
        bool skillLevels = skills.Count >= 40
            && skills[11010000] is { Level: 12, BaseLevel: 10 }      // Rending Blow 10+2
            && skills[11030000] is { Level: 12, BaseLevel: 12 }      // Rupture Strike
            && skills[11730000] is { Level: 11, BaseLevel: 10 }      // Blood Absorption 10+1
            && skills[11100000] is { Level: 8, BaseLevel: 6 }        // Ruinous Blow 6+2
            && skills[11390000] is { Level: 6, BaseLevel: 6 };       // Rage Burst
        var boards = entities.LocalDaevanion.ToDictionary(x => x.BoardId, x => Aion2DaevanionCatalog.Summarize(x.BoardId, x.NodeIds));
        bool daevanion = boards.Count == 3
            && boards[11] is { Name: "Nezekan", ActiveNodes: 16 } n11 && n11.SkillBonuses.GetValueOrDefault(11010000) == 1      // Rending Blow +1
            && boards[12] is { Name: "Zikel", ActiveNodes: 10 } n12 && n12.SkillBonuses.GetValueOrDefault(11190000) == 1       // Leaping Slam +1
            && boards[13] is { Name: "Vaizel", ActiveNodes: 15 } n13 && n13.SkillBonuses.GetValueOrDefault(11010000) == 1 && n13.SkillBonuses.GetValueOrDefault(11100000) == 1; // Rending Blow and Ruinous Blow +1 again (the 2026-10-21 table, SkeeveTV)
        // The boards are 11 by 11 cases around the start in the middle (rows and columns 3 to 13 of the table, 2026-10-21), not 15 by 15.
        bool bounds = Aion2DaevanionCatalog.Bounds(12) is (3, 13, 3, 13) && Aion2DaevanionCatalog.Find(120033) is { Row: >= 3 and <= 13, Col: >= 3 and <= 13 };
        daevanion &= bounds;
        Console.WriteLine($"  -> Daevanion: Nezekan 16 / Zikel 10 / Vaizel 15 activated nodes, skill bonuses match the skill list's bonus levels: {daevanion}");
        Console.WriteLine($"  -> belt +4, amulet +3, plain helm +0 (and nothing invented elsewhere): {equipment}");
        Console.WriteLine($"  -> {skills.Count} skills with total/base level (Rending Blow 12 = 10+2, Blood Absorption 11 = 10+1 ...): {skillLevels}");
        return equipment && skillLevels && daevanion;
    }

    /// <summary>The local player's data survives a meter restart: it is written when the game sends it
    /// and read back by the next session, which shows it (marked restored) without making the stale
    /// combat id the local player.</summary>
    private static bool RunAion2CharacterStoreScenario()
    {
        Console.WriteLine("[selftest] Aion 2 character data kept across restarts:");
        string path = Path.Combine(Path.GetTempPath(), "aiondps-char-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var directory = new Aion2EntityDirectory();
            // Mirror what the source does: save on every fresh change.
            directory.CharacterChanged += _ =>
            {
                if (directory.ToSaved() is { } snapshot)
                {
                    Aion2CharacterStore.Save(path, snapshot);
                }
            };
            directory.SetLocalCharacter(new Aion2CharacterInfo(331, "Aahz", 6, 33, new[] { new Aion2EquippedItem(1, 110150026) }, DateTime.Now));
            directory.SetLocalEquipment(new[] { new Aion2EquippedItem(1, 110150026), new Aion2EquippedItem(17, 215250001, 4) });
            directory.SetLocalSkills(new[] { new Aion2SkillEntry(11010000, 12, 10) });
            directory.SetLocalDaevanion(new[] { new Aion2DaevanionBoard(11, new[] { 110113, 110033 }) });
            bool written = File.Exists(path);

            // A "new session": nothing yet, then the saved record is restored.
            var next = new Aion2EntityDirectory();
            if (Aion2CharacterStore.Load(path) is { } saved)
            {
                next.RestoreFrom(saved);
            }

            Aion2CharacterInfo? restored = next.LocalCharacter;
            bool header = restored is { Name: "Aahz", Level: 33, ClassCode: 6, Restored: true };
            bool lists = next.LocalEquipment.Any(i => i.ItemId == 215250001 && i.Enchant == 4)
                && next.LocalSkills.Any(s => s.SkillId == 11010000 && s.Level == 12 && s.BaseLevel == 10)
                && next.LocalDaevanion.Count == 1 && next.LocalDaevanion[0].NodeIds.Count == 2;
            bool notLocal = next.LocalPlayerId == -1; // the saved combat id belongs to a past session

            // Fresh data replaces the restored record.
            next.SetLocalCharacter(new Aion2CharacterInfo(2037, "Aahz", 6, 34, Array.Empty<Aion2EquippedItem>(), DateTime.Now));
            bool replaced = next.LocalCharacter is { Level: 34, Restored: false } && next.LocalPlayerId == 2037;
            bool className = Aion2SkillNames.ClassFromCode(6) == "Gladiator" && Aion2SkillNames.ClassFromCode(34) == "Chanter" && Aion2SkillNames.ClassFromCode(18) == "Assassin" && Aion2SkillNames.ClassFromCode(7) is null
                // the Brawler is class 11 (codes 45-48), not 9: a Brawler's record used to be dropped (20/12/2026)
                && Aion2SkillNames.ClassFromCode(46) == "Brawler" && Aion2SkillNames.ClassFromRosterCode(47) == "Brawler" && Aion2SkillNames.ClassFromCode(37) is null;

            Console.WriteLine($"  -> the data is written to disk when the game sends it: {written}");
            Console.WriteLine($"  -> a new session restores name, level, gear with enchant, skills and boards: {header && lists}");
            Console.WriteLine($"  -> the restored record does not claim the old combat id as the local player: {notLocal}");
            Console.WriteLine($"  -> fresh data from the game replaces it: {replaced}");
            Console.WriteLine($"  -> class from the record's class code (Gladiator 6, Assassin 18, Chanter 34, Brawler 46): {className}");
            return written && header && lists && notLocal && replaced && className;
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>What the "player appeared" frame says about another player - class and faction from
    /// the class code, and the visible equipment: a real frame's head and item block (the long
    /// middle cut out), from the 2026-10-01 relog capture.</summary>
    private static bool RunAion2BossSpawnScenario()
    {
        Console.WriteLine("[selftest] Aion 2 boss recognition (monster-appears frames from a recorded Krao Cave run):");
        // Entity 30410 announced with NPC id 2300104 (Enhanced Harcon), entity 24155 with 2300171 (Ultimate Berk).
        string[] frames =
        {
            "4136caed010c2200c81823000002291745c609d96e4600000fc300a00c4300640180dddb0180dddb01640000006400000000000000000000000000000000000000504600005046000001000000000000000000000000000000000000000602110181969800ffffffffffffffff8075d52abb030000caed010114291745c609d96e4600000fc3110284969800ffffffffffffffff8075d52abb030000caed0101291745c609d96e4600000fc301002d0000000301b0040000b004000006b6e88b00",
            "4136dbbc010c22000b19230000026df41ac6973a684300002cc500983243007f0180859f0380859f03640000006400000000000000000000000000000000000000409c0000409c000001000000000000000000000000000000000000000603110181969800ffffffffffffffff8075d52abb030000dbbc0101086df41ac6973a684300002cc5110284969800ffffffffffffffff8075d52abb030000dbbc01016df41ac6973a684300002cc511045dae1201ffffffffffffffff8075d52abb030000dbbc01016df41ac6973a684300002cc501002d0000000301f0000000f0000000a5b5688a00",
        };
        Aion2Protocol protocol = Aion2Protocol.Load();
        using var source = new Aion2PacketCombatSource(protocol);
        uint seq = 900;
        foreach (string hex in frames)
        {
            byte[] body = Convert.FromHexString(hex);
            var wire = new List<byte>();
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
            source.Ingest(Segment(seq, wire.ToArray()));
            seq += (uint)wire.Count;
        }

        var entities = (Aion2EntityDirectory)source.Entities;
        bool harcon = entities.BossNpcIdOf(30410) == 2300104 && entities.NameFor(30410) == "Enhanced Harcon";
        bool berk = entities.BossNpcIdOf(24155) == 2300171 && entities.NameFor(24155) == "Ultimate Berk";
        bool mobIgnored = entities.BossNpcIdOf(12345) is null;
        Console.WriteLine($"  -> entity 30410 is Enhanced Harcon (NPC 2300104): {harcon}");
        Console.WriteLine($"  -> entity 24155 is Ultimate Berk (NPC 2300171): {berk}");
        Console.WriteLine($"  -> an unknown entity is no boss: {mobIgnored}");
        return harcon && berk && mobIgnored;
    }

    /// <summary>
    /// A party that broke up: the roster frame lists the group as it is now, and a member who left is
    /// not in the next one. The last two frames of a party leaving one by one (2026-10-05 21:11):
    /// Mahérann and the local player, then the local player alone - after which none comes. Kept
    /// for 90 s after her last mention, she stayed in the group for good and showed up in Group
    /// while idle in town.
    /// </summary>
    private static bool RunAion2PartyLeftScenario()
    {
        Console.WriteLine("[selftest] Aion 2 party broken up (the latest roster frame is the group):");
        string twoLeft =
            "0297994A01001244C3A97061727420696D6DC3A9646961742E05CC2709000003BCA50300000017051B0203051C01BCA5030000001705094D6168C3A9" +
            "72616E6E1A0000002D000000790500001705E81004E4F600000000000000020000000000000001010002000000000000000000000000000000000000" +
            "0000000400000000000000000000001E03068E0300000017050C426F756C656E626F75636865150000002D000000B90700001705E81004B731010000" +
            "000000003200000000000000010100040000000000000000000000000000000000000000000400000000000000000000000005000000000000000000" +
            "0000000000000000000000000400000000000000000000000004";
        string aloneNow =
            "0297994A01001244C3A97061727420696D6DC3A9646961742E05CC2709000003068E030000001705030203051C01068E0300000017050C426F756C65" +
            "6E626F75636865150000002D000000B90700001705E81004B73101000000000000320000000000000001010002000000000000000000000000000000" +
            "000000000000040000000000000000000000000300000000000000000000000000000000000000000004000000000000000000000000040000000000" +
            "000000000000000000000000000000000400000000000000000000000005000000000000000000000000000000000000000000040000000000000000" +
            "0000000004";
        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var entities = (Aion2EntityDirectory)source.Entities;
        uint seq = 100;
        void Feed(string hex)
        {
            byte[] body = Convert.FromHexString(hex);
            var wire = new List<byte>();
            int length = body.Length + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
            source.Ingest(Segment(seq, wire.ToArray()));
            seq += (uint)wire.Count;
        }

        Feed(twoLeft);
        bool both = entities.PartyNames.SetEquals(new[] { "Mahérann", "Boulenbouche" });
        Feed(aloneNow);
        bool alone = entities.PartyNames.SetEquals(new[] { "Boulenbouche" });
        Console.WriteLine($"  -> Mahérann and Boulenbouche in the group: {both}");
        Console.WriteLine($"  -> after the next frame, Boulenbouche alone (Mahérann has left): {alone}");
        return both && alone;
    }

    private static bool RunAion2SeenProfileScenario()
    {
        Console.WriteLine("[selftest] Aion 2 other players' profile (class, faction, visible gear):");
        byte[] body = Convert.FromHexString("4536fc3e0320a0010707496363617275732100000000000000000000e0f9460fde489b06000100000000000000000000000000030000000000000000000000000eb888890c000200000000000000005758ca010003000000000000000000000000dd0e5e0f8b0c000300000000000000005858ca0100030000000000000000000000000e7e7b860c000400000000000000005558ca010003000000000000000000000000dd0e1702880c000500000000000000000000000000030000000000000000000000000ef7958c0c00060000000000000000000000000003000000000000000000000000dd0e981c8e0c000700000000000000000000000000030000000000000000000000000e3ea38f0c00080000000000000000ab21ca010003000000000000000000000000dd0e7e5c7c12000900000000000000000000000000030000000000000000000000000e18e37d12000a0000000000000000000000000003000000000000000000000000dd0e18e37d12000b00000000000000000000000000030000");
        var wire = new List<byte>();
        int length = body.Length + 4;
        while (length >= 0x80)
        {
            wire.Add((byte)(length & 0x7f | 0x80));
            length >>= 7;
        }

        wire.Add((byte)length);
        wire.AddRange(body);

        Aion2Protocol protocol = Aion2Protocol.Load();
        using var source = new Aion2PacketCombatSource(protocol);
        source.Ingest(Segment(600, wire.ToArray()));
        var entities = (Aion2EntityDirectory)source.Entities;
        Aion2SeenProfile? seen = entities.SeenProfileOf(8060);
        string? name = entities.NameFor(8060);
        bool named = name == "Iccarus";
        bool classFaction = seen is { ClassId: 8, Faction: 1 };
        var gear = seen?.Gear.Select(g => Aion2ItemCatalog.Find(g.ItemId)?.Name).ToList() ?? new List<string?>();
        bool items = gear.Count == 11 && gear[0] == "Drifter Staff" && gear[1] == "Judicator Helm" && gear[10] == "Judicator Earrings";
        Console.WriteLine($"  -> player named Iccarus: {named}");
        Console.WriteLine($"  -> class id 8 and faction bit 1 read from the class code: {classFaction}");
        Console.WriteLine($"  -> eleven visible items (Drifter Staff ... Judicator Earrings): {items}");
        return named && classFaction && items;
    }

    /// <summary>The 1 against 1 arena's opponents (two 2026-11-24 captures): class codes with 3 or 0 in their low bits used to leave the profile out, and with it the combat power.</summary>
    private static bool RunAion2ArenaProfileScenario()
    {
        Console.WriteLine("[selftest] Aion 2 arena 1v1 opponents' profile (class codes 7 and 16, power in the tail):");
        bool Case(byte[] idVarint, int id, string name, byte code, string tail, int classId, int power)
        {
            var body = new List<byte> { 0x45, 0x36 };
            body.AddRange(idVarint);
            body.AddRange(new byte[] { 0x03, 0x20, 0xA0, 0x01, 0x07, (byte)name.Length });
            body.AddRange(System.Text.Encoding.ASCII.GetBytes(name));
            body.AddRange(new byte[] { code, 0x00, 0x00, 0x00, 0x02, 0x01, 0x80, 0x52 });
            body.AddRange(new byte[200]);
            body.AddRange(Convert.FromHexString(tail));
            var wire = new List<byte>();
            int length = body.Count + 4;
            while (length >= 0x80)
            {
                wire.Add((byte)(length & 0x7f | 0x80));
                length >>= 7;
            }

            wire.Add((byte)length);
            wire.AddRange(body);
            using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
            source.Ingest(Segment(700, wire.ToArray()));
            var entities = (Aion2EntityDirectory)source.Entities;
            return entities.NameFor(id) == name && entities.SeenProfileOf(id) is { } seen && seen.ClassId == classId && seen.Faction is null && seen.CombatPower == power;
        }

        bool one = Case(new byte[] { 0xFF, 0x35 }, 6911, "Rival", 7, "00000000000026f4cb1fb604000008000000022903000000000000" + "01", 1, 207106);
        bool two = Case(new byte[] { 0xD9, 0x76 }, 15193, "Second", 16, "0000000000000326f4cb1fd804000008000000e818030000000000" + "00", 3, 202984);
        // code 20 = the last Assassin code (17-20), seen on ByGambleR (official search pcId 20): class 4, not 5
        bool three = Case(new byte[] { 0xDA, 0x76 }, 15194, "Third", 20, "0000000000000326f4cb1fd804000008000000e818030000000000" + "00", 4, 202984);
        Console.WriteLine($"  -> class code 7 (class 1, bits 3), power 207106: {one}; class code 16 (class 3, bits 0), power 202984: {two}; class code 20 (class 4): {three}");
        return one && two && three;
    }

    /// <summary>
    /// A login bundle bigger than 16 KB (17,865 bytes on a friend's 2026-10-17 19:14:53 recording, a character with a big
    /// inventory): the old 16,384 limit of opcodes.json took it for a lost frame start, the reassembler dropped it and the
    /// login list inside, and that character never showed in the Recap. The frames before and after it come out whole.
    /// </summary>
    private static bool RunBigLoginBundleScenario()
    {
        Console.WriteLine("[selftest] A 17,865-byte login bundle (Aion 2 framing):");
        Aion2Protocol protocol = Aion2Protocol.Load();
        FrameLayout layout = protocol.FrameLayout;
        static byte[] Frame(int total, byte op1, byte op2)
        {
            // varint length L, record = L + prefix + bias (-4) bytes in total
            int prefix = 1;
            while (true)
            {
                long l = total - prefix + 4; // L = total - prefix - bias
                int need = l < 0x80 ? 1 : l < 0x4000 ? 2 : 3;
                if (need == prefix)
                {
                    var bytes = new List<byte>();
                    long v = l;
                    do
                    {
                        byte b = (byte)(v & 0x7f);
                        v >>= 7;
                        bytes.Add(v > 0 ? (byte)(b | 0x80) : b);
                    }
                    while (v > 0);
                    bytes.Add(op1);
                    bytes.Add(op2);
                    while (bytes.Count < total)
                    {
                        bytes.Add((byte)(bytes.Count * 7));
                    }

                    return bytes.ToArray();
                }

                prefix = need;
            }
        }

        // In step first (three small frames in one segment), then the big bundle across 13 segments, then a small frame.
        byte[] before = Frame(11, 0x00, 0x36), big = Frame(17_865, 0xFF, 0xFF), after = Frame(11, 0x00, 0x36);
        var reassembler = new TcpReassembler();
        byte[] opening = before.Concat(before).Concat(before).ToArray();
        int frames = reassembler.Push(new TcpSegment(DateTime.UtcNow, "1.2.3.4:13328", "5.6.7.8:5000", 1000, opening, true), layout, protocol.SyncOpcodes).Count;
        byte[] stream = big.Concat(after).ToArray();
        uint seq = 1000 + (uint)opening.Length;
        for (int at = 0; at < stream.Length; at += 1460)
        {
            byte[] chunk = stream.Skip(at).Take(1460).ToArray();
            frames += reassembler.Push(new TcpSegment(DateTime.UtcNow, "1.2.3.4:13328", "5.6.7.8:5000", seq, chunk, true), layout, protocol.SyncOpcodes).Count;
            seq += (uint)chunk.Length;
        }

        bool ok = layout.MaxFrameLength >= 17_865 && frames == 5 && reassembler.Desyncs == 0;
        Console.WriteLine($"  -> limit {layout.MaxFrameLength}, frames out {frames} (5 expected), desyncs {reassembler.Desyncs}: {ok}");
        return ok;
    }

    private static bool RunTcpReassemblerScenario()
    {
        Console.WriteLine("[selftest] TCP reassembly + frame cutting (synthetic 2-byte-length frames):");
        byte[] a = Frame(1, 0xAA, 0xBB, 0xCC, 0xDD);
        byte[] b = Frame(2, 0xEE, 0xFF);
        byte[] stream = a.Concat(b).ToArray();
        byte[] first = stream[..5];
        byte[] middle = stream[5..9];
        byte[] last = stream[9..];

        // The first segment seen defines where the stream starts (a capture always begins
        // mid-connection); reordering is only meaningful for what follows it.
        var reassembler = new TcpReassembler();
        bool firstAloneIncomplete = reassembler.Push(Segment(1000, first), TestLayout).Count == 0;
        // The middle segment is delayed: the last one has to wait for it.
        bool outOfOrderWaits = reassembler.Push(Segment(1009, last), TestLayout).Count == 0;
        IReadOnlyList<ReadOnlyMemory<byte>> frames = reassembler.Push(Segment(1005, middle), TestLayout);
        bool bothFramesCut = firstAloneIncomplete && frames.Count == 2 && frames[0].Span.SequenceEqual(a) && frames[1].Span.SequenceEqual(b);
        // A retransmission of the first segment changes nothing.
        bool retransmissionIgnored = reassembler.Push(Segment(1000, first), TestLayout).Count == 0 && reassembler.Retransmissions == 1;
        // A frame split across three tiny segments still comes out whole.
        byte[] c = Frame(3, 1, 2, 3, 4, 5, 6);
        int produced = 0;
        uint seq = 1000 + (uint)stream.Length;
        foreach (byte[] piece in new[] { c[..2], c[2..5], c[5..] })
        {
            produced += reassembler.Push(Segment(seq, piece), TestLayout).Count;
            seq += (uint)piece.Length;
        }
        bool splitFrameWhole = produced == 1 && reassembler.Frames == 3;

        Console.WriteLine($"  -> out-of-order segment waits for the gap: {outOfOrderWaits}");
        Console.WriteLine($"  -> both frames cut once the gap fills: {bothFramesCut}");
        Console.WriteLine($"  -> retransmission ignored and counted: {retransmissionIgnored}");
        Console.WriteLine($"  -> frame split over three segments comes out whole: {splitFrameWhole}");
        return outOfOrderWaits && bothFramesCut && retransmissionIgnored && splitFrameWhole;
    }

    private static bool RunAion2ProtocolScenario()
    {
        Console.WriteLine("[selftest] Aion 2 protocol description + frame decoder:");
        Aion2Protocol shipped = Aion2Protocol.Load();
        bool shippedUncalibrated = shipped.IsCalibrated && shipped.FrameLayout.IsVarint && shipped.ServerPorts.Contains(13328);

        const string json = """
            {
              "calibrated": true,
              "gameVersion": "selftest",
              "serverPorts": [7777],
              "frame": { "lengthOffset": 0, "lengthSize": 2, "littleEndian": true, "lengthIncludesHeader": true, "headerSize": 4, "opcodeOffset": 2, "opcodeSize": 2, "maxFrameLength": 4096 },
              "opcodes": { "damage": [1], "nickname": [2], "session": [3], "kill": [4] },
              "fields": {
                "damage": { "sourceId": { "offset": 4, "size": 4 }, "targetId": { "offset": 8, "size": 4 }, "amount": { "offset": 12, "size": 4 }, "skillId": { "offset": 16, "size": 4 }, "flags": { "offset": 20, "size": 1, "mask": "0x01" } },
                "nickname": { "objectId": { "offset": 4, "size": 4 }, "name": { "offset": 8, "size": 0 } },
                "session": { "localPlayerId": { "offset": 4, "size": 4 } },
                "kill": { "victimId": { "offset": 4, "size": 4 }, "killerId": { "offset": 8, "size": 4 }, "victimIsPlayer": { "offset": 12, "size": 1 } }
              }
            }
            """;
        Aion2Protocol protocol = Aion2Protocol.FromJson(json);
        bool parsed = protocol.IsCalibrated && protocol.ServerPorts.SequenceEqual(new[] { 7777 })
            && protocol.FamilyOf(1) == OpcodeFamily.Damage && protocol.FamilyOf(2) == OpcodeFamily.Nickname && protocol.FamilyOf(99) == OpcodeFamily.Unknown;

        var entities = new Aion2EntityDirectory();
        var decoder = new Aion2FrameDecoder(protocol, entities);
        var ts = new DateTime(2026, 9, 22, 20, 0, 0, DateTimeKind.Utc);

        decoder.Decode(Frame(3, Int(4242)), ts);
        decoder.Decode(Frame(2, Int(4242).Concat(Utf16("Skeeve")).ToArray()), ts);
        decoder.Decode(Frame(2, Int(9001).Concat(Utf16("Ultimate Berk")).ToArray()), ts);
        DamageEvent[] hits = decoder.Decode(Frame(1, Int(4242).Concat(Int(9001)).Concat(Int(12345)).Concat(Int(11010000)).Concat(new byte[] { 0x01 }).ToArray()), ts).ToArray();
        DamageEvent[] unknown = decoder.Decode(Frame(99, 1, 2, 3), ts).ToArray();
        decoder.Decode(Frame(4, Int(9001).Concat(Int(4242)).Concat(new byte[] { 0 }).ToArray()), ts);

        bool localPlayer = entities.LocalPlayerId == 4242 && entities.IsLocalPlayer(4242) && entities.NameFor(4242) == "Skeeve";
        bool damageDecoded = hits.Length == 1 && hits[0].SourceObjectId == 4242 && hits[0].TargetObjectId == 9001 && hits[0].Amount == 12345 && hits[0].IsCritical && hits[0].Skill == "Rending Blow";
        bool unknownSkipped = unknown.Length == 0 && decoder.UnknownOpcodes == 1;
        var skillUses = decoder.DrainSkillUses();
        bool skillUseRaised = skillUses.Count == 1 && skillUses[0].Actor == "Skeeve";
        var kills = decoder.DrainKills();
        bool killDecoded = kills.Count == 1 && kills[0].VictimObjectId == 9001 && kills[0].KillerObjectId == 4242 && !kills[0].VictimIsPlayer;

        // The whole source, fed through Ingest as the capture would: same result, via the seam.
        using var source = new Aion2PacketCombatSource(protocol);
        byte[] wire = Frame(3, Int(7)).Concat(Frame(1, Int(7).Concat(Int(8)).Concat(Int(500)).Concat(Int(0)).Concat(new byte[] { 0 }).ToArray())).ToArray();
        source.Ingest(Segment(500, wire));
        CombatBatch batch = source.Poll(false);
        bool sourceDelivers = batch.Damage.Count == 1 && batch.Damage[0].Amount == 500 && source.Entities.IsLocalPlayer(7) && source.Capabilities.HasFlag(SourceCapabilities.ExactIds);

        Console.WriteLine($"  -> shipped opcodes.json is the calibrated varint layout (port 13328): {shippedUncalibrated}");
        Console.WriteLine($"  -> synthetic description parses (ports/opcode families): {parsed}");
        Console.WriteLine($"  -> session + nickname frames name the local player: {localPlayer}");
        Console.WriteLine($"  -> damage frame decodes ids/amount/skill/crit flag: {damageDecoded}");
        Console.WriteLine($"  -> unknown opcode skipped and counted: {unknownSkipped}");
        Console.WriteLine($"  -> skill use raised for the named actor: {skillUseRaised}");
        Console.WriteLine($"  -> kill frame decodes victim/killer: {killDecoded}");
        Console.WriteLine($"  -> Aion2PacketCombatSource delivers via Ingest/Poll: {sourceDelivers}");
        return shippedUncalibrated && parsed && localPlayer && damageDecoded && unknownSkipped && skillUseRaised && killDecoded && sourceDelivers;
    }

    private static byte[] Int(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Utf16(string text)
    {
        byte[] chars = Encoding.Unicode.GetBytes(text);
        var bytes = new byte[2 + chars.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)text.Length);
        chars.CopyTo(bytes, 2);
        return bytes;
    }

    /// <summary>Skill names stay English in the data (they are uploaded and grouped by) and show in
    /// the UI language (the game's own French names), falling back to English.</summary>
    private static bool RunSkillNameLanguageScenario()
    {
        Console.WriteLine("[selftest] Aion 2 skill names in the UI language:");
        string before = Aion2SkillNames.Language;
        Aion2SkillNames.Language = "fr";
        string data = Aion2SkillNames.NameOf(15280000);
        string wind = Aion2SkillNames.Display(data);
        string barrier = Aion2SkillNames.Display(Aion2SkillNames.NameOf(15160000));
        Aion2SkillNames.Language = "en";
        string english = Aion2SkillNames.Display(data);
        Aion2SkillNames.Language = before;
        bool ok = data == "Bittercold Wind" && wind == "Vent glacial" && barrier == "Barrière d'acier" && english == "Bittercold Wind";
        Console.WriteLine($"  -> data stays \"{data}\"; shown fr \"{wind}\", \"{barrier}\"; en \"{english}\": {ok}");
        return ok;
    }

    private static bool RunClassCatalogScenario()
    {
        Console.WriteLine("[selftest] Class catalog:");
        bool roster = ClassCatalog.Classes.Count == 9 && ClassCatalog.IsKnownClass("Elementalist") && !ClassCatalog.IsKnownClass("Spiritmaster");
        bool abbreviations = ClassCatalog.Abbreviation("Elementalist") == "ELE" && ClassCatalog.Abbreviation("Templar") == "TPL";
        Console.WriteLine($"  -> nine classes incl. Elementalist, no Spiritmaster: {roster}");
        Console.WriteLine($"  -> badge abbreviations match the website's: {abbreviations}");
        return roster && abbreviations;
    }

    private static bool RunSettingsMigrationScenario()
    {
        Console.WriteLine("[selftest] Settings written by earlier versions:");
        // Files from the versions that also tracked classic Aion still carry fields this build no
        // longer has; they must load (the unknown ones are ignored) and keep what is still used.
        var old = JsonSerializer.Deserialize<MeterSettings>("""{"Theme":"Dark","Game":"aion","Characters":[{"Name":"Old","ClassName":"Cleric"}],"AionInstallFolder":"D:\\Aion","ShowShareBars":false,"Aion2CharacterName":"Aahz"}""")!;
        bool loads = old.Theme == "Dark" && !old.ShowShareBars && old.Aion2CharacterName == "Aahz";
        string written = JsonSerializer.Serialize(old);
        bool noClassicFields = !written.Contains("AionInstallFolder") && !written.Contains("Characters");
        Console.WriteLine($"  -> an old file loads and keeps the fields still in use: {loads}");
        Console.WriteLine($"  -> classic Aion fields are dropped when saved again: {noClassicFields}");
        return loads && noClassicFields;
    }

    private static bool RunAion2WorldMapsScenario()
    {
        Console.WriteLine("[selftest] Aion 2 world maps (tiles and calibration):");
        IReadOnlyList<Aion2WorldMap> all = Aion2WorldMaps.All;
        Aion2WorldMap? a = Aion2WorldMaps.Get("World_L_A");
        Aion2WorldMap? starter = Aion2WorldMaps.Get("World_L_Starter");
        Aion2WorldMap? abyss = Aion2WorldMaps.Get("Abyss_Reshanta_A");
        bool four = all.Count == 8 && a != null && starter != null && abyss != null && Aion2WorldMaps.Get("World_L_B") != null && Aion2WorldMaps.Get("nope") == null;
        bool origin = a != null && a.ToPixel(0, 0) == (4096.0, 4096.0) && a.MapPixels == 8192;
        (double px, double py) = a?.ToPixel(112500f, -73500f) ?? (0, 0);
        bool drana = Math.Abs(px - 5221) <= 1 && Math.Abs(py - 3361) <= 1;
        // The 2026-10-16 23:09:45 zone frame (teleport to Drana Plantation): x float at 18, y float at 22.
        byte[] zoneFrame = Convert.FromHexString("213602000000F203000070234000000000002BDCF24795FE79C700F43446EE5780420200000000000000000000000000");
        float zx = BitConverter.ToSingle(zoneFrame, 18);
        float zy = BitConverter.ToSingle(zoneFrame, 22);
        (double fx, double fy) = a?.ToPixel(zx, zy) ?? (0, 0);
        double distance = Math.Sqrt((fx - 5221) * (fx - 5221) + (fy - 3361) * (fy - 3361));
        bool frame = distance < 200;
        bool starterOrigin = starter != null && starter.ToPixel(0, 0) == (2048.0, 2048.0) && starter.MapPixels == 4096;
        bool zones = Aion2WorldMaps.OfZone(1010)?.Key == "World_L_A" && Aion2WorldMaps.OfZone(902)?.Key == "World_L_A"
            && Aion2WorldMaps.OfZone(1011)?.Key == "World_L_B" && Aion2WorldMaps.OfZone(904)?.Key == "World_L_B"
            && Aion2WorldMaps.OfZone(100001)?.Key == "World_L_Starter" && Aion2WorldMaps.OfZone(100002)?.Key == "World_L_Starter"
            && Aion2WorldMaps.OfZone(20)?.Key == "Abyss_Reshanta_A" && Aion2WorldMaps.OfZone(22)?.Key == "Abyss_Reshanta_C"
            && Aion2WorldMaps.OfZone(23)?.Key == "Abyss_Reshanta_D" && Aion2WorldMaps.OfZone(1110)?.Key == "World_D_A"
            && Aion2WorldMaps.OfZone(901)?.Key == "World_D_A" && Aion2WorldMaps.OfZone(1111)?.Key == "World_D_B"
            && Aion2WorldMaps.OfZone(905)?.Key == "World_D_B" && Aion2WorldMaps.OfZone(600001) == null;
        // The middle and upper Abyss (2048 m, from their umap box): every spawn point of their tables lies on the map.
        int abyssPoints = 0;
        int abyssOutside = 0;
        foreach (string key in new[] { "Abyss_Reshanta_C", "Abyss_Reshanta_D", "World_D_A", "World_D_B" })
        {
            Aion2WorldMap? level = Aion2WorldMaps.Get(key);
            foreach (float[] xy in level is null ? [] : Aion2PetZones.SpawnsOn(level.SpawnTable).Values)
            {
                for (int i = 0; i + 1 < xy.Length; i += 2)
                {
                    abyssPoints++;
                    (double sx, double sy) = level!.ToPixel(xy[i], xy[i + 1]);
                    if (sx < 0 || sy < 0 || sx >= level.MapPixels || sy >= level.MapPixels)
                    {
                        abyssOutside++;
                    }
                }
            }
        }

        bool abyssLevels = Aion2WorldMaps.Get("Abyss_Reshanta_C")?.MapPixels == 2048 && Aion2WorldMaps.Get("Abyss_Reshanta_D")?.MapPixels == 2048
            && abyssPoints > 100 && abyssOutside == 0;
        // The 2026-10-17 13:53:59 zone frame (teleport to the Western Roots of Latesran, lower Abyss): zone 20 at 6, and the
        // landing falls on the island of the map's TeminonLanding label (-453 m, 442 m in WorldMap_Abyss_Reshanta_A_Design).
        byte[] abyssFrame = Convert.FromHexString("21360100000014000000235ED600000000006CF843C7969F394700DE9E46000034C200000000000000000000004F0000");
        int abyssZone = BitConverter.ToInt32(abyssFrame, 6);
        (double ax, double ay) = abyss?.ToPixel(BitConverter.ToSingle(abyssFrame, 18), BitConverter.ToSingle(abyssFrame, 22)) ?? (0, 0);
        double abyssDistance = Math.Sqrt((ax - (2048 - 453)) * (ax - (2048 - 453)) + (ay - (2048 + 442)) * (ay - (2048 + 442)));
        bool landing = abyssZone == 20 && Aion2WorldMaps.OfZone(abyssZone) == abyss && abyss?.MapPixels == 4096 && abyssDistance < 100;
        int missing = 0;
        int tiles = 0;
        foreach (Aion2WorldMap map in all)
        {
            for (int col = 0; col < map.Grid; col++)
            {
                for (int row = 0; row < map.Grid; row++)
                {
                    tiles++;
                    if (!File.Exists(Path.Combine(AppContext.BaseDirectory, map.TilePath(col, row))))
                    {
                        missing++;
                    }
                }
            }
        }

        Console.WriteLine($"  -> 6 maps: {four}; World_L_A centre {origin}; Drana place ({px:F0}, {py:F0}): {drana}; zone frame ({fx:F0}, {fy:F0}) is {distance:F0} px away: {frame}");
        Console.WriteLine($"  -> starter centre {starterOrigin}; zone ids {zones}; Abyss landing zone {abyssZone} at ({ax:F0}, {ay:F0}), {abyssDistance:F0} px from the label: {landing}; middle/upper Abyss {abyssPoints} spawn points, {abyssOutside} off the map: {abyssLevels}; {tiles} tiles, {missing} missing");
        return four && origin && drana && frame && starterOrigin && zones && landing && abyssLevels && tiles == 296 && missing == 0;
    }

    private static bool RunAion2PetZonesScenario()
    {
        Console.WriteLine("[selftest] Aion 2 pet zones (Skeeve's data):");
        Func<DateTime> realClock = Aion2PetZones.UtcNow;
        Aion2PetZones.UtcNow = () => new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc); // before the middle Abyss comes out
        IReadOnlyList<PetZone> all = Aion2PetZones.All;
        bool owllau = Aion2PetZones.SubZones.Any(z => z.Key == "STR_Subzone_OwllauVillage" && z.Pets.Contains(1034)) && all.Single(z => z.Map == "World_L_A").Pets.Contains(1034);
        // The maps that are not out yet (Eltnen, Morheim, the starter zone, the upper Abyss) have no zone in the lists (Stacy, 2026-11-13);
        // the outer Abyss (Reshanta D, zone 23) is out, the middle one (C) is not.
        bool eltnen = all.All(z => z.Map != "World_L_B") && !Aion2PetZones.IsReleased("World_L_B");
        bool starter = all.All(z => z.Map != "World_L_Starter" && z.Map != "Abyss_Reshanta_C") && !Aion2PetZones.IsReleased("Abyss_Reshanta_C")
            && all.Count(z => z.Map == "Abyss_Reshanta_D") == 1 && all.Single(z => z.Map == "Abyss_Reshanta_D").Pets.Count > 0;
        // The Asmodian side a rift leads to: Altgard's sub-zones stay, Morheim is not out.
        bool noAltgard = Aion2PetZones.SubZones.Count(z => z.Map == "World_D_A") > 10 && all.Single(z => z.Map == "World_D_A").Pets.Count > 0
            && all.All(z => z.Map != "World_D_B") && !Aion2PetZones.IsReleased("World_D_B");
        IReadOnlyList<PetZone> spiderZones = Aion2PetZones.ZonesOf(1117);
        IReadOnlyList<string> spiderMobs = Aion2PetZones.MonsterNames(1117, "fr");
        bool spider = spiderZones.Count > 0 && spiderMobs.Count > 0 && spiderMobs[0].Length > 0;
        // Wednesday 2026-11-25 at 9:00 Belgian time, the middle Abyss comes out by itself: its zone and its pets appear, the others stay out.
        Aion2PetZones.UtcNow = () => new DateTime(2026, 11, 25, 7, 59, 0, DateTimeKind.Utc);
        bool beforeNine = !Aion2PetZones.IsReleased("Abyss_Reshanta_C") && Aion2PetZones.All.All(z => z.Map != "Abyss_Reshanta_C");
        Aion2PetZones.UtcNow = () => new DateTime(2026, 11, 25, 8, 0, 0, DateTimeKind.Utc);
        bool afterNine = Aion2PetZones.IsReleased("Abyss_Reshanta_C") && Aion2PetZones.All.Any(z => z.Map == "Abyss_Reshanta_C") && !Aion2PetZones.IsReleased("World_L_B");
        // Pets of Altgard whose monsters also live in the middle or outer Abyss: an Elyos farms them there once it is out (Stacy, 2026-12-30): Berserker Varg (middle),
        // Dull Mutant and Dull Mutant Brute (middle and outer).
        bool abyssFarm = new[] { 1018, 1180, 1154 }.All(p => Aion2PetZones.SourceOf(p) == PetSource.Farm);
        Aion2PetZones.UtcNow = () => new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc);
        abyssFarm &= Aion2PetZones.SourceOf(1018) == PetSource.AltgardOnly;
        Aion2PetZones.UtcNow = realClock;
        Console.WriteLine($"  -> pets of Altgard that also live in an open Abyss are farmed there: {abyssFarm}");
        // The 14 pets of the shop added since October (game data of 2026-12-30): named, and told as sold in the shop, not farmed.
        int[] recent = [1211, 1225, 1226, 1242, 1243, 1244, 1245, 1250, 1253, 1325, 1343, 1363, 1384, 1387];
        bool shopPets = recent.All(p => Aion2PetCatalog.PetIds.Contains(p) && Aion2PetZones.SourceOf(p) == PetSource.ShopOnly);
        Console.WriteLine($"  -> the 14 recent pets are in the list, from the shop: {shopPets} ({string.Join(", ", recent.Select(p => Aion2PetZones.SourceOf(p)).Distinct())})");
        starter &= beforeNine && afterNine && abyssFarm && shopPets;
        bool unknown = Aion2PetZones.ZonesOf(99999).Count == 0 && Aion2PetZones.MonsterNames(99999, "fr").Count == 0;
        int spawnsA = Aion2PetZones.SpawnsOn("World/World_L/World_L_A").Count;
        bool spawns = spawnsA > 100 && Aion2PetZones.SpawnTableOf("Abyss_Reshanta_A") == "Intersever/Abyss/Abyss_Reshanta_A";
        string perMap = string.Join(", ", all.GroupBy(z => z.Map).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"));
        // Where souls drop, after the game's own list (soul_places.json): the cases of Stacy's 2026-10-17/18 screenshots.
        var sources = Aion2PetCatalog.PetIds.GroupBy(Aion2PetZones.SourceOf).ToDictionary(g => g.Key, g => g.Count());
        bool sourcesOk = Aion2PetZones.SourceOf(1098) == PetSource.Farm          // Karnif modifié: Verteron and the Abyss
            && Aion2PetZones.SourceOf(1095) == PetSource.Farm                     // Esprit du vent supérieur: Jardin du Dieu de l'Illusion
            && Aion2PetZones.SourceOf(1193) == PetSource.AltgardOnly              // Charretier Shulack intoxiqué: Altgard only
            && Aion2PetZones.SourceOf(1122) == PetSource.ShopOnly                 // Jeune Tog: no drop, sold
            && Aion2PetZones.SourceOf(1001) == PetSource.Other                    // Dragon noir
            && Aion2PetZones.SourceOf(1139) == PetSource.FieldEvent               // Monstre du marais: the Defence events
            && Aion2PetZones.SourceOf(1058) == PetSource.Dungeon                  // Murute de fumée noire: the Fire Temple
            && Aion2PetZones.SourceOf(1206) == PetSource.BossOnly                 // Gardit d'élite: Divine Ansas only (2026-11-17)
            && Aion2PetZones.SourceOf(1156) == PetSource.BossOnly                 // Klaw d'élite: Bodyguard Teegant only
            && Aion2PetZones.SourceOf(1072) == PetSource.ShopOnly                 // Tog: "Altgard" for the game's list, no monster there; chests only (2026-11-21)
            && Aion2PetZones.SourceOf(1046) is PetSource.ShopOnly or PetSource.Other // Armadon: the same
            && Aion2PetZones.SourceOf(1133) == PetSource.NotOutYet                // Dionae de la forêt: Eltnen only, not out (2026-11-18)
            && ShopAdvice.Of(PetSource.NotOutYet, 0, 1) is { Recommended: true, ReasonKey: "PetShop.Why.NotOutYet" };
        spawns &= sourcesOk;
        Console.WriteLine($"  -> pet sources {sourcesOk}: {string.Join(", ", sources.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}"))}");
        Console.WriteLine($"  -> {all.Count} zones ({perMap}); Owllau has pet 1034: {owllau}; Eltnen {eltnen}; starter {starter}; Altgard and Morheim: {noAltgard}");
        Console.WriteLine($"  -> pet 1117 zones: {string.Join(" | ", spiderZones.Select(z => z.NameIn("fr")))}; monsters {spiderMobs.Count} (first \"{(spiderMobs.Count > 0 ? spiderMobs[0] : "")}\"): {spider}");
        Console.WriteLine($"  -> unknown pet empty: {unknown}; World_L_A spawn npcs {spawnsA}: {spawns}");
        return owllau && eltnen && starter && noAltgard && spider && unknown && spawns;
    }

    private static bool RunAion2PetCatalogScenario()
    {
        Console.WriteLine("[selftest] Aion 2 pet catalog (Skeeve's data):");
        int count = Aion2PetCatalog.PetIds.Count;
        bool names = Aion2PetCatalog.Name(1117, "fr") == "Araignée instable"
            && Aion2PetCatalog.Name(1117, "en") == "Unstable Spider"
            && Aion2PetCatalog.Name(1117, "tr") == "Unstable Spider"
            && Aion2PetCatalog.Name(99999, "fr") == "#99999";
        bool lookups = Aion2PetCatalog.PetOfSoulItem(534660086) == 1117
            && Aion2PetCatalog.Species(1117) == "Feral"
            && Aion2PetCatalog.MonstersOf(1034).Contains(2000924);
        Console.WriteLine($"  -> {count} pets; fr \"{Aion2PetCatalog.Name(1117, "fr")}\", en \"{Aion2PetCatalog.Name(1117, "en")}\", unknown id \"{Aion2PetCatalog.Name(99999, "fr")}\": {names}");
        Console.WriteLine($"  -> soul item 534660086 = pet {Aion2PetCatalog.PetOfSoulItem(534660086)}, species {Aion2PetCatalog.Species(1117)}, pet 1034 mobs {Aion2PetCatalog.MonstersOf(1034).Count}: {lookups}");
        return count == 221 && names && lookups;
    }

    /// <summary>
    /// The zone and the local player's place from the packets, through <see cref="Aion2PacketCombatSource.Ingest"/>: the
    /// 2026-10-16 login zone frame (22:49:55, Verteron town) and teleport zone frame (23:09:45, Drana Plantation), a
    /// position frame (0x3C37) and a movement frame (0x1C37) of the 22:42:29 capture. None of the captures holds a
    /// position frame of the player's own character (each one of them belongs to another player, Souka among them), so
    /// the scenario makes the frame's entity the local player the way a session frame does.
    /// </summary>
    private static bool RunAion2PlayerPositionScenario()
    {
        Console.WriteLine("[selftest] Aion 2 zone and player position (zone frame, position and movement frames):");
        const string loginZone = "213601000000F203000025CB2D0000000000726C66C7E9250A4800808146B89159430000000000000000000000000000";
        const string teleportZone = "213602000000F203000070234000000000002BDCF24795FE79C700F43446EE5780420200000000000000000000000000";
        const string soukaPosition = "3C37820203016B54C7AEF4084800A6824682AA5F420000018021C7004BB8C84D56"; // entity 258
        const string otherPosition = "3C37ACCB02034BCA68C754120A4800CC81463A826B42070201A4AAF500EFA6F65FE002"; // entity 42412
        const string movement = "1C37D346050302822EC7E51FF347DDFF704689A6D379"; // entity 9043
        const string shortZone = "213601000000F203";

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var dir = (Aion2EntityDirectory)source.Entities;
        Aion2PlayerPosition position = source.Position;
        int changed = 0;
        position.Changed += () => changed++;
        var t0 = new DateTime(2026, 10, 16, 23, 9, 45, DateTimeKind.Utc);
        uint seq = 1000;
        void Feed(double seconds, string hex)
        {
            byte[] wire = WireFrame(hex);
            source.Ingest(new TcpSegment(t0.AddSeconds(seconds), "10.0.0.1:13328", "192.168.0.2:50000", seq, wire, FromServer: true));
            seq += (uint)wire.Length;
        }

        static bool Near((float X, float Y, DateTime At)? last, float x, float y) => last is { } l && Math.Abs(l.X - x) < 0.01 && Math.Abs(l.Y - y) < 0.01;
        static float F(string hex, int offset) => BitConverter.ToSingle(Convert.FromHexString(hex), offset);

        bool empty = position.Last is null && position.ZoneId == 0 && position.Map is null;
        // No local player known yet: the position frame is nobody's.
        Feed(0.5, soukaPosition);
        bool unknownIgnored = dir.LocalPlayerId == -1 && position.Last is null && changed == 0;

        Feed(1.0, loginZone);
        bool login = position.ZoneId == 1010 && position.Map?.Key == "World_L_A" && Near(position.Last, F(loginZone, 18), F(loginZone, 22))
            && position.Last?.At == t0.AddSeconds(1.0) && changed == 1;

        dir.LocalPlayerId = 258;
        Feed(1.05, soukaPosition); // 50 ms after the last Changed: noted, not raised
        bool ownFrame = Near(position.Last, F(soukaPosition, 5), F(soukaPosition, 9)) && changed == 1;
        Feed(1.5, otherPosition);
        bool otherIgnored = Near(position.Last, F(soukaPosition, 5), F(soukaPosition, 9)) && changed == 1;

        Feed(2.0, movement); // 9043 is not the local player
        bool otherMoveIgnored = Near(position.Last, F(soukaPosition, 5), F(soukaPosition, 9)) && changed == 1;
        dir.LocalPlayerId = 9043;
        Feed(2.1, movement);
        bool moved = Near(position.Last, F(movement, 6), F(movement, 10)) && changed == 2;

        // 50 ms later, but a zone frame always raises; the teleport keeps zone 1010 (both places are in Verteron).
        Feed(2.15, teleportZone);
        (double px, double py) = position.Map?.ToPixel(position.Last?.X ?? 0, position.Last?.Y ?? 0) ?? (0, 0);
        bool teleport = position.ZoneId == 1010 && Near(position.Last, F(teleportZone, 18), F(teleportZone, 22)) && changed == 3
            && Math.Sqrt((px - 5221) * (px - 5221) + (py - 3361) * (py - 3361)) < 250;

        Feed(3.0, shortZone);
        bool shortIgnored = position.ZoneId == 1010 && Near(position.Last, F(teleportZone, 18), F(teleportZone, 22)) && changed == 3;

        // A zone without a map and without a place in its frame: the old place belonged to the old map.
        position.NoteZone(600001, null, null, t0.AddSeconds(4));
        bool noMap = position.ZoneId == 600001 && position.Map is null && position.Last is null && changed == 4;

        // Stacy's own character (Boulenbouche, 9079) in the 22:42:29 capture: six of the detailed-stats frames only the
        // local player receives settle who that is, then his own effect frame (cast on himself) gives his place, while an
        // effect another player (42008) renewed on him ends in that player's place and is not taken.
        using var stacy = new Aion2PacketCombatSource(Aion2Protocol.Load());
        Aion2PlayerPosition stacyPosition = stacy.Position;
        uint stacySeq = 5000;
        void FeedStacy(double seconds, string hex)
        {
            byte[] wire = WireFrame(hex);
            stacy.Ingest(new TcpSegment(t0.AddSeconds(seconds), "10.0.0.1:13328", "192.168.0.2:50000", stacySeq, wire, FromServer: true));
            stacySeq += (uint)wire.Length;
        }

        const string ownEffect = "2A38F746011348ABCBF809102700000000000043D37346A1010000F746010ED3F50000CB4B6BC76A1F094800888146";
        const string renewedByOther = "2B38F746134BA0C2BB09B80B00000000000011BA7346A101000098C80201F8C5F5000200096CC7C0FC084800EC8146";
        FeedStacy(0.0, ownEffect);
        bool notYetSettled = stacyPosition.Last is null;
        foreach (string stats in new[] { "008DF746010201DC0D00000464000000", "008DF746010101170D0000", "008DF746010101C90C0000", "008DF746010101360C0000", "008DF746010101A30B0000", "008DF746010101380C0000" })
        {
            FeedStacy(0.1, stats);
        }

        var stacyDir = (Aion2EntityDirectory)stacy.Entities;
        int effectLength = ownEffect.Length / 2;
        FeedStacy(1.0, ownEffect);
        bool ownEffectTaken = stacyDir.IsSettledLocalPlayer(9079) && Near(stacyPosition.Last, F(ownEffect, effectLength - 12), F(ownEffect, effectLength - 8))
            && Math.Abs(stacyPosition.Last!.Value.X - -60235.79f) < 0.01;
        FeedStacy(1.5, renewedByOther);
        bool othersEffectIgnored = Near(stacyPosition.Last, F(ownEffect, effectLength - 12), F(ownEffect, effectLength - 8));

        Console.WriteLine($"  -> nothing known at first: {empty}; a position frame before the local player is known is ignored: {unknownIgnored}");
        Console.WriteLine($"  -> login zone frame: zone 1010, World_L_A, its place: {login}");
        Console.WriteLine($"  -> the local player's position frame is taken (within 200 ms, no Changed): {ownFrame}; another entity's ignored: {otherIgnored}");
        Console.WriteLine($"  -> movement frame of another entity ignored: {otherMoveIgnored}; of the local player taken: {moved}");
        Console.WriteLine($"  -> teleport zone frame: its place, Changed raised at once, pixel ({px:F0}, {py:F0}) on Drana: {teleport}");
        Console.WriteLine($"  -> an 8-byte zone frame changes nothing: {shortIgnored}; a zone with no map clears the place: {noMap}");
        Console.WriteLine($"  -> Stacy's own effect frame before he is known ignored: {notYetSettled}; after the detailed stats, taken: {ownEffectTaken}; another player's effect on him ignored: {othersEffectIgnored}");
        return empty && unknownIgnored && login && ownFrame && otherIgnored && otherMoveIgnored && moved && teleport && shortIgnored && noMap
            && notYetSettled && ownEffectTaken && othersEffectIgnored;
    }

    private static byte[] WireFrame(string hex)
    {
        byte[] body = Convert.FromHexString(hex);
        var wire = new List<byte>();
        int length = body.Length + 4;
        while (length >= 0x80)
        {
            wire.Add((byte)(length & 0x7f | 0x80));
            length >>= 7;
        }

        wire.Add((byte)length);
        wire.AddRange(body);
        return wire.ToArray();
    }

    // The login pet list (opcode 0x0090) of the 2026-10-16 capture, shared by the pet scenarios.
    private const string PetLoginList =
            "0090F40300008F01EA030000EA03000001000000EB030000EB03000001000000EC030000EC03000001000000ED030000ED03" +
            "000001000000EE030000EE03000001000000EF030000EF03000001000000F1030000F103000001000000F2030000F2030000" +
            "01000000F3030000F303000001000000F4030000F403000003000000F5030000F503000001000000F6030000F60300000100" +
            "0000F7030000F703000001000000F8030000F803000001000000FA030000FA03000001000000FD030000FD03000001000000" +
            "0204000002040000010000000304000003040000010000000404000004040000010000000504000005040000010000000704" +
            "000007040000010000000904000009040000010000000A0400000A040000010000000C0400000C040000010000000D040000" +
            "0D040000010000000E0400000E040000010000000F0400000F04000001000000100400001004000001000000110400001104" +
            "0000010000001204000012040000010000001304000013040000010000001404000014040000010000001504000015040000" +
            "0200000016040000160400000100000017040000170400000100000018040000180400000100000019040000190400000100" +
            "00001A0400001A040000010000001C0400001C040000010000001E0400001E04000001000000200400002004000001000000" +
            "2104000021040000010000002204000022040000020000002304000023040000010000002404000024040000010000002604" +
            "000026040000020000002804000028040000010000002904000029040000010000002A0400002A040000010000002B040000" +
            "2B040000010000002C0400002C04000001000000300400003004000001000000310400003104000001000000320400003204" +
            "0000020000003304000033040000010000003604000036040000010000003804000038040000010000003904000039040000" +
            "010000003B0400003B040000010000003C0400003C040000020000003E0400003E040000030000003F0400003F0400000100" +
            "0000400400004004000001000000410400004104000001000000420400004204000001000000430400004304000002000000" +
            "4404000044040000010000004504000045040000010000004604000046040000010000004804000048040000010000004904" +
            "000049040000010000004A0400004A040000010000004B0400004B040000010000004D0400004D040000010000004E040000" +
            "4E04000001000000500400005004000001000000520400005204000001000000540400005404000001000000550400005504" +
            "0000010000005604000056040000010000005A0400005A040000010000005B0400005B040000010000005D0400005D040000" +
            "020000005E0400005E040000010000005F0400005F0400000100000060040000600400000100000061040000610400000100" +
            "0000640400006404000001000000650400006504000001000000660400006604000002000000670400006704000001000000" +
            "6804000068040000010000006A0400006A040000010000006D0400006D040000010000007104000071040000010000007204" +
            "000072040000010000007404000074040000010000007504000075040000010000007A0400007A040000010000007B040000" +
            "7B040000010000007C0400007C04000001000000810400008104000001000000830400008304000001000000840400008404" +
            "0000010000008504000085040000010000008604000086040000010000008704000087040000010000008804000088040000" +
            "010000008C0400008C040000010000008D0400008D040000010000008F0400008F0400000100000090040000900400000200" +
            "0000910400009104000001000000970400009704000001000000980400009804000001000000990400009904000001000000" +
            "9C0400009C040000010000009D0400009D040000010000009E0400009E040000010000009F0400009F04000001000000A004" +
            "0000A004000001000000A1040000A104000001000000A2040000A204000001000000A4040000A404000001000000A5040000" +
            "A504000001000000A6040000A604000001000000A7040000A704000001000000A8040000A804000002000000AA040000AA04" +
            "000001000000AB040000AB04000001000000AC040000AC04000001000000AD040000AD04000001000000AE040000AE040000" +
            "01000000B0040000B004000001000000B2040000B204000001000000B3040000B304000001000000B4040000B40400000300" +
            "0000B7040000B704000001000000BD040000BD04000001000000BE040000BE04000002000000BF040000BF04000001000000" +
            "C0040000C004000001000000C1040000C10400000100000073EA03000009000000EB0300000C000000EC0300000C000000ED" +
            "03000007000000EE03000011000000EF03000000000000F103000005000000F30300000D000000F403000000000000F50300" +
            "0008000000F603000006000000F703000003000000F803000006000000F903000003000000FE030000020000000104000004" +
            "0000000204000003000000030400000300000004040000050000000504000008000000060400000400000007040000090000" +
            "0009040000080000000A040000140000000B040000020000000D040000010000000E0400000A0000000F0400000900000010" +
            "040000090000001204000006000000150400002600000016040000050000001704000011000000180400000D000000190400" +
            "00080000001A040000010000001B040000010000001C040000040000001E0400000500000020040000050000002104000005" +
            "000000220400001700000023040000050000002404000003000000260400001A000000280400001500000029040000010000" +
            "002A040000070000002B040000080000002D04000002000000310400000F0000003204000001000000330400000D00000035" +
            "0400000200000038040000050000003B040000180000003C0400000B0000003E040000000000003F0400000A000000410400" +
            "000A000000430400001200000044040000050000004504000011000000460400000A000000490400000D0000004A04000012" +
            "0000004D040000000000004E0400000A0000005404000002000000550400000800000056040000160000005A040000040000" +
            "005D040000010000005E040000070000005F0400000500000060040000040000006304000001000000640400000400000065" +
            "040000050000006604000004000000670400000500000068040000050000006A040000120000007104000000000000740400" +
            "000000000075040000100000007A040000050000007B040000180000007C0400000500000081040000020000008304000005" +
            "0000008D040000170000008F04000005000000900400000200000091040000090000009A040000020000009D0400000F0000" +
            "009E04000005000000A104000005000000A20400000A000000A604000005000000A804000007000000AA04000009000000AB" +
            "04000010000000AC0400000A000000AD0400000E000000B004000002000000B204000004000000B70400000D000000B90400" +
            "0004000000BA04000002000000BE04000000000000BF04000008000000C004000006000000C304000003000000";

    private static bool RunAion2PetCollectionScenario()
    {
        Console.WriteLine("[selftest] Aion 2 pet collection from the packets (real 2026-10-16 frames):");
        // The login pet list (opcode 0x0090) cut after its two sections: header, 143 levels, 115 souls.
        const string loginList = PetLoginList;
        uint seq = 100;
        void Feed(Aion2PacketCombatSource target, string hex)
        {
            byte[] wire = WireFrame(hex);
            target.Ingest(Segment(seq, wire));
            seq += (uint)wire.Length;
        }

        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        var changes = new List<(Aion2PetState State, bool LeveledUp)>();
        source.Pets.Changed += (state, up) => changes.Add((state, up));
        Feed(source, loginList);
        var pets = source.Pets.Pets;
        bool list = pets.Count == 156 && pets[1117] == new Aion2PetState(1117, 2, 1) && pets[1034] == new Aion2PetState(1034, 1, 20)
            && pets[1017] == new Aion2PetState(1017, 0, 3) && pets.Values.Count(p => p.Level == 3) == 3 && source.Pets.ListedAt is not null;
        Console.WriteLine($"  -> login list: {pets.Count} pets, 1117 = level 2 / 1 soul, 1034 = level 1 / 20, 1017 = level 0 / 3, {pets.Values.Count(p => p.Level == 3)} at level 3: {list}");

        Feed(source, "0D90015D04000002000000");
        bool souls = source.Pets.Pets[1117].Souls == 3 && changes.Count == 1 && !changes[0].LeveledUp;
        Feed(source, "149000005D0400000200000003070000001248000000000000");
        bool level = source.Pets.Pets[1117] == new Aion2PetState(1117, 2, 0) && changes.Count == 2 && changes[1].LeveledUp;
        Feed(source, "0D90010A04000001000000");
        bool soul2 = source.Pets.Pets[1034].Souls == 21;
        Console.WriteLine($"  -> +2 souls on 1117 = 3: {souls}; level frame = (1117, 2, 0) and raised as a level-up: {level}; +1 on 1034 = 21: {soul2}");

        // Short or malformed frames change nothing.
        int before = changes.Count;
        Feed(source, "0D9001");
        Feed(source, "0D90015D040000");
        Feed(source, "14900000");
        Feed(source, "0090F4030000FF");
        bool malformed = changes.Count == before && source.Pets.Pets.Count == 156;
        // Several pets in one soul frame; a gain outside 1..999 is ignored.
        Feed(source, "0D90020A04000001000000" + "5D040000E8030000");
        bool several = source.Pets.Pets[1034].Souls == 22 && source.Pets.Pets[1117].Souls == 0;

        bool phase = source.Pets.Phase == 1 && source.Pets.Needed(1).Count == Aion2PetCatalog.PetIds.Count - pets.Values.Count(p => p.Level >= 1);
        source.Pets.ApplySouls(2074, 4);
        Aion2PetState direct = source.Pets.Pets[2074];
        bool apply = direct == new Aion2PetState(2074, 0, 4) && direct.Needed == 5 && !direct.IsTop;
        source.Pets.ApplySouls(2074, 1);
        bool collected = source.Pets.Pets[2074] == new Aion2PetState(2074, 1, 0) && changes[^1].LeveledUp;
        Console.WriteLine($"  -> malformed frames ignored: {malformed}; several pets per frame: {several}; phase 1: {phase}; direct souls: {apply}; 5th soul collects: {collected}");

        // Saved per character: nothing is written without a folder; with one, as soon as the name is known.
        string folder = Path.Combine(Path.GetTempPath(), "aiondps-pets-" + Guid.NewGuid().ToString("N"));
        bool persisted;
        try
        {
            using var late = new Aion2PacketCombatSource(Aion2Protocol.Load(), petsFolder: folder);
            Feed(late, loginList);
            bool notYet = !Directory.Exists(folder);
            ((Aion2EntityDirectory)late.Entities).SetLocalCharacter(new Aion2CharacterInfo(331, "Aahz", 6, 33, Array.Empty<Aion2EquippedItem>(), DateTime.Now));
            late.Poll(false);
            string file = Aion2PetCollection.PathFor(folder, "Aahz");
            bool written = File.Exists(file);
            Feed(late, "0D90015D04000002000000");
            using var next = new Aion2PacketCombatSource(Aion2Protocol.Load(), ownCharacterName: "Aahz", petsFolder: folder);
            var restored = next.Pets.Pets;
            persisted = notYet && written && restored.Count == 156 && restored[1117].Souls == 3 && restored[1034] == new Aion2PetState(1034, 1, 20) && next.Pets.ListedAt is not null;
            Console.WriteLine($"  -> nothing written before the name is known, saved when it is, reloaded at start with the latest change: {persisted}");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }

        // Login as another character: the list comes before the character record, so it must not be
        // saved under the previous name, and the new name keeps it instead of reloading its old file.
        string altFolder = Path.Combine(Path.GetTempPath(), "aiondps-pets-" + Guid.NewGuid().ToString("N"));
        bool alt;
        try
        {
            Directory.CreateDirectory(altFolder);
            string fileA = Aion2PetCollection.PathFor(altFolder, "A");
            string fileB = Aion2PetCollection.PathFor(altFolder, "B");
            File.WriteAllText(fileB, "{\"Pets\":null}"); // a damaged old file must not crash either
            using var two = new Aion2PacketCombatSource(Aion2Protocol.Load(), ownCharacterName: "A", petsFolder: altFolder);
            Feed(two, loginList);
            bool heldBack = !File.Exists(fileA);
            ((Aion2EntityDirectory)two.Entities).SetLocalCharacter(new Aion2CharacterInfo(332, "B", 6, 33, Array.Empty<Aion2EquippedItem>(), DateTime.Now));
            alt = heldBack && !File.Exists(fileA) && two.Pets.Character == "B" && two.Pets.Pets.Count == 156 && File.Exists(fileB)
                && Aion2PetCollection.Load(fileB).Pets.Count == 156;
            Console.WriteLine($"  -> list of an alt not saved under the old name, kept and saved under the new one: {alt}");
        }
        finally
        {
            try { Directory.Delete(altFolder, recursive: true); } catch (IOException) { }
        }

        // No list ever received (meter started in game): soul and level frames are ignored, nothing is saved.
        // Odd lists (two different ids, a level above 3) are ignored whole; the login list then works normally.
        string noListFolder = Path.Combine(Path.GetTempPath(), "aiondps-pets-" + Guid.NewGuid().ToString("N"));
        bool noList;
        try
        {
            using var bare = new Aion2PacketCombatSource(Aion2Protocol.Load(), ownCharacterName: "C", petsFolder: noListFolder);
            Feed(bare, "0D90015D04000002000000");
            Feed(bare, "149000005D0400000200000003070000001248000000000000");
            bool ignoredFrames = bare.Pets.Pets.Count == 0 && bare.Pets.ListedAt is null;
            Feed(bare, "00900000000001" + "EA030000EB03000001000000" + "00");
            Feed(bare, "00900000000001" + "EA030000EA03000004000000" + "00");
            bool oddIgnored = bare.Pets.Pets.Count == 0 && bare.Pets.ListedAt is null;
            bool nothingSaved = !Directory.Exists(noListFolder) || Directory.GetFiles(noListFolder).Length == 0;
            Feed(bare, "00900000000001" + "EA030000EA03000001000000" + "00");
            Feed(bare, "0D9001EA03000002000000");
            noList = ignoredFrames && oddIgnored && nothingSaved && bare.Pets.Pets.Count == 1 && bare.Pets.Pets[1002] == new Aion2PetState(1002, 1, 2);
            Console.WriteLine($"  -> no list yet: soul / level frames ignored: {ignoredFrames}; list with different ids or level 4 ignored: {oddIgnored}; nothing saved: {nothingSaved}; then a valid list works: {noList}");
        }
        finally
        {
            try { Directory.Delete(noListFolder, recursive: true); } catch (IOException) { }
        }

        // An id missing from the catalog does not pin the phase.
        var odd = new Aion2PetCollection();
        odd.ApplyList(Aion2PetCatalog.PetIds.Select(id => (id, 1)).Append((999999, 0)), Array.Empty<(int, int)>(), DateTime.UtcNow);
        bool oddPhase = odd.Phase == 2;
        Console.WriteLine($"  -> a pet outside the catalog does not hold the phase back: {oddPhase}");

        return list && souls && level && soul2 && malformed && several && phase && apply && collected && persisted && alt && noList && oddPhase;
    }

    private static bool RunAion2PetLevelRaisedScenario()
    {
        Console.WriteLine("[selftest] Aion 2 pet level raised:");
        uint seq = 100;
        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        void Feed(string hex)
        {
            byte[] wire = WireFrame(hex);
            source.Ingest(Segment(seq, wire));
            seq += (uint)wire.Length;
        }

        var raised = new List<(Aion2PetState State, int Previous)>();
        source.Pets.LevelRaised += (state, previous) => raised.Add((state, previous));
        // The pets' souls before any list are ignored, so nothing could be raised.
        source.Pets.ApplySouls(1017, 9);
        source.Pets.ApplyLevel(1034, 2);
        Feed(PetLoginList);
        bool listQuiet = raised.Count == 0;

        // The real level frame of pet 1117 (0x145D) with the id swapped to pet 1034 (0x040A), which is level 1
        // in the login list: a real rise 1 -> 2.
        const string level1034 = "149000000A0400000200000003070000001248000000000000";
        Feed(level1034);
        bool rise = raised.Count == 1 && raised[0].State == new Aion2PetState(1034, 2, 0) && raised[0].Previous == 1;
        Feed(level1034);
        bool repeated = raised.Count == 1;
        // The real 1117 level-2 frame on 1117, already level 2 in the list: the game repeats it, no event.
        Feed("149000005D0400000200000003070000001248000000000000");
        bool same = raised.Count == 1;

        // A pet missing from the list collecting its 5th soul: previous level 0, now level 1.
        source.Pets.ApplySouls(2074, 4);
        bool partial = raised.Count == 1;
        source.Pets.ApplySouls(2074, 1);
        bool collected = raised.Count == 2 && raised[1].State == new Aion2PetState(2074, 1, 0) && raised[1].Previous == 0;

        // The "pet obtained" frame 0x0990: 0990 | 00 00 | pet id u32 | level u32. The layout is SkeeveTV's;
        // none of our captures holds one, so this frame is built by hand. Pet 1017 (0x03F9) is souls-only
        // (level 0) in the list.
        Feed("09900000F903000001000000");
        bool added = raised.Count == 3 && raised[2].State == new Aion2PetState(1017, 1, 0) && raised[2].Previous == 0
            && source.Pets.Pets[1017].Level == 1;
        // A short 0x0990 frame changes nothing.
        Feed("0990000000");
        bool shortFrame = raised.Count == 3;

        // The login list again (a second login or a replay) never counts as a rise.
        Feed(PetLoginList);
        bool relogin = raised.Count == 3;
        // Neither does restoring a saved collection.
        var saved = new Aion2PetCollection();
        saved.ApplyList(new[] { (1034, 3) }, Array.Empty<(int, int)>(), DateTime.Now);
        source.Pets.Restore(saved);
        bool restore = raised.Count == 3;

        Console.WriteLine($"  -> nothing before/at the list: {listQuiet}; 1034 level 1 -> 2 raised once: {rise}; same frame twice: {repeated}; 1117 already level 2: {same}");
        Console.WriteLine($"  -> 4 souls quiet: {partial}; 5th soul collects (previous 0): {collected}; 0x0990 obtains 1017: {added}; short 0x0990 ignored: {shortFrame}; login list again: {relogin}; restore: {restore}");
        return listQuiet && rise && repeated && same && partial && collected && added && shortFrame && relogin && restore;
    }

    private static bool RunPetsViewScenario()
    {
        Console.WriteLine("[selftest] Pets window view builder:");
        uint seq = 100;
        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        byte[] wire = WireFrame(PetLoginList);
        source.Ingest(Segment(seq, wire));
        Aion2PetCollection pets = source.Pets;
        var noPins = new HashSet<int>();

        PetsViewModel plain = PetsView.Build(pets, "en", noPins, null, null);
        bool phase = plain.Phase == 1 && !plain.PinnedOnly && plain.Rows.Count > 0 && plain.Rows.All(r => r.Level == 0);
        bool sorted = plain.Rows.Zip(plain.Rows.Skip(1)).All(p => p.First.SoulsLeft <= p.Second.SoulsLeft);
        bool steps = plain.Steps.Count == 3 && plain.Steps[0].Level == 1 && plain.Steps[0].Total == Aion2PetCatalog.PetIds.Count(Aion2PetZones.IsAvailable) && plain.Steps[0].Total < Aion2PetCatalog.PetIds.Count && plain.Steps[0].Reached is > 0 and <= 143;
        bool total = plain.SoulsLeftTotal == plain.Rows.Sum(r => r.SoulsLeft);
        bool left = plain.Rows.All(r => r.SoulsLeft == Math.Max(0, 5 - r.Souls));

        PetsViewModel pinned = PetsView.Build(pets, "en", new HashSet<int> { 1117, 1034 }, null, null);
        PetRow? spider = pinned.Rows.FirstOrDefault(r => r.PetId == 1117);
        PetRow? owl = pinned.Rows.FirstOrDefault(r => r.PetId == 1034);
        bool pins = pinned.PinnedOnly && pinned.Rows.Count == 2 && spider is { Pinned: true, Level: 2, Souls: 1, Needed: 75, SoulsLeft: 74 }
            && owl is { Pinned: true, Level: 1, Souls: 20, Needed: 25, SoulsLeft: 5 } && pinned.SoulsLeftTotal == 79;

        // The Pets window ("Sur la carte" toggles): the same pins only mark the rows, the list stays the whole phase.
        PetsViewModel window = PetsView.Build(pets, "en", new HashSet<int> { 1117, 1034 }, null, null, pinsFilter: false);
        bool windowWhole = !window.PinnedOnly && window.Rows.Count == plain.Rows.Count
            && window.Rows.Where(r => r.Pinned).All(r => r.PetId is 1117 or 1034) && window.Rows.Count(r => !r.Pinned) >= plain.Rows.Count - 2;
        pins &= windowWhole;

        int topPet = pets.Pets.Values.First(p => p.Level == 3).PetId;
        PetsViewModel topOnly = PetsView.Build(pets, "en", new HashSet<int> { topPet }, null, null);
        bool topIgnored = !topOnly.PinnedOnly && topOnly.Rows.Count == plain.Rows.Count;

        PetsViewModel feral = PetsView.Build(pets, "en", noPins, "Feral", null);
        bool species = feral.Rows.Count > 0 && feral.Rows.Count < plain.Rows.Count && feral.Rows.All(r => r.Species == "Feral");

        int noZoneId = Aion2PetCatalog.PetIds.FirstOrDefault(id => Aion2PetZones.ZonesOf(id).Count == 0
            && pets.Needed(3).Any(p => p.PetId == id));
        PetsViewModel orphan = PetsView.Build(pets, "en", new HashSet<int> { noZoneId }, null, null);
        bool noZone = noZoneId != 0 && orphan.PinnedOnly && orphan.Rows.Single().Zone is null && orphan.Zones.Count == 0;

        bool zonesOk = plain.Zones.Count > 0 && plain.Zones.All(z => z.PetsHere > 0 && !z.Chosen)
            && plain.Zones.Zip(plain.Zones.Skip(1)).All(p => p.First.PetsHere > p.Second.PetsHere
                || (p.First.PetsHere == p.Second.PetsHere && p.First.SoulsLeft <= p.Second.SoulsLeft))
            && plain.Rows.Where(r => r.Zone is not null).All(r => plain.Zones.Any(z => z.Name == r.Zone));
        PetZoneRow first = plain.Zones[0];
        PetsViewModel farm = PetsView.Build(pets, "en", noPins, null, first.Key);
        bool chosen = farm.Zones.Count(z => z.Chosen) == 1 && farm.Zones.Single(z => z.Chosen).Key == first.Key;

        PetsViewModel bare = PetsView.Build(new Aion2PetCollection(), "fr", noPins, null, null);
        bool noList = bare.Phase == 1 && bare.Rows.Count == Aion2PetCatalog.PetIds.Count(Aion2PetZones.IsAvailable) && bare.Steps[0].Reached == 0;

        var two = new Aion2PetCollection();
        two.ApplyList(Aion2PetCatalog.PetIds.Select(id => (id, 1)), new[] { (Aion2PetCatalog.PetIds.First(), 3) }, DateTime.UtcNow);
        PetsViewModel phase2 = PetsView.Build(two, "en", noPins, null, null);
        bool phaseTwo = phase2.Phase == 2 && phase2.Rows.Count == Aion2PetCatalog.PetIds.Count(Aion2PetZones.IsAvailable) && phase2.Rows[0].SoulsLeft == 22 && phase2.Rows[1].SoulsLeft == 25;
        phase &= phaseTwo;

        // The window's species groups (PetsView.Group): chip order, the list's order kept inside a group, counts adding up.
        IReadOnlyList<PetGroup> groups = PetsView.Group(plain.Rows, null, "");
        var order = PetsView.SpeciesOrder.ToList();
        bool grouped = groups.Count > 1 && groups.Sum(g => g.Rows.Count) == plain.Rows.Count
            && groups.Zip(groups.Skip(1)).All(p => order.IndexOf(p.First.Species) < order.IndexOf(p.Second.Species))
            && groups.All(g => g.Rows.Count > 0 && g.Rows.All(r => r.Species == g.Species)
                && g.Rows.SequenceEqual(plain.Rows.Where(r => r.Species == g.Species)))
            && groups.Single(g => g.Species == "Feral").Rows.Count == feral.Rows.Count;
        bool emptySearch = PetsView.Group(plain.Rows, null, "   ").Sum(g => g.Rows.Count) == plain.Rows.Count
            && PetsView.Group(plain.Rows, null, null).Sum(g => g.Rows.Count) == plain.Rows.Count;

        // The search: a French monster name with an accent, typed in capitals without it, finds its pet; with the
        // species chip on, only that species' group is left.
        PetsViewModel french = PetsView.Build(pets, "fr", noPins, null, null);
        PetRow? accented = french.Rows.FirstOrDefault(r => r.Monsters.Any(m => m.Any(c => "éèêàâçîôûù".Contains(c))));
        string monster = accented?.Monsters.First(m => m.Any(c => "éèêàâçîôûù".Contains(c))) ?? "";
        string typed = new string(monster.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray()).ToUpperInvariant();
        IReadOnlyList<PetGroup> found = PetsView.Group(french.Rows, null, typed);
        bool accents = accented is not null && found.SelectMany(g => g.Rows).Any(r => r.PetId == accented.PetId)
            && found.SelectMany(g => g.Rows).All(r => r.Monsters.Any(m => PetsView.Fold(m).Contains(PetsView.Fold(typed))))
            && PetsView.Fold("  Araignée   GÉANTE ") == "araignee geante";
        IReadOnlyList<PetGroup> mine = PetsView.Group(french.Rows, accented?.Species, typed);
        IReadOnlyList<PetGroup> other = PetsView.Group(french.Rows, order.First(o => o != accented?.Species), typed);
        bool combined = mine.Count == 1 && mine[0].Species == accented?.Species && mine[0].Rows.Any(r => r.PetId == accented?.PetId)
            && other.All(g => g.Rows.All(r => r.Species != accented?.Species))
            && PetsView.Group(french.Rows, null, "zzqx-nothing").Count == 0;
        // The pet's own name and its zone are searched too.
        PetRow zoned = french.Rows.First(r => r.Zone is not null);
        bool nameZone = PetsView.Group(french.Rows, null, zoned.Name.ToUpperInvariant()).SelectMany(g => g.Rows).Any(r => r.PetId == zoned.PetId)
            && PetsView.Group(french.Rows, null, zoned.Zone).SelectMany(g => g.Rows).Any(r => r.PetId == zoned.PetId);

        // The zones follow the search: all rows give the model's own zones; the rows left by a search give only their
        // zones, with the counts and souls of those pets alone.
        bool zonesSame = PetsView.ZonesFor(french.Rows, "fr", null).Select(z => (z.Key, z.PetsHere, z.SoulsLeft))
            .SequenceEqual(french.Zones.Select(z => (z.Key, z.PetsHere, z.SoulsLeft)));
        var left1 = found.SelectMany(g => g.Rows).ToList();
        IReadOnlyList<PetZoneRow> searched = PetsView.ZonesFor(left1, "fr", null);
        bool zonesSearch = searched.Count > 0 && searched.Count <= french.Zones.Count
            && searched.All(z => Aion2PetZones.All.Single(a => a.Key == z.Key) is var pz
                && z.PetsHere == left1.Count(r => pz.Pets.Contains(r.PetId))
                && z.SoulsLeft == left1.Where(r => pz.Pets.Contains(r.PetId)).Sum(r => r.SoulsLeft))
            && left1.Where(r => r.Zone is not null).All(r => searched.Any(z => z.Name == r.Zone))
            && PetsView.ZonesFor(PetsView.Group(french.Rows, null, "zzqx-nothing").SelectMany(g => g.Rows), "fr", null).Count == 0;
        bool zonesFollow = zonesSame && zonesSearch;

        Console.WriteLine($"  -> phase list {phase}, sorted {sorted}, steps {steps}, totals {total}/{left}, pins {pins}, level-3 pin ignored {topIgnored}");
        Console.WriteLine($"  -> species {species}, pet {noZoneId} without zone {noZone}, zones {zonesOk}, chosen {chosen}, no list {noList}");
        Console.WriteLine($"  -> groups {grouped} ({string.Join(", ", groups.Select(g => g.Species + " " + g.Rows.Count))}), empty search {emptySearch}, "
            + $"\"{typed}\" finds pet {accented?.PetId} {accents}, species + search {combined}, name/zone {nameZone}, zones follow search {zonesFollow} ({searched.Count}/{french.Zones.Count})");
        return phase && sorted && steps && total && left && pins && topIgnored && species && noZone && zonesOk && chosen && noList
            && grouped && emptySearch && accents && combined && nameZone && zonesFollow;
    }

    /// <summary>
    /// What the map and list panels show (<see cref="PetTrackerView.Build"/>): the 2026-10-16 login pet list and the
    /// 23:09:45 teleport zone frame (zone 1010, Drana Plantation) through <see cref="Aion2PacketCombatSource.Ingest"/>.
    /// </summary>
    private static bool RunPetTrackerViewScenario()
    {
        Console.WriteLine("[selftest] Pet map and list panels (tracker view):");
        const string teleportZone = "213602000000F203000070234000000000002BDCF24795FE79C700F43446EE5780420200000000000000000000000000";
        using var source = new Aion2PacketCombatSource(Aion2Protocol.Load());
        uint seq = 100;
        foreach (string hex in new[] { PetLoginList, teleportZone })
        {
            byte[] wire = WireFrame(hex);
            source.Ingest(Segment(seq, wire));
            seq += (uint)wire.Length;
        }

        var noPins = new HashSet<int>();
        TrackerModel here = PetTrackerView.Build(source.Pets, source.Position, "en", noPins, null);
        var petIds = here.Pets.Select(p => p.PetId).ToHashSet();
        bool map = here.Map?.Key == "World_L_A" && here.ZoneName.Length > 0;
        bool player = here.Player is { } at && Math.Sqrt((at.X - 5221) * (at.X - 5221) + (at.Y - 3361) * (at.Y - 3361)) < 250;
        // Nothing checked: the list offers every pet but the map draws no dot (Stacy, 2026-11-17); every pet checked: all their dots.
        TrackerModel drawn = PetTrackerView.Build(source.Pets, source.Position, "en", petIds, null);
        bool dots = here.Dots.Count == 0 && drawn.Dots.Count > 0 && drawn.Dots.All(d => d.PixelX >= 0 && d.PixelX < 8192 && d.PixelY >= 0 && d.PixelY < 8192)
            && drawn.Dots.All(d => petIds.Contains(d.PetId))
            && here.Pets.All(p => p.SpawnCount == drawn.Dots.Count(d => d.PetId == p.PetId));
        bool deduped = drawn.Dots.GroupBy(d => d.PetId).All(g =>
        {
            var list = g.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    double dx = list[i].PixelX - list[j].PixelX, dy = list[i].PixelY - list[j].PixelY;
                    if (dx * dx + dy * dy < 25)
                    {
                        return false;
                    }
                }
            }

            return true;
        });
        // Sorted like the Pets window (souls left), every pet below level 3: a pet's dots stay until it is done
        // (Stacy, 2026-10-17), not only while it is in the phase.
        var rows = PetsView.Build(source.Pets, "en", noPins, null, null, phase: 3).Rows;
        var order = rows.Select(r => r.PetId).Where(petIds.Contains).ToList();
        bool sorted = here.Pets.Count > 0 && here.Pets.Select(p => p.PetId).SequenceEqual(order);
        // A needed pet whose monsters live only on Eltnen is never drawn on Verteron.
        var tableA = Aion2PetZones.SpawnsOn("World/World_L/World_L_A");
        var tableB = Aion2PetZones.SpawnsOn("World/World_L/World_L_B");
        int eltnenOnly = rows.Select(r => r.PetId).FirstOrDefault(id => Aion2PetCatalog.MonstersOf(id).Any(tableB.ContainsKey)
            && !Aion2PetCatalog.MonstersOf(id).Any(tableA.ContainsKey));
        // (listed or not: the game names it for Verteron, but it is never drawn there without a point of its own)
        bool otherMap = eltnenOnly != 0 && here.Dots.All(d => d.PetId != eltnenOnly);

        PetZone owllau = Aion2PetZones.All.First(z => z.Key == "World_L_A"); // the whole of Verteron: one zone per map since 2026-11-14
        // Without pins the zone shows its pets still below level 3 (past phase 1 or not); pin 1034 (Aullaeu) and 1117
        // (Forest of Exiles), only 1034 is listed.
        TrackerModel farmAll = PetTrackerView.Build(source.Pets, source.Position, "en", noPins, owllau.Key);
        TrackerModel farm = PetTrackerView.Build(source.Pets, source.Position, "en", new HashSet<int> { 1034, 1117 }, owllau.Key);
        bool farmed = farm.Map?.Key == "World_L_A" && farm.ZoneName == owllau.NameIn("en") && farm.Pets.Count is 1 or 2 && farm.Pets.All(p => p.PetId is 1034 or 1117) && farm.Pets.Any(p => p.PetId == 1034)
            && farm.Dots.Count > 0 && farm.Dots.All(d => d.PetId is 1034 or 1117) && farm.Player is not null
            && farmAll.Map?.Key == "World_L_A" && farmAll.ZoneName == owllau.NameIn("en") && farmAll.Pets.Count > 0
            && farmAll.Pets.All(p => owllau.Pets.Contains(p.PetId) && rows.Any(r => r.PetId == p.PetId));
        // A Verteron zone that does have needed pets: all of them listed (even one without a point), only theirs drawn.
        PetZone? busy = Aion2PetZones.All.FirstOrDefault(z => Aion2WorldMaps.Get(z.Map)?.Key == "World_L_A" && rows.Any(r => z.Pets.Contains(r.PetId)));
        TrackerModel busyFarm = busy is null ? here : PetTrackerView.Build(source.Pets, source.Position, "en", noPins, busy.Key);
        int busyCount = busy is null ? -1 : rows.Count(r => busy.Pets.Contains(r.PetId));
        bool busyOk = busy is not null && busyCount > 0 && busyFarm.Pets.Count == busyCount
            && busyFarm.Pets.All(p => busy.Pets.Contains(p.PetId)) && busyFarm.Dots.Count == 0; // nothing checked: no dot
        // An Abyss zone chosen from Verteron: the lower Abyss map, without the player's arrow (he is on another map).
        string abyss = Aion2PetZones.All.First(z => z.Map == "Abyss_Reshanta_A").Key;
        TrackerModel abyssFarm = PetTrackerView.Build(source.Pets, source.Position, "en", noPins, abyss);
        bool abyssFallback = abyssFarm.Map?.Key == "Abyss_Reshanta_A" && abyssFarm.Player is null;

        // A click on a line of the list panel checks its pet (PetChoices.Toggled on the pins): the list and the map then
        // show only the checked pets, a second click unchecks it, none checked = every pet in the list again, no dot on the map (Stacy, 2026-10-17, 2026-11-17).
        bool checkedOk = false;
        if (here.Pets.Count >= 2)
        {
            int first = here.Pets[0].PetId, second = here.Pets[1].PetId;
            HashSet<int> one = PetChoices.Toggled(noPins, first);
            TrackerModel onlyOne = PetTrackerView.Build(source.Pets, source.Position, "en", one, null);
            HashSet<int> two = PetChoices.Toggled(one, second);
            TrackerModel onlyTwo = PetTrackerView.Build(source.Pets, source.Position, "en", two, null);
            HashSet<int> back = PetChoices.Toggled(two, first);
            TrackerModel backToOne = PetTrackerView.Build(source.Pets, source.Position, "en", back, null);
            TrackerModel none = PetTrackerView.Build(source.Pets, source.Position, "en", PetChoices.Toggled(back, second), null);
            checkedOk = !here.Filtered
                && onlyOne.Filtered && onlyOne.Pets.Select(p => p.PetId).SequenceEqual(new[] { first }) && onlyOne.Dots.Count > 0 && onlyOne.Dots.All(d => d.PetId == first)
                && onlyTwo.Filtered && onlyTwo.Pets.Select(p => p.PetId).ToHashSet().SetEquals(new[] { first, second }) && onlyTwo.Dots.All(d => d.PetId == first || d.PetId == second)
                && backToOne.Filtered && backToOne.Pets.Select(p => p.PetId).SequenceEqual(new[] { second }) && backToOne.Dots.All(d => d.PetId == second)
                && !none.Filtered && none.Pets.Count == here.Pets.Count && none.Dots.Count == here.Dots.Count;
            Console.WriteLine($"  -> list check: {first} alone {onlyOne.Pets.Count} pet/{onlyOne.Dots.Count} dots, +{second} {onlyTwo.Pets.Count} pets, {first} unchecked {backToOne.Pets.Count} pet, none checked {none.Pets.Count}/{here.Pets.Count} pets: {checkedOk}");
        }

        var unknown = new Aion2PlayerPosition();
        unknown.NoteZone(1010, null, null, DateTime.UtcNow);
        TrackerModel noPlace = PetTrackerView.Build(source.Pets, unknown, "en", noPins, null);
        bool noPosition = noPlace.Map?.Key == "World_L_A" && noPlace.Player is null && noPlace.Dots.Count == here.Dots.Count;

        source.Position.NoteZone(600001, null, null, DateTime.UtcNow);
        TrackerModel dungeon = PetTrackerView.Build(source.Pets, source.Position, "en", noPins, null);
        bool noMap = dungeon.Map is null && dungeon.Dots.Count == 0 && dungeon.Player is null && !dungeon.ZoneUnknown;

        // No zone known at all (no zone frame, none remembered): "zone not known yet", not "no map for this zone".
        TrackerModel noZone = PetTrackerView.Build(source.Pets, new Aion2PlayerPosition(), "en", noPins, null);
        bool zoneUnknown = noZone.Map is null && noZone.ZoneUnknown && noZone.Dots.Count == 0;

        // The last zone is kept per character beside its pets: a meter started in the middle of a session (no zone
        // frame before the next teleport) shows Verteron at once; a zone frame replaces it and is saved in turn.
        string zoneFolder = Path.Combine(Path.GetTempPath(), "aiondps-pets-" + Guid.NewGuid().ToString("N"));
        bool remembered;
        try
        {
            Aion2PlayerPosition.SaveZone(Aion2PetCollection.ZonePathFor(zoneFolder, "Aahz"), 1010);
            using var midSession = new Aion2PacketCombatSource(Aion2Protocol.Load(), ownCharacterName: "Aahz", petsFolder: zoneFolder);
            byte[] loginWire = WireFrame(PetLoginList);
            midSession.Ingest(Segment(100, loginWire));
            TrackerModel restored = PetTrackerView.Build(midSession.Pets, midSession.Position, "en", noPins, null);
            bool restoredOk = midSession.Position.ZoneId == 1010 && !midSession.Position.ZoneFromFrame && restored.Map?.Key == "World_L_A"
                && !restored.ZoneUnknown && restored.Player is null && restored.Dots.Count == here.Dots.Count;
            // A soul frame settles the login list (a zone is not saved while a fresh list may still be an alt's).
            byte[] soulWire = WireFrame("0D90015D04000002000000");
            midSession.Ingest(Segment(100 + (uint)loginWire.Length, soulWire));
            midSession.Position.NoteZone(600001, null, null, DateTime.UtcNow);
            midSession.Position.RestoreZone(1010); // a late restore never undoes a zone frame
            midSession.Poll(false);
            bool replaced = midSession.Position.ZoneId == 600001 && midSession.Position.Map is null
                && Aion2PlayerPosition.LoadZone(Aion2PetCollection.ZonePathFor(zoneFolder, "Aahz")) == 600001;
            using var other = new Aion2PacketCombatSource(Aion2Protocol.Load(), ownCharacterName: "Nobody", petsFolder: zoneFolder);
            bool none = other.Position.ZoneId == 0;
            File.WriteAllText(Aion2PetCollection.ZonePathFor(zoneFolder, "Broken"), "{not json");
            using var broken = new Aion2PacketCombatSource(Aion2Protocol.Load(), ownCharacterName: "Broken", petsFolder: zoneFolder);
            remembered = restoredOk && replaced && none && broken.Position.ZoneId == 0;
            Console.WriteLine($"  -> last zone 1010 restored with the character before any zone frame: {restoredOk}; a zone frame replaces it and is saved: {replaced}; none saved: {none}; broken file ignored: {broken.Position.ZoneId == 0}");
        }
        finally
        {
            try { Directory.Delete(zoneFolder, recursive: true); } catch (IOException) { }
        }

        Console.WriteLine($"  -> Drana: map {map}, player {here.Player?.X:F0},{here.Player?.Y:F0} near (5221, 3361) {player}, {here.Dots.Count} dots of {here.Pets.Count} pets {dots}, 5 px apart {deduped}, sorted {sorted}");
        Console.WriteLine($"  -> Eltnen-only pet {eltnenOnly} not on Verteron {otherMap}; Aullaeu Village {farm.Pets.Count} pets {farmed}; {busy?.Key} {busyFarm.Pets.Count}/{busyCount} pets {busyOk}; Abyss map {abyssFallback}; no place {noPosition}; zone 600001 no map {noMap}; no zone yet {zoneUnknown}");
        return map && player && dots && deduped && sorted && otherMap && farmed && busyOk && abyssFallback && noPosition && noMap && zoneUnknown && remembered && checkedOk;
    }
}
