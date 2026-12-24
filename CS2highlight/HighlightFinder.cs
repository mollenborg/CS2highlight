namespace CS2highlight;

public sealed class HighlightOptions
{
    public bool MultiKills { get; set; } = true;
    public int MinMultiKill { get; set; } = 3;
    /// <summary>If two kills in a multikill are further apart than this, the clip is split.</summary>
    public double MaxMultiKillGapSeconds { get; set; } = 10;
    public bool Clutches { get; set; } = true;
    public int MinClutchEnemies { get; set; } = 2;
    public bool IncludeLostClutches { get; set; }
    public bool SpecialKills { get; set; } = true;
    public bool AwpHeadshot { get; set; }
    public bool AwpNoscope { get; set; } = true;
    /// <summary>AWP kills that are neither a headshot nor a noscope.</summary>
    public bool AwpOther { get; set; }
    public bool ScoutHeadshot { get; set; }
    public bool ScoutNoscope { get; set; } = true;
    public bool ScoutOther { get; set; }
    public bool LowHpKills { get; set; } = true;
    public int LowHpMax { get; set; } = 1;
    public bool TeamKills { get; set; }

    /// <summary>A focus player damaging teammates (any teammate, not only focus players).</summary>
    public bool TeamDamage { get; set; }
    public bool TeamDamageGrenades { get; set; } = true;
    public bool TeamDamageKnife { get; set; } = true;
    public bool TeamDamageShots { get; set; } = true;
    /// <summary>Minimum total HP taken from teammates within one clip.</summary>
    public int TeamDamageMinHp { get; set; } = 10;
    /// <summary>
    /// Grenade hits (HE / molotov kills, grenade team damage) as two clips: the thrower until just before the
    /// grenade goes off, then the victim from just after the throw.
    /// </summary>
    public bool DualGrenadeClips { get; set; }

    /// <summary>HE / molotov damage from a focus player – no kill needed – on enemies and/or teammates.</summary>
    public bool GrenadeDamage { get; set; }
    public bool GrenadeDamageEnemies { get; set; } = true;
    public bool GrenadeDamageTeammates { get; set; } = true;
    /// <summary>Minimum total HP one grenade must do (all victims together).</summary>
    public int GrenadeDamageMinHp { get; set; } = 30;

    /// <summary>Hits closer together than this end up in the same clip (fire burns in many small ticks).</summary>
    public double TeamDamageGapSeconds { get; set; } = 4;

    /// <summary>T focus: plant of a bomb that later explodes, and the explosion. CT focus: defuses.</summary>
    public bool BombPlants { get; set; } = true;
    public bool BombExplosions { get; set; } = true;
    public bool Defuses { get; set; } = true;
    /// <summary>A planter / defuser killed while planting / defusing. One focus team: only when that team denies;
    /// focus players on both teams: every denial.</summary>
    public bool PlantDenied { get; set; } = true;
    public bool DefuseDenied { get; set; } = true;

    // ---- Fails: the focus player's own mishaps ----
    /// <summary>Killed by his own grenade, a fall or the bomb.</summary>
    public bool FailOwnDeath { get; set; } = true;
    /// <summary>Blinds a teammate who is then killed or badly hurt.</summary>
    public bool FailTeamFlash { get; set; } = true;
    /// <summary>Blinds himself and is killed.</summary>
    public bool FailSelfFlash { get; set; } = true;
    /// <summary>Goes for a knife kill and dies instead.</summary>
    public bool FailKnife { get; set; } = true;
    /// <summary>Is killed with a knife.</summary>
    public bool FailKnifed { get; set; } = true;
    /// <summary>Loses at least 20 HP in a fall.</summary>
    public bool FailFall { get; set; }

    /// <summary>Several players from the same team dying close together in a short time, with a focus player involved.</summary>
    public bool Massacres { get; set; } = true;
    public int MassacreMinDeaths { get; set; } = 3;
    public double MassacreSeconds { get; set; } = 6;
    public float MassacreRadius { get; set; } = 800; // units (~20 m)
    public double LeadInSeconds { get; set; } = 5;
    public double TailSeconds { get; set; } = 3;
}

public static partial class HighlightFinder
{
    private static readonly string[] Snipers = ["awp", "ssg08", "scar20", "g3sg1"];
    private static readonly string[] Utility = ["flashbang", "smokegrenade", "decoy"];

