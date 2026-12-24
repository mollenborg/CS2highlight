namespace CS2highlight;

// The rules are translated from Demo Dojo (analyse/highlights/plays.py and docs/05_plays.md), MIT License,
// Copyright (c) 2026 Demo Dojo. See THIRD-PARTY-NOTICES.txt.

/// <summary>Fails: the focus player's own mishaps. Each clip ends with his (or his teammate's) misfortune.</summary>
public static partial class HighlightFinder
{
    /// <summary>A flash counts when the blinded player is killed or hit while blind, or at most this long after.</summary>
    private const double AfterBlindSeconds = 1;
    /// <summary>A blinded teammate who survives must have lost at least this much HP.</summary>
    private const int FlashMinHp = 20;
    private const int FallMinHp = 20;
    /// <summary>A knife attack: swinging within this distance of an enemy, and dead within this many seconds.</summary>
    private const float KnifeDistance = 150;
    private const double KnifeSeconds = 5;

    private static IEnumerable<Highlight> FindFails(DemoData data, int roundIndex, RoundInfo round,
        List<KillRecord> roundKills, PlayerStats player, HighlightOptions o, int lead, int tail)
    {
        var fails = new List<Highlight>();
        var key = player.Key;

        // His own death (once per round), with every reason it is funny
        if (roundKills.FirstOrDefault(k => k.VictimKey == key) is { } death && !LeftTheMatch(data, key, death.Tick))
        {
            var tags = new List<string>();
            var details = new List<string>();
            var byEnemy = death.AttackerKey != null && !death.IsTeamKill;
            if (o.FailOwnDeath && death.AttackerKey == null) tags.Add(OwnDeathTag(death.Weapon));
            if (o.FailSelfFlash && byEnemy && OwnFlash(data, roundIndex, death))
                tags.Add("flashes himself and dies 😂");
            var start = death.Tick;
            if (o.FailKnife && byEnemy && FailedKnife(data, roundKills, round, death) is { } attack)
            {
                tags.Add($"failed knife on {NameOf(data, attack.Enemy)} 😂");
                start = attack.Tick;
            }
            if (o.FailKnifed && byEnemy && KindOf(death.Weapon) == DamageKind.Knife)
                tags.Add($"KNIFED by {NameOf(data, death.AttackerKey)} 😬");

            if (tags.Count > 0)
            {
                if (byEnemy) details.Add($"killed by {NameOf(data, death.AttackerKey)} ({Describe(death)})");
                var h = New(player, round, start - lead, death.Tick + tail);
                h.Tags.AddRange(tags);
                h.Details.AddRange(details);
                h.OwnDeath = new KeyMoment(death.Tick, key, byEnemy ? death.AttackerKey : null);
                h.FocusPos = death.VictimPos;
                h.OtherPos = byEnemy ? death.AttackerPos : null;
                fails.Add(h);
            }
        }

        if (o.FailFall)
            foreach (var hit in data.Hits.Where(x => x.RoundIndex == roundIndex && x.VictimKey == key && x.AttackerKey == null &&
                                                     (x.Weapon is "" or "world" or "worldspawn") &&
                                                     x.Damage >= FallMinHp && x.HealthAfter > 0))
            {
                var h = New(player, round, hit.Tick - lead, hit.Tick + tail);
                h.Tags.Add($"falls and loses {hit.Damage} HP");
                h.FocusPos = data.Tracks.At(key, hit.Tick)?.Feet;
                fails.Add(h);
            }

        if (o.FailTeamFlash)
            fails.AddRange(TeamFlashes(data, roundIndex, round, roundKills, player, lead, tail));
        return fails;
    }

    private static string NameOf(DemoData data, string? key) => PlayerOrNull(data, key)?.Name ?? "?";

    /// <summary>A player who leaves also "dies" in the demo.</summary>
    private static bool LeftTheMatch(DemoData data, string key, int tick) =>
        data.Disconnects.Any(d => d.PlayerKey == key && Math.Abs(d.Tick - tick) <= 2 * DemoAnalyzer.TickRate);

    private static string OwnDeathTag(string weapon) => weapon.ToLowerInvariant() switch
    {
        var w when w.Contains("c4") => "killed by the bomb 💀",
        "inferno" or "molotov" or "incgrenade" => "killed by his own molotov 😂",
        "hegrenade" or "flashbang" or "smokegrenade" or "decoy" => "killed by his own grenade 😂",
        "" or "world" or "worldspawn" => "falls to his death 😂",
        _ => "kills himself 😂"
    };

    /// <summary>Was he blind (or just had been) from his own flashbang when he was killed?</summary>
    private static bool OwnFlash(DemoData data, int roundIndex, KillRecord death) =>
        data.Blinds.Any(b => b.RoundIndex == roundIndex && b.AttackerKey == death.VictimKey && b.VictimKey == death.VictimKey &&
                             Covers(b, death.Tick));

    private static bool Covers(BlindRecord b, int tick) =>
        tick >= b.Tick && tick <= b.Tick + (b.Seconds + AfterBlindSeconds) * DemoAnalyzer.TickRate;

