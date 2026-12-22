namespace CS2highlight;

/// <param name="Flashed">Enemies flashed.</param>
/// <param name="UtilityDamage">HE and fire damage to enemies.</param>
public sealed record ScoreRow(string Key, string Name, int Kills, int Assists, int Deaths, int Headshots, bool Focus,
    int Flashed = 0, int UtilityDamage = 0)
{
    public int HeadshotPercent => Kills > 0 ? (int)Math.Round(100.0 * Headshots / Kills) : 0;
    public string KdText => Deaths > 0 ? (Kills / (double)Deaths).ToString("0.00") : Kills.ToString("0.00");
}

/// <summary>A team at the end of the match: its name, rounds won and players.</summary>
public sealed record TeamSummary(string Name, Team EndSide, int Score, IReadOnlyList<ScoreRow> Players);

/// <summary>What the intro/outro pages show about the match. Built on the UI thread, read by the web server.</summary>
public sealed class MatchSummary
{
    public string MapName { get; init; } = "";
    public string DemoName { get; init; } = "";
    public IReadOnlyList<string> FocusPlayers { get; init; } = [];
    /// <summary>Two teams (or none if no demo is loaded); only players picked for the scoreboard.</summary>
    public IReadOnlyList<TeamSummary> Teams { get; init; } = [];
    public bool IsSample { get; init; }

    /// <param name="scoreboardKeys">Players to show in the scoreboard; null = all.</param>
    public static MatchSummary From(DemoData data, IReadOnlyCollection<string> focusKeys,
        IReadOnlyCollection<string>? scoreboardKeys)
    {
        var focusNames = focusKeys
            .Select(k => data.Players.TryGetValue(k, out var p) ? p.Name : null)
            .OfType<string>()
            .ToList();

        // Rounds won are counted per side played in each round, so the score is right across halftime switches
        var lastRoster = data.Rounds.LastOrDefault()?.Roster ?? new Dictionary<string, Team>();
        Team EndSide(PlayerStats p) => lastRoster.TryGetValue(p.Key, out var t) ? t : p.Team;

        var teams = new List<TeamSummary>();
        foreach (var side in new[] { Team.CT, Team.T })
        {
            var members = data.Players.Values.Where(p => p.Team != Team.None && EndSide(p) == side).ToList();
            if (members.Count == 0) continue;
            var memberKeys = members.Select(m => m.Key).ToHashSet();

            var score = 0;
            foreach (var r in data.Rounds)
            {
                var played = r.Roster.FirstOrDefault(kv => memberKeys.Contains(kv.Key)).Value;
                if (played != Team.None && r.Winner == played) score++;
            }

            var rows = members
                .Where(p => scoreboardKeys == null || scoreboardKeys.Contains(p.Key))
                .OrderByDescending(p => p.Kills).ThenBy(p => p.Deaths)
                .Select(p => new ScoreRow(p.Key, p.Name, p.Kills, p.Assists, p.Deaths, p.Headshots,
                    focusKeys.Contains(p.Key), p.EnemiesFlashed, p.UtilityDamage))
                .ToList();

            var clan = side == Team.CT ? data.TeamNameCT : data.TeamNameT;
            var name = clan.Length > 0 ? clan : side == Team.CT ? "Counter-Terrorists" : "Terrorists";
            teams.Add(new TeamSummary(name, side, score, rows));
        }

        return new MatchSummary
        {
            MapName = data.MapName,
            DemoName = Path.GetFileNameWithoutExtension(data.FilePath),
            FocusPlayers = focusNames,
            Teams = teams
        };
    }

    /// <summary>Made-up data so the pages can be previewed before a demo is loaded.</summary>
    public static MatchSummary Sample()
    {
        ScoreRow R(string n, int k, int a, int d, int hs, bool f = false) =>
            new(n, n, k, a, d, hs, f, (k * 7 + a * 3) % 19, (k * 37 + d * 11) % 260);
        return new MatchSummary
        {
            MapName = "de_inferno",
            DemoName = "sample",
            FocusPlayers = ["Player One", "Player Two"],
            IsSample = true,
            Teams =
            [
                new TeamSummary("Counter-Terrorists", Team.CT, 13,
                    [R("Player One", 24, 5, 14, 12, true), R("Player Two", 19, 7, 15, 8, true), R("Alpha", 15, 4, 16, 6),
                     R("Bravo", 12, 9, 17, 3), R("Charlie", 9, 3, 18, 4)]),
                new TeamSummary("Terrorists", Team.T, 9,
                    [R("Delta", 21, 3, 17, 11), R("Echo", 18, 6, 16, 7), R("Foxtrot", 14, 2, 18, 5),
                     R("Golf", 13, 5, 17, 6), R("Hotel", 7, 4, 19, 2)])
            ]
        };
    }
}

/// <summary>The clip the overlay page shows during auto-play.</summary>
public sealed record OverlayClip(string Player, int Round, string Tags, string Details, string Clock,
    int Index, int Count, string Title)
{
    public static OverlayClip From(Highlight h, int index, int count) => new(
        h.PlayerName, h.RoundNumber, string.Join(" + ", h.Tags.Select(NoPartNumber)), string.Join(", ", h.Details),
        h.ClockRange, index, count, NoPartNumber(h.Title));

    /// <summary>
    /// Only the reason on screen: drops the app's part markers such as "(1/2 throw)", "(2/2 victim, from X)"
    /// and "(1/3)" from a tag or title.
    /// </summary>
    private static string NoPartNumber(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\s*\(\d+/\d+[^)]*\)", "").Trim();

    public static OverlayClip Sample() =>
        new("Player One", 7, "4K", "ak47 HS, ak47, ak47 HS, deagle", "1:32 → 1:05", 3, 12, "R7  Player One  —  4K");
}