    public static List<Highlight> Find(DemoData data, IReadOnlyCollection<string> playerKeys, HighlightOptions o)
    {
        var lead = (int)(o.LeadInSeconds * DemoAnalyzer.TickRate);
        var tail = (int)(o.TailSeconds * DemoAnalyzer.TickRate);
        var all = new List<Highlight>();

        var killsByRound = data.Kills.ToLookup(k => k.RoundIndex);
        var teamDamageByRound = data.TeamDamage.ToLookup(d => d.RoundIndex);
        var grenadeDamageByRound = data.GrenadeDamage.ToLookup(d => d.RoundIndex);
        var dualGroup = 0;

        for (var ri = 0; ri < data.Rounds.Count; ri++)
        {
            var round = data.Rounds[ri];
            var roundKills = killsByRound[ri].OrderBy(k => k.Tick).ToList();

            foreach (var key in playerKeys)
            {
                if (!data.Players.TryGetValue(key, out var player)) continue;
                var found = new List<Highlight>();

                var myKills = roundKills
                    .Where(k => k.AttackerKey == key && !k.IsTeamKill)
                    .ToList();

                if (o.MultiKills && myKills.Count >= o.MinMultiKill)
                {
                    var label = myKills.Count >= 5 ? "ACE" : $"{myKills.Count}K";
                    var maxGap = (int)(o.MaxMultiKillGapSeconds * DemoAnalyzer.TickRate);
                    var parts = SplitByGap(myKills, maxGap);

                    for (var pi = 0; pi < parts.Count; pi++)
                    {
                        var part = parts[pi];
                        var h = New(player, round, part[0].Tick - lead, part[^1].Tick + tail);
                        h.FocusPos = Focus(part[0]);
                        h.OtherPos = Other(part[0]);
                        SetVictim(h, part[0], round, data);
                        h.Tags.Add(parts.Count == 1 ? label : $"{label} ({pi + 1}/{parts.Count})");
                        h.Details.AddRange(part.Select(Describe));
                        found.Add(h);
                    }
                }

                if (o.Clutches && round.Roster.TryGetValue(key, out var myTeam))
                {
                    var clutch = FindClutch(roundKills, key, myTeam, o.MinClutchEnemies);
                    if (clutch is { } c)
                    {
                        var won = round.Winner == myTeam;
                        if (won || o.IncludeLostClutches)
                        {
                            var killsInClutch = myKills.Count(k => k.Tick >= c.tick);
                            var h = New(player, round, c.tick - lead, round.EndTick + 2 * DemoAnalyzer.TickRate);
                            var firstClutchKill = myKills.FirstOrDefault(k => k.Tick >= c.tick);
                            h.FocusPos = firstClutchKill != null ? Focus(firstClutchKill) : null;
                            h.OtherPos = firstClutchKill != null ? Other(firstClutchKill) : null;
                            if (firstClutchKill != null) SetVictim(h, firstClutchKill, round, data);
                            h.Tags.Add($"1v{c.enemies} clutch{(won ? "" : " (lost)")}");
                            h.Details.Add($"{killsInClutch} kills in the clutch");
                            found.Add(h);
                        }
                    }
                }

                var usedThrows = new HashSet<GrenadeThrow>();
                foreach (var k in myKills)
                {
                    var tags = SpecialTags(k, myKills, o);

                    // Dual clip for a grenade kill: thrower, then victim (one pair per grenade)
                    if (o.DualGrenadeClips && IsThrowHit(k.Weapon) &&
                        FindThrow(data, ri, key, k.Weapon, k.Tick) is { } thrown)
                    {
                        if (!usedThrows.Add(thrown)) continue;
                        if (tags.Count == 0) tags.Add(k.Weapon == "inferno" ? "molotov kill" : "grenade kill");
                        var hits = myKills.Where(x => x.Weapon == k.Weapon && x.Tick >= thrown.Tick &&
                                                      x.Tick - k.Tick <= 2 * DemoAnalyzer.TickRate).ToList();
                        found.AddRange(DualClips(data, round, player, thrown, k.VictimKey, k.VictimPos,
                            hits[0].Tick, hits[^1].Tick, killed: true, string.Join(" + ", tags),
                            hits.Select(Describe), lead, tail, ++dualGroup));
                        continue;
                    }
                    if (tags.Count == 0) continue;

                    var h = New(player, round, k.Tick - lead, k.Tick + tail);
                    h.FocusPos = Focus(k);
                    h.OtherPos = Other(k);
                    SetVictim(h, k, round, data);
                    h.PreferVictimView = k.Weapon.Equals("hegrenade", StringComparison.OrdinalIgnoreCase);
                    h.PreferChase = tags.Contains("knife");
                    h.Tags.AddRange(tags);
                    h.Details.Add(Describe(k));
                    found.Add(h);
                }

                // Only when both attacker and victim are focus players
                if (o.TeamKills)
                {
                    foreach (var k in roundKills.Where(k => k.AttackerKey == key && k.IsTeamKill
                                                            && playerKeys.Contains(k.VictimKey)))
                    {
                        var victim = data.Players.TryGetValue(k.VictimKey, out var v) ? v.Name : "?";
                        var h = New(player, round, k.Tick - lead, k.Tick + tail);
                        h.FocusPos = Focus(k);
                        h.OtherPos = Other(k);
                        SetVictim(h, k, round, data);
                        h.Tags.Add($"TEAMKILL on {victim}");
                        h.Details.Add(Describe(k));
                        found.Add(h);
                    }
                }

                if (o.TeamDamage)
                    found.AddRange(FindTeamDamage(data, ri, round, teamDamageByRound[ri], player, o, lead, tail,
                        ref dualGroup));

                if (o.GrenadeDamage)
                    found.AddRange(FindGrenadeDamage(data, ri, round, grenadeDamageByRound[ri], player, o, lead, tail,
                        usedThrows, ref dualGroup));

                // Fails have their own order of views, so they are not merged with the player's other clips
                all.AddRange(FindFails(data, ri, round, roundKills, player, o, lead, tail));

                // Dual clips are kept as they are (two parts with deliberately overlapping time)
                all.AddRange(Merge(found.Where(h => h.DualGroup == 0).ToList()));
                all.AddRange(found.Where(h => h.DualGroup != 0));
            }

            all.AddRange(FindBombHighlights(data, round, playerKeys, o));
            all.AddRange(FindDenials(data, ri, round, playerKeys, o, lead, tail));
            if (o.Massacres)
                all.AddRange(FindMassacres(data, round, roundKills, playerKeys, o, lead, tail));
        }

        foreach (var h in all)
        {
            h.StartTick = Math.Max(0, h.StartTick);
            if (h.Eyes.Count > 0) h.Eyes[0] = (h.StartTick, h.Eyes[0].PlayerKey);
        }

        // A dual clip's second part follows its first part directly
        var sorted = all.OrderBy(h => h.DualPart == 2 ? h.DualSortTick : h.StartTick).ThenBy(h => h.DualPart).ToList();
        MarkOverlaps(sorted);
        return sorted;
    }