    /// <summary>
    /// He swung the knife close to an enemy he did not kill, and died within a few seconds: the first such swing.
    /// </summary>
    private static (int Tick, string Enemy)? FailedKnife(DemoData data, List<KillRecord> roundKills, RoundInfo round, KillRecord death)
    {
        var me = death.VictimKey;
        var from = death.Tick - (int)(KnifeSeconds * DemoAnalyzer.TickRate);
        foreach (var swing in data.Shots.Where(s => s.PlayerKey == me && s.Tick >= from && s.Tick <= death.Tick &&
                                                    CutPlanner.IsKnife(s.Weapon)))
        {
            if (data.Tracks.At(me, swing.Tick) is not { } mine) continue;
            foreach (var (enemy, team) in round.Roster)
            {
                if (team == Team.None || team == death.VictimTeam) continue;
                if (data.Tracks.At(enemy, swing.Tick) is not { Alive: true } his) continue;
                if ((his.Feet - mine.Feet).Length > KnifeDistance) continue;
                if (roundKills.Any(k => k.AttackerKey == me && k.VictimKey == enemy && k.Tick <= death.Tick)) continue;
                return (swing.Tick, enemy);
            }
        }
        return null;
    }

    /// <summary>One clip per flashbang that blinded teammates who were then killed or badly hurt by an enemy.</summary>
    private static IEnumerable<Highlight> TeamFlashes(DemoData data, int roundIndex, RoundInfo round, List<KillRecord> roundKills,
        PlayerStats player, int lead, int tail)
    {
        var flashes = data.Blinds
            .Where(b => b.RoundIndex == roundIndex && b.AttackerKey == player.Key && b.VictimKey != player.Key && b.Teammate)
            .GroupBy(b => b.Tick);
        foreach (var flash in flashes)
        {
            var killed = new List<(BlindRecord Blind, KillRecord Kill)>();
            var hurt = new List<(BlindRecord Blind, List<HitRecord> Hits)>();
            foreach (var b in flash)
            {
                var kill = roundKills.FirstOrDefault(k => k.VictimKey == b.VictimKey && k.AttackerKey != null && !k.IsTeamKill && Covers(b, k.Tick));
                if (kill != null)
                {
                    killed.Add((b, kill));
                    continue;
                }
                var hits = data.Hits.Where(x => x.RoundIndex == roundIndex && x.VictimKey == b.VictimKey && x.AttackerKey != null &&
                                                !x.Teammate && Covers(b, x.Tick) && KindOf(x.Weapon) == DamageKind.Shot).ToList();
                if (hits.Sum(x => x.Damage) >= FlashMinHp) hurt.Add((b, hits));
            }
            if (killed.Count + hurt.Count == 0) continue;

            // The clip is about the teammate it went worst for: the last one killed, else the one hurt most
            var (mate, enemy, end) = killed.Count > 0
                ? (killed.MaxBy(x => x.Kill.Tick).Blind.VictimKey, killed.MaxBy(x => x.Kill.Tick).Kill.AttackerKey!, killed.Max(x => x.Kill.Tick))
                : hurt.MaxBy(x => x.Hits.Sum(y => y.Damage)) is var worst
                    ? (worst.Blind.VictimKey, worst.Hits[0].AttackerKey!, worst.Hits[^1].Tick)
                    : default;

            // The flash itself: from when it was thrown, if that is known
            var thrown = data.GrenadeThrows.LastOrDefault(g => g.ThrowerKey == player.Key && g.Weapon == "flashbang" &&
                                                               g.RoundIndex == roundIndex && g.Tick <= flash.Key &&
                                                               flash.Key - g.Tick <= 5 * DemoAnalyzer.TickRate);
            var h = New(player, round, Math.Max((thrown?.Tick ?? flash.Key) - lead, flash.Key - 8 * DemoAnalyzer.TickRate), end + tail);
            var names = string.Join(", ", killed.Select(x => NameOf(data, x.Blind.VictimKey) + " 💀")
                .Concat(hurt.Select(x => NameOf(data, x.Blind.VictimKey))));
            h.Tags.Add($"TEAM FLASH on {names} 😬");
            h.Details.AddRange(killed.Select(x => $"{NameOf(data, x.Blind.VictimKey)} killed by {NameOf(data, x.Kill.AttackerKey)}"));
            h.Details.AddRange(hurt.Select(x => $"{NameOf(data, x.Blind.VictimKey)} −{x.Hits.Sum(y => y.Damage)} HP"));
            h.VictimEntityIndex = round.EntityIndex.GetValueOrDefault(mate);
            h.VictimName = NameOf(data, mate);
            h.FocusPos = data.Tracks.At(mate, end)?.Feet;
            h.OtherPos = data.Tracks.At(enemy, end)?.Feet;

            // The thrower, the mate's eyes from just before he is blinded, and then his end from outside
            h.Eyes.Add((h.StartTick, player.Key));
            h.Eyes.Add((flash.Key - DemoAnalyzer.TickRate / 2, mate));
            h.OwnDeath = new KeyMoment(end, mate, enemy);
            yield return h;
        }
    }
}
