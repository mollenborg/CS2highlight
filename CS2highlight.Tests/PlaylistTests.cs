using System.Text.RegularExpressions;

namespace CS2highlight.Tests;

public static class PlaylistTests
{
    private static (string Cfg, ExportResult Result, IReadOnlyList<PlaylistEntry> Loaded) Export(double? flash = 0.2)
    {
        var s = new Stage().Kill(Stage.T, "s", "v");
        var h = HighlightFinder.Find(s.Data, ["s"], new HighlightOptions { MinMultiKill = 1 }).Single();
        CameraAssigner.Assign(s.Data, [h], new CameraChoices([], "", true, true, 0.3f, 40));
        Test.Equal(ViewKind.Cuts, h.SelectedView.Kind, "the clip starts on auto cuts");

        var folder = Directory.CreateTempSubdirectory("cs2hl-test").FullName;
        try
        {
            var result = Cs2Exporter.Export(s.Data, [h], new ExportOptions { CsgoFolder = folder, CopyDemo = false, FlashOpacity = flash });
            var file = Path.Combine(folder, "cfg", "cs2hl.cfg");
            return (File.ReadAllText(file), result, PlaylistFile.Load(file));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    public static void CutsSurviveTheTripThroughTheFile()
    {
        var (_, result, loaded) = Export();
        Test.Equal(result.Entries.Count, loaded.Count);
        Test.Equal("3.5", string.Join(" ", result.Entries[0].Cuts!.Select(c => FormattableString.Invariant($"{c:0.0}"))));
        Test.Near(result.Entries[0].Cuts![0], loaded[0].Cuts![0], 0.01, "the time of the cut");
        Test.True(loaded[^1].Cuts == null, "the end screen has none");
    }

    public static void EveryAliasThatIsUsedExists()
    {
        var (cfg, _, _) = Export();
        var defined = Regex.Matches(cfg, @"^alias (\S+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (Match m in Regex.Matches(cfg, @"alias hl_(?:cut|view) (hl_\w+)"))
            Test.True(defined.Contains(m.Groups[1].Value), $"{m.Groups[1].Value} is not defined");
        Test.True(cfg.Contains("bind \"KP_DIVIDE\" \"hl_cut\""), "the key for the next view");
        Test.True(cfg.Split('\n').All(l => l.Length < 500), "no line is too long for the console");
    }

    /// <summary>CS2 ignores what is after the first 32 KB of a cfg, also "playdemo" at the end.</summary>
    public static void LongPlaylistsAreSplit()
    {
        var s = new Stage().Kill(Stage.T, "s", "v");
        var h = HighlightFinder.Find(s.Data, ["s"], new HighlightOptions { MinMultiKill = 1 }).Single();
        CameraAssigner.Assign(s.Data, [h], new CameraChoices([], "", true, true, 0.3f, 40));

        var folder = Directory.CreateTempSubdirectory("cs2hl-test").FullName;
        try
        {
            var result = Cs2Exporter.Export(s.Data, Enumerable.Repeat(h, 120).ToList(),
                new ExportOptions { CsgoFolder = folder, CopyDemo = false, FlashOpacity = 0.2 });
            var main = Path.Combine(folder, "cfg", "cs2hl.cfg");
            var files = Directory.GetFiles(Path.Combine(folder, "cfg"));
            Test.True(files.Length > 2, "several parts");
            Test.True(files.All(f => new FileInfo(f).Length <= Cs2Exporter.MaxCfgBytes), "every part fits");
            Test.True(File.ReadAllText(main).TrimEnd().Split('\n')[^1].StartsWith("playdemo "), "the demo is loaded by the first part");

            var loaded = PlaylistFile.Load(main);
            Test.Equal(result.Entries.Count, loaded.Count);
            Test.True(result.Entries.Zip(loaded).All(x => x.First.Tick == x.Second.Tick && x.First.Cuts?.Count == x.Second.Cuts?.Count), "same steps");

            // Play it like CS2 does: only what has been loaded exists
            var known = new Dictionary<string, string>();
            void Load(string file)
            {
                foreach (Match a in Regex.Matches(File.ReadAllText(file), @"^alias (\S+) ""?(.*?)""?\r?$", RegexOptions.Multiline))
                    known[a.Groups[1].Value] = a.Groups[2].Value;
            }
            Load(main);
            foreach (var e in result.Entries)
            {
                Test.True(known.ContainsKey(known["+hl_next"]), $"step {e.Index} is loaded when its key is pressed");
                Test.True(known[known["+hl_next"]].StartsWith($"demo_gototick {e.Tick};"), $"step {e.Index} seeks to its tick");
                var release = known[known["-hl_next"]];
                foreach (Match a in Regex.Matches(release, @"alias (\S+) ([^;]+)")) known[a.Groups[1].Value] = a.Groups[2].Value;
                if (Regex.Match(release, @"exec ([\w-]+);") is { Success: true } x) Load(Path.Combine(folder, "cfg", x.Groups[1].Value + ".cfg"));
            }

            File.Delete(files.First(f => f.EndsWith("_part2.cfg")));
            try
            {
                PlaylistFile.Load(main);
                Test.True(false, "a missing part must be reported");
            }
            catch (InvalidDataException)
            {
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    public static void FlashesAreDimmedOnlyWhenAsked()
    {
        Test.True(Export(0.2).Cfg.Contains("r_spectator_flashbang_opacity 0.20"), "20 %");
        Test.True(Export(0.05).Cfg.Contains("r_spectator_flashbang_opacity 0.20"), "never below what CS2 allows");
        Test.True(!Export(null).Cfg.Contains("flashbang_opacity"), "left alone");
    }

    /// <summary>A file from an older version, or from another program such as cs2sus.</summary>
    public static void OldPlaylistsStillLoad()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                // clip 1 tick=48210 seconds=8.5 player=Name title=Any text
                alias +hl_1 "demo_gototick 48210; demo_pause"
                alias -hl_1 "spec_mode 1; demo_resume; echo [1/1] R7  Name  -  Any text (8s)"
                alias +hl_2 "demo_gototick 90000; demo_pause"
                alias -hl_2 "demo_resume; echo [end] End screen"
                """);
            var e = PlaylistFile.Load(path);
            Test.Equal(2, e.Count);
            Test.Equal(8.5, e[0].Seconds);
            Test.Equal("Any text", e[0].Label);
            Test.True(e[0].Cuts == null, "no cuts");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