    /// <summary>
    /// Marks clips whose time ranges overlap, so the user can see that the same footage
    /// may be recorded twice (e.g. a bomb explosion at the end of a clutch clip).
    /// </summary>
    private static void MarkOverlaps(List<Highlight> sorted)
    {
        var notes = sorted.ToDictionary(h => h, _ => new List<string>());
        for (var i = 0; i < sorted.Count; i++)
        {
            for (var j = i + 1; j < sorted.Count && sorted[j].StartTick < sorted[i].EndTick; j++)
            {
                var a = sorted[i];
                var b = sorted[j];
                var seconds = (Math.Min(a.EndTick, b.EndTick) - b.StartTick) / (double)DemoAnalyzer.TickRate;
                if (seconds < 0.5) continue; // just touching
                if (a.DualGroup != 0 && a.DualGroup == b.DualGroup) continue; // a dual clip overlaps on purpose
                notes[a].Add($"{b.PlayerName} – {string.Join(" + ", b.Tags)} ({seconds:0} s)");
                notes[b].Add($"{a.PlayerName} – {string.Join(" + ", a.Tags)} ({seconds:0} s)");
            }
        }

        foreach (var (h, list) in notes)
            h.OverlapNote = list.Count == 0 ? "" : "⚠ Overlaps: " + string.Join("; ", list);
    }

    /// <summary>
    /// Bomb highlights for one round. A focus player on T this round → the plant (if the bomb later
    /// explodes) and the explosion; a focus player on CT → the defuse.
    /// </summary>
    private static IEnumerable<Highlight> FindBombHighlights(DemoData data, RoundInfo round,
        IReadOnlyCollection<string> playerKeys, HighlightOptions o)
    {
        var teams = playerKeys.Select(k => round.Roster.TryGetValue(k, out var t) ? t : Team.None).ToHashSet();
        var tr = DemoAnalyzer.TickRate;
        var site = round.BombSite != '\0' ? $" ({round.BombSite})" : "";

        if (teams.Contains(Team.T) && round.ExplodeTick > 0)
        {
            // The planter is shown as the clip's player; fall back to a focus T player
            var player = PlayerOrNull(data, round.PlanterKey)
                         ?? playerKeys.Where(k => round.Roster.GetValueOrDefault(k) == Team.T)
                             .Select(k => PlayerOrNull(data, k)).FirstOrDefault(p => p != null);
            if (player != null)
            {
                if (o.BombPlants && round.BombPlantTick > 0)
                {
                    var start = (round.PlantStartTick > 0 ? round.PlantStartTick : round.BombPlantTick - 4 * tr) - 2 * tr;
                    var h = New(player, round, start, round.BombPlantTick + 2 * tr);
                    h.Tags.Add($"bomb plant{site}");
                    h.Details.Add("bomb explodes later");
                    h.FocusPos = round.BombPos;
                    yield return h;
                }

                if (o.BombExplosions)
                {
                    var h = New(player, round, round.ExplodeTick - 3 * tr, round.ExplodeTick + 4 * tr);
                    h.Tags.Add($"BOMB EXPLODES{site}");
                    h.FocusPos = round.BombPos;
                    h.SiteCameraKind = CameraKind.BombSite;
                    h.Site = round.BombSite;
                    h.SiteTarget = round.BombPos;
                    yield return h;
                }
            }
        }

        if (o.Defuses && teams.Contains(Team.CT) && round.DefusedTick > 0 &&
            PlayerOrNull(data, round.DefuserKey) is { } defuser)
        {
            var start = (round.DefuseStartTick > 0 ? round.DefuseStartTick : round.DefusedTick - 5 * tr) - 2 * tr;
            var h = New(defuser, round, start, round.DefusedTick + 3 * tr);
            h.Tags.Add($"DEFUSE{site}");
            h.FocusPos = round.BombPos;
            h.SiteCameraKind = CameraKind.DefuseSite;
            h.Site = round.BombSite;
            h.SiteTarget = round.BombPos;
            yield return h;
        }
    }

