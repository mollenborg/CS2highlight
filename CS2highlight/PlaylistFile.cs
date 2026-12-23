using System.Globalization;
using System.Text.RegularExpressions;

namespace CS2highlight;

/// <summary>
/// Reads a playlist cfg (made by this program, or by another program in the same format), so auto-play can run it
/// without analyzing the demo again.
///
/// Per clip it uses the comment line "// clip 3 tick=48210 seconds=8.5 player=Name title=...". Files without those
/// lines are read from the aliases: the tick from "+hl_3" and the length from the "(8s)" at the end of "-hl_3".
/// </summary>
public static partial class PlaylistFile
{
    /// <summary>Length of steps without one in the file (the spawn intro).</summary>
    private const double DefaultSeconds = 10;

    /// <exception cref="InvalidDataException">The file is not a playlist.</exception>
    public static IReadOnlyList<PlaylistEntry> Load(string path)
    {
        var ticks = new Dictionary<int, int>();
        var echoes = new Dictionary<int, string>();
        var clips = new Dictionary<int, (double Seconds, string Title)>();

        foreach (var line in File.ReadLines(path))
        {
            if (ClipLine().Match(line) is { Success: true } c)
                clips[int.Parse(c.Groups[1].Value)] =
                    (double.Parse(c.Groups[2].Value, CultureInfo.InvariantCulture), c.Groups[3].Value.Trim());
            else if (SeekLine().Match(line) is { Success: true } s)
                ticks[int.Parse(s.Groups[1].Value)] = int.Parse(s.Groups[2].Value);
            else if (EchoLine().Match(line) is { Success: true } e)
                echoes[int.Parse(e.Groups[1].Value)] = e.Groups[2].Value.Trim();
        }

        if (ticks.Count == 0 || !Enumerable.Range(1, ticks.Count).All(i => ticks.ContainsKey(i) && echoes.ContainsKey(i)))
            throw new InvalidDataException($"{Path.GetFileName(path)} is not a playlist (no complete +hl_1, +hl_2 … aliases).");

        return Enumerable.Range(1, ticks.Count).Select(i =>
        {
            var echo = echoes[i];
            var key = echo[..(echo.IndexOf(']') + 1)]; // "[3/20]", "[intro]" or "[end]"
            var length = LengthInEcho().Match(echo);
            var (seconds, title) = clips.TryGetValue(i, out var clip) ? clip
                : key == "[end]" ? (Cs2Exporter.EndScreenSeconds, "End screen")
                : (length.Success ? double.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture) : DefaultSeconds,
                    echo[key.Length..].Trim());
            return new PlaylistEntry(title, seconds, ticks[i], i, key);
        }).ToList();
    }

    [GeneratedRegex(@"^// clip (\d{1,4}) tick=\d+ seconds=(\d+(?:\.\d+)?) player=.*? title=(.*)$")]
    private static partial Regex ClipLine();

    [GeneratedRegex(@"^alias \+hl_(\d{1,4}) ""demo_gototick (\d{1,9});")]
    private static partial Regex SeekLine();

    [GeneratedRegex(@"^alias -hl_(\d{1,4}) "".*; echo (\[.*)""\s*$")]
    private static partial Regex EchoLine();

    [GeneratedRegex(@"\((\d+)s\)")]
    private static partial Regex LengthInEcho();
}
