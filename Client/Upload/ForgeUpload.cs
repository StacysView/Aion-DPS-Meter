using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AionDPS.Combat;
using AionDPS.History;

namespace AionDPS.Upload;

/// <summary>
/// The local player's boss fights sent to Aion 2 Forge (Stacy's site, aion2-forge.stacysview.workers.dev; Stacy, 2026-11-28: "automatically").
/// Only the player's own damage: per skill, hits, damage, crits, perfect, double and parried hits, plus the share of the group's damage - never
/// another player's numbers, never the chat. With it the player's own Genus Insight boards (<see cref="Genus"/>) and stat table, a short list of ids (<see cref="StatIds"/>), from the game's whole table when there is one (<see cref="SheetBasis"/>). Nothing goes to aiondps.com (Skeeve's site): <see cref="UploadClient"/> stays switched off.
/// The site links a character to the first install that sends for it (<see cref="MeterSettings.ForgeInstallKey"/>), so no one else can post as them.
/// </summary>
public static class ForgeUpload
{
    public const string Endpoint = "https://aion2-forge.stacysview.workers.dev/api/meter/combat";

    /// <summary>A fight shorter than this is no boss fight worth keeping (the site refuses under 10 s).</summary>
    public static readonly TimeSpan MinDuration = TimeSpan.FromSeconds(15);

    public sealed record Skill(int Id, string Name, int Hits, long Damage, int Crits, int Perfect, int Double, int Parry, long Max);

    public sealed record Fight(string Id, string Boss, int BossId, long Start, long DurationMs, long Damage, int PartySize, double PartyShare, IReadOnlyList<Skill> Skills);

    public sealed record Character(string Name, int ServerId);

    /// <summary>The stats the game's own stat window shows, put together the way it does (see <see cref="Totals(IReadOnlyDictionary{int, int})"/>).</summary>
    public sealed record StatTotals(int Crit, int CritResist, int Accuracy, int AccuracyPve, int Attack, int Defense = 0, int Evasion = 0, int Hp = 0);

    /// <summary>Where the stats come from: <see cref="SheetBasis"/> = the game's whole table (frame 0x4936, login / zone change / attribute change: what the stat
    /// window shows, without the fight's buffs); <see cref="LiveBasis"/> = the live table at the fight (the 0x4A36 updates, buffs of the moment included,
    /// and without accuracy 318 and crit resist + 430 when the meter started in the middle of a zone).</summary>
    public const string SheetBasis = "sheet", LiveBasis = "live";

    /// <summary>The local player's stat table: only the ids of <see cref="StatIds"/>, percentages in hundredths as the frame sends them; <paramref name="Basis"/> see <see cref="SheetBasis"/>.</summary>
    public sealed record Stats(long At, IReadOnlyDictionary<int, int> Raw, StatTotals Totals, string Basis = LiveBasis);

    /// <summary>One rolled Genus line: preset page 1..3, slot 0..8, stat id, value as the game sends it (percent stats in hundredths), grade 1..5
    /// (white, green, blue, gold, orange; 0 unknown). <paramref name="Locked"/> stays null: the frame's lock flag is not known (left out of the JSON).</summary>
    public sealed record GenusLine(int Page, int Slot, int Stat, long Value, int Grade, bool? Locked = null);

    /// <summary>One Genus Insight board: id 2 Cognia .. 6 Specia, its key, level 1..10, progress and the lines of its three pages.</summary>
    public sealed record GenusBoard(int Id, string Key, int Level, long Progress, IReadOnlyList<GenusLine> Lines);

    /// <summary>The local player's Genus Insight (Stacy, 2026-11-29: "Genus Insight" on the forge): the five boards of the login frame.</summary>
    public sealed record Genus(IReadOnlyList<GenusBoard> Boards);

    /// <summary>One skill the player has learned (active, passive or stigma), with the level the game counts (gear and arcana bonuses included).</summary>
    public sealed record SkillLevel(int Id, int Level);

    public sealed record Payload(string Version, string Install, Character Character, Fight? Fight, Stats? Stats = null, Genus? Genus = null,
        IReadOnlyList<SkillLevel>? Learned = null, PowerReport? Power = null, Pantheon? Pantheon = null);