    /// <summary>
    /// Plant / defuse denied: the planter or defuser killed while doing it. With focus players on one team only the
    /// denials made by that team count (an enemy plant/defuse stopped); with focus players on both teams, all of them.
    /// The clip follows the denier when he is a focus player, else the planter/defuser if he is, else the denier.
    /// </summary>
    private static IEnumerable<Highlight> FindDenials(DemoData data, int roundIndex, RoundInfo round,
        IReadOnlyCollection<string> playerKeys, HighlightOptions o, int lead, int tail)
    {
        if (!o.PlantDenied && !o.DefuseDenied) yield break;
        var teams = playerKeys.Select(k => round.Roster.TryGetValue(k, out var t) ? t : Team.None)
            .Where(t => t != Team.None).ToHashSet();
        if (teams.Count == 0) yield break;
        var mixed = teams.Count > 1;
        var tr = DemoAnalyzer.TickRate;

        foreach (var a in data.BombAttempts.Where(a => a.RoundIndex == roundIndex && a.Denied && a.DeniedByKey != null))
        {
            if (a.IsDefuse ? !o.DefuseDenied : !o.PlantDenied) continue;
            var denierTeam = a.PlayerTeam == Team.T ? Team.CT : Team.T;
            if (!mixed && !teams.Contains(denierTeam)) continue;

            var denier = PlayerOrNull(data, a.DeniedByKey);
            var actor = PlayerOrNull(data, a.PlayerKey);
            var followDenier = playerKeys.Contains(a.DeniedByKey!) || !playerKeys.Contains(a.PlayerKey);
            var player = followDenier ? denier ?? actor : actor ?? denier;
            if (player == null) continue;

            // From just before the attempt (or the usual lead-in, if that is earlier) until after the kill
            var h = New(player, round, Math.Min(a.Tick - tr, a.DeniedTick - lead), a.DeniedTick + tail);
            if (followDenier && player == denier)
            {
                h.FocusPos = a.DenierPos ?? a.Pos;
                h.OtherPos = a.Pos;
                h.VictimEntityIndex = round.EntityIndex.GetValueOrDefault(a.PlayerKey);
                h.VictimName = actor?.Name ?? "";
                h.VictimPos = a.Pos;
                h.KillerPos = a.DenierPos;
            }
            else
            {
                // Following the planter/defuser who gets killed: look at him, with the denier as the other point
                h.FocusPos = a.Pos;
                h.OtherPos = a.DenierPos;
            }

            var actorName = actor?.Name ?? "?";
            var denierName = denier?.Name ?? "?";
            if (a.IsDefuse)
            {
                var site = round.BombSite != '\0' ? $" ({round.BombSite})" : "";
                var left = (a.Tick + (a.HasKit ? 5 : 10) * tr - a.DeniedTick) / (double)tr;
                h.Tags.Add($"DEFUSE DENIED{site}");
                h.Details.Add($"{actorName} killed while defusing by {denierName} ({a.Weapon})");
                h.Details.Add($"{Math.Max(0, left):0.0} s from done{(a.HasKit ? ", with kit" : "")}");
            }
            else
            {
                var left = (a.Tick + 3.2 * tr - a.DeniedTick) / tr;
                h.Tags.Add("PLANT DENIED");
                h.Details.Add($"{actorName} killed while planting by {denierName} ({a.Weapon})");
                h.Details.Add($"{Math.Max(0, left):0.0} s from planted");
            }
            yield return h;
        }
    }

    /// <summary>
    /// Several players from the <b>same team</b> dying close together: deaths of that team that follow each other
    /// within <see cref="HighlightOptions.MassacreSeconds"/> and lie within <see cref="HighlightOptions.MassacreRadius"/>
    /// of the group's centre. Shown when a focus player is involved (as killer or victim); the clip follows the
    /// player with most kills in the group.
    /// </summary>
    private static IEnumerable<Highlight> FindMassacres(DemoData data, RoundInfo round, List<KillRecord> roundKills,
        IReadOnlyCollection<string> playerKeys, HighlightOptions o, int lead, int tail)
    {
        var kills = roundKills.Where(k => k.VictimPos != null).ToList();
        var used = new bool[kills.Count];
        var window = (int)(o.MassacreSeconds * DemoAnalyzer.TickRate);
        var r2 = o.MassacreRadius * o.MassacreRadius;

        for (var i = 0; i < kills.Count; i++)
        {
            if (used[i]) continue;
            if (kills[i].VictimTeam == Team.None) continue;
            var team = kills[i].VictimTeam;
            var group = new List<int> { i };
            var centre = kills[i].VictimPos!.Value;
            var last = kills[i].Tick;

            for (var j = i + 1; j < kills.Count && kills[j].Tick - last <= window; j++)
            {
                if (used[j] || kills[j].VictimTeam != team) continue;
                var p = kills[j].VictimPos!.Value;
                if (Sq(p.X - centre.X) + Sq(p.Y - centre.Y) + Sq(p.Z - centre.Z) > r2) continue;
                group.Add(j);
                last = kills[j].Tick;
                centre = new Vec3(
                    group.Average(g => kills[g].VictimPos!.Value.X),
                    group.Average(g => kills[g].VictimPos!.Value.Y),
                    group.Average(g => kills[g].VictimPos!.Value.Z));
            }

            if (group.Count < o.MassacreMinDeaths) continue;
            foreach (var g in group) used[g] = true;

            var members = group.Select(g => kills[g]).ToList();
            var involved = members.Any(k => playerKeys.Contains(k.VictimKey) ||
                                            (k.AttackerKey != null && playerKeys.Contains(k.AttackerKey)));
            if (!involved) continue;

            var topKiller = members.Where(k => k.AttackerKey != null)
                .GroupBy(k => k.AttackerKey!).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            var player = PlayerOrNull(data, topKiller)
                         ?? members.Select(k => PlayerOrNull(data, k.VictimKey)).FirstOrDefault(p => p != null);
            if (player == null) continue;

            var h = New(player, round, members[0].Tick - lead, members[^1].Tick + tail);
            h.Tags.Add($"MASSACRE ({members.Count} {team} dead)");
            h.Details.AddRange(members.Select(k => k.Weapon).Distinct());
            h.FocusPos = centre;
            yield return h;
        }
    }

