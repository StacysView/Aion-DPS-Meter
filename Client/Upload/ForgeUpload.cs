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
/// another player's numbers, never the chat. Nothing goes to aiondps.com (Skeeve's site): <see cref="UploadClient"/> stays switched off.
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

    public sealed record Payload(string Version, string Install, Character Character, Fight Fight);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The upload of a filed fight, or null when it is not the local player's boss fight: no own damage, too short, or the target the
    /// player hit most is not a boss (<paramref name="isBoss"/>, asked with the fight's own ids while they are still live).</summary>
    public static Payload? Build(FightDetail fight, string characterName, int serverId, string install, string version, Func<int, bool> isBoss)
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
            new Fight(id, boss, 0, startMs, (long)fight.Summary.Duration.TotalMilliseconds, damage, Math.Max(1, friends.Count), damage / (double)groupDamage, skills));
    }

    public static string ToJson(Payload payload) => JsonSerializer.Serialize(payload, Json);

    /// <summary>Sends the fight; the site's answer (or the error) as text, for the status line. Never throws.</summary>
    public static async Task<(bool Ok, string Message)> SendAsync(Payload payload)
    {
        try
        {
            // a client per send: a few fights an hour, and no HttpClient field anywhere in the meter (see SelfCheck)
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var content = new StringContent(ToJson(payload), Encoding.UTF8, "application/json");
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