    /// <summary>The own Pantheon pieces by the game's numbers, for the page "CP gains" of the site (what to replace with what; Stacy, 2026-12-26).</summary>
    public sealed record Pantheon(IReadOnlyList<int> Owned, IReadOnlyList<int> Placed);

    public static Pantheon? PantheonOf(Aion2.Aion2Pantheon.State? state) => state is { Owned.Count: > 0 } ? new Pantheon(state.Owned, state.Placed) : null;

    /// <summary>One change of the own combat power and what moved at the same moment (<see cref="Aion2.Aion2PowerLog.Change"/>): ids to [before, after].</summary>
    public sealed record PowerChange(long At, long From, long To, IReadOnlyDictionary<int, int[]>? Stats, IReadOnlyDictionary<int, int[]>? Skills, int? Item, int[]? Line,
        IReadOnlyDictionary<int, int> Base, int[]? Source = null);

    /// <summary>The own power with the whole own stat table and skill levels of the same moment.</summary>
    public sealed record PowerSnapshot(long At, long Power, IReadOnlyDictionary<int, int> Stats, IReadOnlyDictionary<int, int>? Skills);

    public sealed record PowerReport(string Id, IReadOnlyList<PowerChange> Changes, PowerSnapshot? Snapshot);

    /// <summary>The changes of the own combat power for the site's price table (Stacy, 2026-12-25: his friends test pieces, "sent by itself"): own numbers only, no name
    /// but the character's, no chat. Only with the setting <see cref="MeterSettings.ForgePower"/> (on by default since 1.1.175) and never with <see cref="MeterSettings.ForgeUpload"/> off. Null when there is nothing to send.</summary>
    public static Payload? BuildPower(string install, string version, IReadOnlyList<Aion2.Aion2PowerLog.Change> changes, Aion2.Aion2PowerLog.Snapshot? snapshot)
    {
        string? name = changes.Count > 0 ? changes[0].Name : snapshot?.Name;
        int server = changes.Count > 0 ? changes[0].Server : snapshot?.Server ?? 0;
        if (string.IsNullOrWhiteSpace(name) || server <= 0)
        {
            return null;
        }

        static long Ms(DateTime at) => new DateTimeOffset(at.Kind == DateTimeKind.Utc ? at : at.ToUniversalTime()).ToUnixTimeMilliseconds();
        static IReadOnlyDictionary<int, T>? Some<T>(IReadOnlyDictionary<int, T> d) => d.Count == 0 ? null : new SortedDictionary<int, T>(d.ToDictionary(kv => kv.Key, kv => kv.Value));
        var list = changes.Select(c => new PowerChange(Ms(c.At), c.From, c.To, Some(c.Stats), Some(c.Skills), c.Item > 0 ? c.Item : null, c.Line, c.Base, c.Source)).ToList();
        var snap = snapshot is null ? null : new PowerSnapshot(Ms(snapshot.At), snapshot.Power, new SortedDictionary<int, int>(snapshot.Stats.ToDictionary(kv => kv.Key, kv => kv.Value)),
            snapshot.Skills is null ? null : new SortedDictionary<int, int>(snapshot.Skills.ToDictionary(kv => kv.Key, kv => kv.Value)));
        string seed = $"{name}|{server}|{string.Join(",", list.Select(c => $"{c.At}:{c.From}:{c.To}"))}|{snap?.At}|{snap?.Power}";
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..32].ToLowerInvariant();
        return new Payload(version, install, new Character(name, server), null, Power: new PowerReport(id, list, snap));
    }

    /// <summary>A sync without a fight (the "Send to Aion 2 Forge now" menu item, 1.1.100): the stat sheet and the Genus only, so they reach the site
    /// without waiting for a boss. Null when there is nothing to send. The site accepts a body without "fight" when stats or genus are there.</summary>
    public static Payload? BuildSync(string characterName, int serverId, string install, string version,
        StatSnapshot? stats, StatSnapshot? sheet, IReadOnlyList<Aion2.Aion2GenusBoard>? genus, IReadOnlyList<SkillLevel>? learned = null,
        Aion2.Aion2Pantheon.State? pantheon = null)
    {
        if (serverId <= 0 || string.IsNullOrWhiteSpace(characterName))
        {
            return null;
        }

        var s = StatsOf(sheet, SheetBasis) ?? StatsOf(stats, LiveBasis);
        var g = GenusOf(genus);
        return s is null && g is null ? null : new Payload(version, install, new Character(characterName, serverId), null, s, g, learned, Pantheon: PantheonOf(pantheon));
    }

    // no "stats": null for a player whose stat table has not come yet: the field is left out, as an older meter does
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// The stat ids sent with a fight (Stacy, 2026-11-29: "the exact stats of my character on the site, no more copy-paste"): the ones of the stat
    /// calculator (Skeeve's Combat/StatCalc.cs) and the parts of the game's totals (Skeeve's assets/aion2/stats/stat_sheet.json). Nothing else of the
    /// table leaves the PC. A "p" stat is in hundredths of a percent (1234 = 12.34 %), a mult is in hundredths of a percent too (game: x (1 + v / 10000)).
    /// </summary>
    public static readonly IReadOnlyList<int> StatIds = new[]
    {
        // attack: 317 attack, 19 additional attack, 31/33 max/min weapon attack, 425 attack + (mult)
        317, 19, 31, 33, 425,
        // amplifications (p): 32 weapon, 28 all, 379 PvE, 520 boss, 44 crit damage, 589 front, 102 back
        32, 28, 379, 520, 44, 589, 102,
        // flat PvE / boss attack, crit attack, front / back attack
        56, 50, 38, 587, 98,
        // perfect, double (p)
        442, 443,
        // crit: 128 crit, 429 crit mult; 591 / 100 front / back crit; 133 crit resist, 430 its mult
        128, 429, 591, 100, 133, 430,
        // accuracy: 104 + 318, 427 mult; 110 PvE accuracy; 284 penetration
        104, 318, 427, 110, 284,
        // defense 52 + 307 (426 mult), HP 193 (196 mult), evasion 116 + 312 (428 mult)
        52, 307, 426, 193, 196, 116, 312, 428,
        // MP 199 (197 mult), combat speed 282 (p), move speed 205 (p), multi-hit 146 (p) - the calculator shows the whole stat window (Stacy, 2026-11-30)
        199, 197, 282, 205, 146,
    };

    private static readonly HashSet<int> StatIdSet = new(StatIds);

    /// <summary>
    /// The totals of the game's stat window (stat_sheet.json, checked by Skeeve against a character's stat window on 2026-11-13): the parts added,
    /// times (1 + mult / 10000), rounded down (HP rounded up). Critique = 128 x (1 + 429); RES aux CRIT = 133 x (1 + 430); Precision = (104 + 318) x (1 + 427);
    /// Precision JcE = 110 as it is; ATQ = (317 + 19 + 31 / 2 + 33 / 2) x (1 + 425); DEF = (52 + 307) x (1 + 426); Esquive = (116 + 312) x (1 + 428);
    /// PV = 193 x (1 + 196). Checked on Boulenbouche's stat window (Stacy, 2026-11-29): HP 18 738 to the point from the fight's table; 318, 430, 116 and 312
    /// come only with the whole table (0x4936), see <see cref="SheetBasis"/>.
    /// </summary>
    public static StatTotals Totals(IReadOnlyDictionary<int, int> stats)
    {
        double V(int id) => stats.TryGetValue(id, out int v) ? v : 0;
        // + 1e-6: 1200 x 1.025 is 1229.9999... in doubles, and the game shows 1230
        int Total(double sum, int mult) => (int)Math.Clamp(Math.Floor(sum * (1 + V(mult) / 10000.0) + 1e-6), int.MinValue, int.MaxValue);
        return new StatTotals(
            Total(V(128), 429),
            Total(V(133), 430),
            Total(V(104) + V(318), 427),
            (int)V(110),
            Total(V(317) + V(19) + 0.5 * V(31) + 0.5 * V(33), 425),
            Total(V(52) + V(307), 426),
            Total(V(116) + V(312), 428),
            (int)Math.Clamp(Math.Ceiling(V(193) * (1 + V(196) / 10000.0) - 1e-6), int.MinValue, int.MaxValue));
    }

    /// <summary>The stats sent with a fight, or null without a stat table (or one without any of the ids).</summary>
    public static Stats? StatsOf(StatSnapshot? snapshot, string basis = LiveBasis)
    {
        if (snapshot is null)
        {
            return null;
        }

        var raw = new SortedDictionary<int, int>();
        foreach ((int id, int value) in snapshot.Values)
        {
            if (StatIdSet.Contains(id))
            {
                raw[id] = value;
            }
        }

        if (raw.Count == 0)
        {
            return null;
        }

        DateTime at = snapshot.At.Kind == DateTimeKind.Utc ? snapshot.At : snapshot.At.ToUniversalTime();
        return new Stats(new DateTimeOffset(at).ToUnixTimeMilliseconds(), raw, Totals(raw), basis);
    }

    /// <summary>The Genus sent with a fight, or null without boards (a meter started after the login).</summary>
    public static Genus? GenusOf(IReadOnlyList<Aion2.Aion2GenusBoard>? boards)
    {
        if (boards is null || boards.Count == 0)
        {
            return null;
        }

        return new Genus(boards.OrderBy(b => b.Id)
            .Select(b => new GenusBoard(b.Id, b.Key, b.Level, b.Progress,
                b.Lines.OrderBy(l => l.Page).ThenBy(l => l.Slot).Select(l => new GenusLine(l.Page, l.Slot, l.StatId, l.Value, l.Grade)).ToList()))
            .ToList());
    }

    /// <summary>The learned skills sent with a fight (Stacy, 2026-12-23: six stigmas in game, four on the site): NC's own page forgets stigmas and shows
    /// old levels, the game's login list has them all. Base skills of the character's class only (ids ending in 0000: no variant, no gathering or
    /// weapon entry of another range); null for the list restored from an earlier run, another class's list or a list too short to be one.</summary>
    public static IReadOnlyList<SkillLevel>? LearnedOf(IReadOnlyList<Aion2.Aion2SkillEntry>? skills, string? className, bool fromGame)
    {
        if (!fromGame || skills is null || className is null)
        {
            return null;
        }

        var own = skills.Where(s => s.SkillId % 10000 == 0 && s.Level > 0 && Aion2.Protocol.Aion2SkillNames.ClassOf(s.SkillId) == className)
            .GroupBy(s => s.SkillId)
            .Select(g => new SkillLevel(g.Key, g.Max(s => s.Level)))
            .OrderBy(s => s.Id)
            .Take(80)
            .ToList();
        return own.Count < 5 ? null : own;
    }

    /// <summary>The same for the local player of a directory.</summary>
    public static IReadOnlyList<SkillLevel>? LearnedOf(Aion2.Aion2EntityDirectory directory) =>
        LearnedOf(directory.LocalSkills, directory.LocalCharacter is { } me ? Aion2.Protocol.Aion2SkillNames.ClassFromCode(me.ClassCode) : null, directory.SkillListReceived);

    /// <summary>The upload of a filed fight, or null when it is not the local player's boss fight: no own damage, too short, or the target the
    /// player hit most is not a boss (<paramref name="isBoss"/>, asked with the fight's own ids while they are still live). <paramref name="sheet"/> is
    /// the local player's stat sheet (the game's whole table, without the fight's buffs) and goes when there is one; else <paramref name="stats"/>, the
    /// live table at the fight (only the ids of <see cref="StatIds"/> go).
    /// <paramref name="npcIdOf"/> gives the game's NPC id of the target (sent as bossId, and its French name from npc_names.json when the fight only
    /// knows the placeholder "0x000062C0": NameFor knows boss_npcs.json only, while IsBoss also takes big elites - Stacy, 2026-11-29).
    /// <paramref name="genus"/> is the local player's Genus Insight (<see cref="GenusOf"/>), left out when unknown; <paramref name="learned"/> the
    /// learned skills (<see cref="LearnedOf(Aion2.Aion2EntityDirectory)"/>), likewise.</summary>
    public static Payload? Build(FightDetail fight, string characterName, int serverId, string install, string version, Func<int, bool> isBoss,
        StatSnapshot? stats = null, StatSnapshot? sheet = null, Func<int, int?>? npcIdOf = null, IReadOnlyList<Aion2.Aion2GenusBoard>? genus = null,
        IReadOnlyList<SkillLevel>? learned = null)
    {
        if (serverId <= 0 || string.IsNullOrWhiteSpace(characterName) || fight.Summary.Duration < MinDuration)
        {
            return null;
        }

        string? selfName = fight.Summary.SelfName ?? fight.Participants.FirstOrDefault(p => p.IsSelf)?.Name;
        if (selfName is null)
        {
            return null;
        }

        var selfIds = fight.Names.Where(kv => kv.Value == selfName).Select(kv => kv.Key).ToHashSet();
        var own = fight.Events.Where(ev => !ev.IsHeal && selfIds.Contains(ev.SourceObjectId) && !selfIds.Contains(ev.TargetObjectId) && ev.Amount > 0).ToList();
        if (own.Count == 0)
        {
            return null;
        }

        int target = own.GroupBy(ev => ev.TargetObjectId).OrderByDescending(g => g.Sum(ev => ev.Amount)).First().Key;
        if (!isBoss(target))
        {
            return null;
        }

        string boss = fight.Names.TryGetValue(target, out string? n) && !string.IsNullOrWhiteSpace(n) ? n : fight.Summary.TargetName;
        int npcId = npcIdOf?.Invoke(target) ?? 0;
        if (IsPlaceholderName(boss) && npcId > 0 && Aion2.Protocol.Aion2Npcs.NameOf(npcId, "fr") is { Length: > 0 } npcName)
        {
            boss = npcName;
        }

        long damage = own.Sum(ev => ev.Amount);
        var friends = fight.Participants.Where(p => !p.IsEnemy).ToList();
        long groupDamage = Math.Max(damage, friends.Sum(p => p.Damage));
        var skills = own.GroupBy(ev => ev.SkillId)
            .Select(g =>
            {
                var hits = g.Where(ev => !ev.IsTick).ToList();
                return new Skill(g.Key, g.Select(ev => ev.Skill).FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? $"#{g.Key}",
                    hits.Count, g.Sum(ev => ev.Amount), hits.Count(ev => ev.IsCritical),
                    hits.Count(ev => ev.Kind.HasFlag(HitKind.Perfect)), hits.Count(ev => ev.Kind.HasFlag(HitKind.Double)),
                    hits.Count(ev => ev.Kind.HasFlag(HitKind.Parry)), g.Max(ev => ev.Amount));
            })
            .OrderByDescending(s => s.Damage)
            .Take(100)
            .ToList();

        DateTime start = fight.Summary.StartedAt.Kind == DateTimeKind.Utc ? fight.Summary.StartedAt : fight.Summary.StartedAt.ToUniversalTime();
        long startMs = new DateTimeOffset(start).ToUnixTimeMilliseconds();
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{characterName}|{serverId}|{startMs}|{boss}")))[..32].ToLowerInvariant();
        return new Payload(version, install, new Character(characterName, serverId),
            new Fight(id, boss, Math.Max(0, npcId), startMs, (long)fight.Summary.Duration.TotalMilliseconds, damage, Math.Max(1, friends.Count), damage / (double)groupDamage, skills),
            StatsOf(sheet, SheetBasis) ?? StatsOf(stats, LiveBasis), GenusOf(genus), learned);
    }

    /// <summary>No real name: empty, or the "0x0000ABCD" the window shows for an entity it cannot name.</summary>
    public static bool IsPlaceholderName(string? name) =>
        string.IsNullOrWhiteSpace(name) || System.Text.RegularExpressions.Regex.IsMatch(name.Trim(), "^0x[0-9A-Fa-f]{1,8}$");

    public static string ToJson(Payload payload) => JsonSerializer.Serialize(payload, Json);

    /// <summary>Sends the fight; the site's answer (or the error) as text, for the status line. Never throws.</summary>
    public static Task<(bool Ok, string Message)> SendAsync(Payload payload) => SendJsonAsync(ToJson(payload));

    /// <summary>The same for a message already written out (<see cref="ForgeOutbox"/>).</summary>
    public static async Task<(bool Ok, string Message)> SendJsonAsync(string json)
    {
        try
        {
            // a client per send: a few fights an hour, and no HttpClient field anywhere in the meter (see SelfCheck)
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var res = await http.PostAsync(Endpoint, content).ConfigureAwait(false);
            string body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            return (res.IsSuccessStatusCode, res.IsSuccessStatusCode ? "ok" : $"{(int)res.StatusCode} {body}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>A new install key: 32 random hex digits.</summary>
    public static string NewInstallKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}