    private enum DamageKind { Grenade, Knife, Shot }

    private static DamageKind KindOf(string weapon)
    {
        var w = weapon.ToLowerInvariant();
        if (Grenades.Contains(w)) return DamageKind.Grenade;
        if (w.Contains("knife") || w.Contains("bayonet")) return DamageKind.Knife;
        return DamageKind.Shot;
    }

    private static string KindLabel(DamageKind k) => k switch
    {
        DamageKind.Grenade => "grenade",
        DamageKind.Knife => "knife",
        _ => "shots"
    };

    /// <summary>
    /// Damage the focus player did to teammates. Hits of the chosen kinds are grouped into one clip while
    /// they follow each other within <see cref="HighlightOptions.TeamDamageGapSeconds"/>; a clip is kept when the
    /// total HP taken reaches <see cref="HighlightOptions.TeamDamageMinHp"/>.
    /// </summary>
    private static List<Highlight> FindTeamDamage(DemoData data, int roundIndex, RoundInfo round,
        IEnumerable<TeamDamageRecord> roundDamage, PlayerStats player, HighlightOptions o, int lead, int tail,
        ref int dualGroup)
    {
        var result = new List<Highlight>();
        var hits = roundDamage
            .Where(d => d.AttackerKey == player.Key)
            .Where(d => KindOf(d.Weapon) switch
            {
                DamageKind.Grenade => o.TeamDamageGrenades,
                DamageKind.Knife => o.TeamDamageKnife,
                _ => o.TeamDamageShots
            })
            .OrderBy(d => d.Tick)
            .ToList();
        if (hits.Count == 0) return result;

        var gap = (int)(o.TeamDamageGapSeconds * DemoAnalyzer.TickRate);
        var groups = new List<List<TeamDamageRecord>> { new() { hits[0] } };
        for (var i = 1; i < hits.Count; i++)
        {
            if (hits[i].Tick - groups[^1][^1].Tick > gap) groups.Add(new List<TeamDamageRecord>());
            groups[^1].Add(hits[i]);
        }

        foreach (var g in groups)
        {
            var total = g.Sum(d => d.Damage);
            if (total < o.TeamDamageMinHp) continue;

            // Grenade team damage as a dual clip: the thrower, then the teammate who got hit
            if (o.DualGrenadeClips && g.All(d => KindOf(d.Weapon) == DamageKind.Grenade) &&
                FindThrow(data, roundIndex, player.Key, g[0].Weapon, g[0].Tick) is { } thrown)
            {
                var top = g.GroupBy(d => d.VictimKey).OrderByDescending(v => v.Sum(d => d.Damage)).First();
                var killed = g.Any(d => d.HealthAfter <= 0);
                var names = string.Join(", ", g.Select(d => d.VictimKey).Distinct()
                    .Select(k => data.Players.TryGetValue(k, out var vp2) ? vp2.Name : "?"));
                result.AddRange(DualClips(data, round, player, thrown, top.Key, top.First().VictimPos,
                    g[0].Tick, g[^1].Tick, killed, $"TEAM DAMAGE {total} HP on {names}{(killed ? " 💀" : "")}",
                    g.Select(d => $"{d.Weapon} −{d.Damage}").Distinct(), lead, tail, ++dualGroup));
                continue;
            }

            // Biggest single victim is the clip's "victim"
            var byVictim = g.GroupBy(d => d.VictimKey)
                .Select(v => (key: v.Key, hp: v.Sum(d => d.Damage), killed: v.Any(d => d.HealthAfter <= 0),
                    first: v.First()))
                .OrderByDescending(v => v.hp)
                .ToList();
            var main = byVictim[0].first;
            var kinds = g.Select(d => KindOf(d.Weapon)).Distinct().ToList();
            var grenade = kinds.Contains(DamageKind.Grenade);

            var h = New(player, round, g[0].Tick - lead, g[^1].Tick + tail);
            // Grenades/fire: look at the victim; otherwise at the attacker
            h.FocusPos = grenade ? main.VictimPos ?? main.AttackerPos : main.AttackerPos;
            h.OtherPos = grenade ? main.AttackerPos : main.VictimPos;
            h.VictimEntityIndex = round.EntityIndex.GetValueOrDefault(main.VictimKey);
            h.VictimName = data.Players.TryGetValue(main.VictimKey, out var vp) ? vp.Name : "";
            h.VictimPos = main.VictimPos;
            h.KillerPos = main.AttackerPos;
            h.PreferChase = kinds.Count == 1 && kinds[0] == DamageKind.Knife;
            h.PreferVictimView = main.Weapon.Equals("hegrenade", StringComparison.OrdinalIgnoreCase);

            var victims = byVictim.Count == 1
                ? h.VictimName
                : $"{byVictim.Count} teammates";
            var killedAny = byVictim.Any(v => v.killed);
            h.Tags.Add($"TEAM DAMAGE {total} HP on {victims} ({string.Join("/", kinds.Select(KindLabel))})"
                       + (killedAny ? " 💀" : ""));
            foreach (var v in byVictim)
            {
                var name = data.Players.TryGetValue(v.key, out var p) ? p.Name : "?";
                var weapons = string.Join("/", g.Where(d => d.VictimKey == v.key).Select(d => d.Weapon).Distinct());
                h.Details.Add($"{name} −{v.hp} HP ({weapons}){(v.killed ? " killed" : "")}");
            }
            result.Add(h);
        }
        return result;
    }

