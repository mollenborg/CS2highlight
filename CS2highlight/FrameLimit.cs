using System.Text.RegularExpressions;

namespace CS2highlight;

/// <summary>
/// The user's own frame rate limit (fps_max). The bullet camera needs <see cref="BulletCamera.Fps"/>, and CS2 remembers
/// fps_max, so the user's value must be put back afterwards.
/// </summary>
public static class FrameLimit
{
    private const string Default = "400"; // CS2's own
    private const string SavedKey = "FpsMax";

    /// <summary>
    /// The value to put back: the one CS2 has saved. If that is ours (a run that was not finished), it is the one from before.
    /// </summary>
    public static string Own(string csgoFolder)
    {
        var saved = Saved(csgoFolder);
        var before = UiSettings.GetValue(SavedKey);
        if (saved == null || (saved == BulletCamera.Fps.ToString() && before != saved)) return before ?? Default;
        UiSettings.SetValue(SavedKey, saved);
        return saved;
    }

    /// <summary>fps_max from the newest settings file in Steam's userdata folder, or null.</summary>
    private static string? Saved(string csgoFolder)
    {
        var steam = csgoFolder.IndexOf("steamapps", StringComparison.OrdinalIgnoreCase) is > 0 and var at ? csgoFolder[..at] : "";
        try
        {
            return Cs2Exporter.SteamRoots().Prepend(steam)
                .Where(x => x.Length > 0).Select(x => Path.Combine(x, "userdata")).Where(Directory.Exists)
                .SelectMany(Directory.GetDirectories)
                .Select(x => Path.Combine(x, "730", "local", "cfg")).Where(Directory.Exists)
                .SelectMany(x => Directory.GetFiles(x, "*.vcfg"))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Select(x => Regex.Match(File.ReadAllText(x), @"""fps_max[^_""]*""\s+""(\d+)(?:\.\d+)?"""))
                .FirstOrDefault(m => m.Success)?.Groups[1].Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