    /// <summary>
    /// HE / fire damage the focus player did, one clip per grenade (hits of the same throw, or hits less than
    /// <see cref="HighlightOptions.TeamDamageGapSeconds"/> apart when the throw is unknown). Kept when the total HP
    /// reaches <see cref="HighlightOptions.GrenadeDamageMinHp"/>. Friendly hits already covered by "damage to
    /// teammates (grenades)" and throws already used for a dual kill clip are skipped.
    /// </summary>
    private static List<Highlight> FindGrenadeDamage(DemoData data, int roundIndex, RoundInfo round,
        IEnumerable<TeamDamageRecord> roundDamage, PlayerStats player, HighlightOptions o, int lead, int tail,
        HashSet<GrenadeThrow> usedThrows, ref int dualGroup)
    {
        var result = new List<Highlight>();
        var teamCovered = o.TeamDamage && o.TeamDamageGrenades;
        var hits = roundDamage
            .Where(d => d.AttackerKey == player.Key)
            .Where(d => d.Friendly ? o.GrenadeDamageTeammates && !teamCovered : o.GrenadeDamageEnemies)
            .OrderBy(d => d.Tick)
            .Select(d => (hit: d, thrown: FindThrow(data, roundIndex, player.Key, d.Weapon, d.Tick)))
            .ToList();
        if (hits.Count == 0) return result;

        var gap = (int)(o.TeamDamageGapSeconds * DemoAnalyzer.TickRate);
        var groups = new List<List<(TeamDamageRecord hit, GrenadeThrow? thrown)>> { new() { hits[0] } };
        for (var i = 1; i < hits.Count; i++)
        {
            var prev = groups[^1][^1];
            var cur = hits[i];
            var sameThrow = cur.thrown != null && ReferenceEquals(cur.thrown, prev.thrown);
            var sameKind = KindName(cur.hit.Weapon) == KindName(prev.hit.Weapon);
            if (!sameThrow && (cur.thrown != null || prev.thrown != null || !sameKind ||
                               cur.hit.Tick - prev.hit.Tick > gap))
                groups.Add([]);
            groups[^1].Add(cur);
        }

        foreach (var grp in groups)
        {
            var g = grp.Select(x => x.hit).ToList();
            var thrown = grp[0].thrown;
            if (thrown != null && usedThrows.Contains(thrown)) continue; // already a dual kill clip
            var total = g.Sum(d => d.Damage);
            if (total < o.GrenadeDamageMinHp) continue;

            var byVictim = g.GroupBy(d => d.VictimKey)
                .Select(v => (key: v.Key, hp: v.Sum(d => d.Damage), killed: v.Any(d => d.HealthAfter <= 0),
                    friendly: v.First().Friendly, first: v.First()))
                .OrderByDescending(v => v.hp)
                .ToList();
            var enemies = byVictim.Count(v => !v.friendly);
            var mates = byVictim.Count(v => v.friendly);
            var who = string.Join(" + ", new[]
            {
                enemies == 0 ? null : enemies == 1 ? "1 enemy" : $"{enemies} enemies",
                mates == 0 ? null : mates == 1 ? "1 teammate" : $"{mates} teammates"
            }.Where(s => s != null));
            var kind = KindName(g[0].Weapon);
            var kills = byVictim.Count(v => v.killed);
            var tag = $"{kind} damage {total} HP on {who}" + (kills > 0 ? $" ({kills} 💀)" : "")
                      + (mates > 0 ? " 😬" : "");
            var details = byVictim.Select(v =>
                $"{(data.Players.TryGetValue(v.key, out var p) ? p.Name : "?")} −{v.hp} HP" +
                $"{(v.friendly ? " (teammate)" : "")}{(v.killed ? " killed" : "")}").ToList();

            if (o.DualGrenadeClips && thrown != null)
            {
                usedThrows.Add(thrown);
                var top = byVictim[0];
                result.AddRange(DualClips(data, round, player, thrown, top.key, top.first.VictimPos,
                    g[0].Tick, g[^1].Tick, top.killed, tag, details, lead, tail, ++dualGroup));
                continue;
            }

            var main = byVictim[0].first;
            var h = New(player, round, (thrown?.Tick ?? g[0].Tick) - lead, g[^1].Tick + tail);
            h.FocusPos = main.VictimPos ?? main.AttackerPos;
            h.OtherPos = main.AttackerPos;
            h.VictimEntityIndex = round.EntityIndex.GetValueOrDefault(main.VictimKey);
            h.VictimName = data.Players.TryGetValue(main.VictimKey, out var vp) ? vp.Name : "";
            h.VictimPos = main.VictimPos;
            h.KillerPos = main.AttackerPos;
            h.PreferVictimView = main.Weapon.Equals("hegrenade", StringComparison.OrdinalIgnoreCase);
            h.Tags.Add(tag);
            h.Details.AddRange(details);
            result.Add(h);
        }
        return result;
    }

    private static string KindName(string weapon) =>
        weapon.Equals("hegrenade", StringComparison.OrdinalIgnoreCase) ? "HE" : "molotov";

    /// <summary>Weapons whose hits come from a thrown grenade (fire damage is "inferno").</summary>
    private static bool IsThrowHit(string weapon) =>
        weapon.ToLowerInvariant() is "hegrenade" or "inferno" or "molotov" or "incgrenade";

    /// <summary>The grenade throw that caused a hit: the thrower's latest throw of that kind before the hit.</summary>
    private static GrenadeThrow? FindThrow(DemoData data, int roundIndex, string throwerKey, string hitWeapon, int hitTick)
    {
        var w = hitWeapon.ToLowerInvariant();
        string[] kinds = w is "inferno" or "molotov" or "incgrenade" ? ["molotov", "incgrenade"] : [w];
        var maxAge = (w == "inferno" ? 15 : 8) * DemoAnalyzer.TickRate; // fire keeps burning after it lands
        return data.GrenadeThrows.LastOrDefault(t => t.RoundIndex == roundIndex && t.ThrowerKey == throwerKey &&
                                                    kinds.Contains(t.Weapon) && t.Tick <= hitTick &&
                                                    hitTick - t.Tick <= maxAge);
    }

    /// <summary>
    /// Part 1: the thrower, from <paramref name="lead"/> before the throw until just before the grenade goes off.
    /// Part 2: the victim, from just after the throw until after the (last) hit. The parts overlap on purpose.
    /// </summary>
    private static IEnumerable<Highlight> DualClips(DemoData data, RoundInfo round, PlayerStats thrower,
        GrenadeThrow thrown, string victimKey, Vec3? victimPos, int firstHit, int lastHit, bool killed, string tag,
        IEnumerable<string> details, int lead, int tail, int group)
    {
        var tr = DemoAnalyzer.TickRate;
        var impact = thrown.DetonateTick > 0 ? Math.Min(thrown.DetonateTick, firstHit) : firstHit;
        var victim = data.Players.TryGetValue(victimKey, out var v) ? v : null;
        var victimName = victim?.Name ?? "?";
        var air = (impact - thrown.Tick) / (double)tr;

        // Part 1: thrower – stops just before the grenade goes off (at least 1 s after the throw)
        var p1 = New(thrower, round, thrown.Tick - lead, Math.Max(thrown.Tick + tr, impact - tr / 6));
        p1.DualGroup = group;
        p1.DualPart = 1;
        p1.FocusPos = thrown.ThrowerPos;
        p1.OtherPos = thrown.DetonatePos ?? victimPos;
        p1.VictimEntityIndex = round.EntityIndex.GetValueOrDefault(victimKey);
        p1.VictimName = victimName;
        p1.VictimPos = victimPos;
        p1.KillerPos = thrown.ThrowerPos;
        p1.Tags.Add($"{tag} (1/2 throw)");
        p1.Details.Add($"{thrown.Weapon} thrown, goes off after {air:0.0} s");
        yield return p1;

        if (victim == null) yield break;

        // Part 2: victim – starts 1 s before the throw is done (about 2/3 s before the grenade leaves the hand), so the
        // grenade is still in the air on screen once the auto-player has resumed the recording.
        // A dead player's view switches away, so a kill ends shortly after the hit.
        var after = killed ? Math.Min(tail, (int)(1.5 * tr)) : tail;
        var p2 = New(victim, round, thrown.Tick + tr / 3 - tr, lastHit + after);
        p2.DualGroup = group;
        p2.DualPart = 2;
        p2.DualSortTick = p1.StartTick;
        p2.FocusPos = victimPos;
        p2.OtherPos = thrown.DetonatePos ?? thrown.ThrowerPos;
        p2.Tags.Add($"{tag} (2/2 victim, from {thrower.Name})");
        p2.Details.AddRange(details);
        yield return p2;
    }

    private static PlayerStats? PlayerOrNull(DemoData data, string? key) =>
        key != null && data.Players.TryGetValue(key, out var p) ? p : null;

    private static float Sq(float v) => v * v;

    /// <summary>Splits kills where the gap between two kills is larger than maxGap ticks.</summary>
    private static List<List<KillRecord>> SplitByGap(List<KillRecord> kills, int maxGap)
    {
        var parts = new List<List<KillRecord>> { new() { kills[0] } };
        for (var i = 1; i < kills.Count; i++)
        {
            if (kills[i].Tick - kills[i - 1].Tick > maxGap)
                parts.Add(new List<KillRecord>());
            parts[^1].Add(kills[i]);
        }
        return parts;
    }

    private static (int tick, int enemies)? FindClutch(List<KillRecord> roundKills, string key, Team myTeam, int minEnemies)
    {
        foreach (var k in roundKills)
        {
            if (k.VictimKey == key) return null; // died before a clutch happened

            var mine = myTeam == Team.T ? k.AliveT : k.AliveCT;
            var enemies = myTeam == Team.T ? k.AliveCT : k.AliveT;

            if (mine == 1 && enemies >= minEnemies)
                return (k.Tick, enemies);
        }
        return null;
    }

    private static List<string> SpecialTags(KillRecord k, List<KillRecord> myKills, HighlightOptions o)
    {
        var tags = new List<string>();
        var w = k.Weapon.ToLowerInvariant();

        if (w == "awp")
        {
            if (o.AwpHeadshot && k.Headshot) tags.Add("AWP headshot");
            if (o.AwpNoscope && k.Noscope) tags.Add("AWP noscope");
            if (o.AwpOther && k is { Headshot: false, Noscope: false }) tags.Add("AWP other shot");
        }
        else if (w == "ssg08")
        {
            if (o.ScoutHeadshot && k.Headshot) tags.Add("scout headshot");
            if (o.ScoutNoscope && k.Noscope) tags.Add("scout noscope");
            if (o.ScoutOther && k is { Headshot: false, Noscope: false }) tags.Add("scout other shot");
        }

        if (o.LowHpKills && k.AttackerHealth > 0 && k.AttackerHealth <= o.LowHpMax)
            tags.Add($"kill with {k.AttackerHealth} HP");

        if (!o.SpecialKills) return tags;

        if (k.Noscope && Snipers.Contains(w) && w is not ("awp" or "ssg08")) tags.Add("noscope");
        if (k.ThroughSmoke) tags.Add("through smoke");
        if (k.AttackerBlind) tags.Add("blind kill");
        if (k.AttackerInAir) tags.Add("in the air");
        if (k.Penetrated > 0) tags.Add("wallbang");
        if (w.Contains("knife") || w.Contains("bayonet")) tags.Add("knife");
        if (w == "taser") tags.Add("zeus");
        if (w == "hegrenade") tags.Add("HE-kill");
        if (Utility.Contains(w)) tags.Add($"killed with {w} 😂");

        // Collateral: two kills on the same tick with the same (non-grenade) weapon
        if (w != "hegrenade" && w != "inferno" &&
            myKills.Count(x => x.Tick == k.Tick && x.Weapon == k.Weapon) >= 2 &&
            myKills.First(x => x.Tick == k.Tick) == k)
            tags.Add("collateral");

        return tags;
    }

    private static readonly string[] Grenades = ["hegrenade", "inferno", "molotov", "incgrenade", "flashbang", "smokegrenade", "decoy"];

    /// <summary>Camera focus: the victim for grenade kills, otherwise the attacker.</summary>
    private static Vec3? Focus(KillRecord k) =>
        IsGrenade(k) ? k.VictimPos ?? k.AttackerPos : k.AttackerPos;

    /// <summary>The other party: the victim, or the thrower for grenade kills.</summary>
    private static Vec3? Other(KillRecord k) =>
        IsGrenade(k) ? k.AttackerPos : k.VictimPos;

    private static void SetVictim(Highlight h, KillRecord k, RoundInfo round, DemoData data)
    {
        h.VictimEntityIndex = round.EntityIndex.GetValueOrDefault(k.VictimKey);
        h.VictimName = data.Players.TryGetValue(k.VictimKey, out var v) ? v.Name : "";
        h.VictimPos = k.VictimPos;
        h.KillerPos = k.AttackerPos;
    }

    private static bool IsGrenade(KillRecord k) => Grenades.Contains(k.Weapon.ToLowerInvariant());

    private static string Describe(KillRecord k) =>
        k.Weapon + (k.Headshot ? " HS" : "");

    private static Highlight New(PlayerStats p, RoundInfo r, int start, int end) => new()
    {
        PlayerKey = p.Key,
        PlayerName = p.Name,
        SteamId = p.SteamId,
        EntityIndex = r.EntityIndex.GetValueOrDefault(p.Key),
        RoundNumber = r.Number,
        Round = r,
        StartTick = start,
        EndTick = end
    };

    /// <summary>Merges overlapping clips for the same player into one.</summary>
    private static IEnumerable<Highlight> Merge(List<Highlight> list)
    {
        Highlight? cur = null;
        foreach (var h in list.OrderBy(h => h.StartTick))
        {
            if (cur != null && h.StartTick <= cur.EndTick)
            {
                cur.EndTick = Math.Max(cur.EndTick, h.EndTick);
                cur.FocusPos ??= h.FocusPos;
                cur.OtherPos ??= h.OtherPos;
                cur.PreferVictimView |= h.PreferVictimView;
                if (cur.VictimEntityIndex == 0)
                {
                    cur.VictimEntityIndex = h.VictimEntityIndex;
                    cur.VictimName = h.VictimName;
                    cur.VictimPos = h.VictimPos;
                    cur.KillerPos = h.KillerPos;
                }
                foreach (var t in h.Tags.Where(t => !cur.Tags.Contains(t))) cur.Tags.Add(t);
                foreach (var d in h.Details.Where(d => !cur.Details.Contains(d))) cur.Details.Add(d);
                continue;
            }
            if (cur != null) yield return cur;
            cur = h;
        }
        if (cur != null) yield return cur;
    }
}
