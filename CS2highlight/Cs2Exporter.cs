using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace CS2highlight;

public sealed class ExportOptions
{
    /// <summary>The ".../Counter-Strike Global Offensive/game/csgo" folder.</summary>
    public required string CsgoFolder { get; init; }
    public bool CopyDemo { get; init; } = true;
    public bool CleanHud { get; init; }
    public bool HideDemoUi { get; init; } = true;
    public bool XRay { get; init; } = true;

    /// <summary>Show player views (first-person / victim view) as third-person chase cam instead.</summary>
    public bool ChaseCam { get; init; }

    public int ChaseSpecMode { get; init; } = 2;
    public string KeyNext { get; init; } = "KP_PLUS";
    public string KeyPrev { get; init; } = "KP_MINUS";
    public string KeyReplay { get; init; } = "KP_ENTER";
    /// <summary>Re-applies the view (player/camera) without seeking, if the game switched away.</summary>
    public string KeyView { get; init; } = "KP_5";
    /// <summary>Next view inside a clip with cuts.</summary>
    public string KeyCut { get; init; } = "KP_DIVIDE";
    /// <summary>Stops the demo (used by auto-play when the recording is done).</summary>
    public string KeyStop { get; init; } = "KP_DEL";
    /// <summary>Pause / resume the demo (auto-play keeps the game silent while the intro/outro is recorded).</summary>
    public string KeyPause { get; init; } = "KP_MULTIPLY";
    public string KeyResume { get; init; } = "KP_INS";

    /// <summary>How strong a flashbang looks through a player's eyes (0.2–1, CS2's own default is 0.6); null = leave it.</summary>
    public double? FlashOpacity { get; init; }

    /// <summary>Optional intro: spawn camera at the start of the first round.</summary>
    public CameraShot? IntroCamera { get; init; }
    public int IntroTick { get; init; }
    public double IntroSeconds { get; init; } = 10;
    public string IntroLabel { get; init; } = "";

    /// <summary>The user's own fps_max, put back after a playlist with bullet cameras.</summary>
    public string OwnFpsMax { get; init; } = "400";
}

/// <summary>One step in the playlist: seek to Tick (press), set view (release), print Echo.</summary>
internal sealed record PlaylistStep(int Tick, IReadOnlyList<string> View, string Echo, double Seconds, string Label,
    Highlight? Clip = null, double DemoSecondsLeft = 0, IReadOnlyList<PlaylistCut>? Cuts = null,
    BulletRole Bullet = BulletRole.None, BulletView? Flight = null);

/// <summary>What a step does for the bullet camera: nothing, first-person before the shot, get the camera ready (not in the film), or fly.</summary>
public enum BulletRole { None, Before, WarmUp, Flight }

/// <summary>A later view inside a clip: seconds after the clip's start, its commands and its name.</summary>
internal sealed record PlaylistCut(double At, IReadOnlyList<string> View, string Name);

/// <summary>
/// A step as the auto-player sees it: what it is, how long it plays, which tick it seeks to,
/// its 1-based index in the cfg chain and the start of its echo line (e.g. "[3/23]").
/// </summary>
/// <param name="Clip">The highlight shown in this step (null for the spawn intro and the end screen).</param>
/// <param name="DemoSecondsLeft">End screen only: seconds of demo after <paramref name="Tick"/> (0 = unknown);
/// the auto-player pauses before the demo ends, so CS2 does not go back to the menu (and its music).</param>
/// <param name="Cuts">Seconds into the clip where the view changes (null = one view).</param>
/// <param name="Bullet">A step of the bullet camera; <paramref name="Seconds"/> is then its time in the film.</param>
/// <param name="Flight">The camera and the bullet, for the overlay page; null when the playlist was read from a file.</param>
public sealed record PlaylistEntry(string Label, double Seconds, int Tick, int Index, string EchoKey,
    Highlight? Clip = null, double DemoSecondsLeft = 0, IReadOnlyList<double>? Cuts = null, BulletRole Bullet = BulletRole.None,
    BulletView? Flight = null);

public sealed record ExportResult(string Instructions, IReadOnlyList<PlaylistEntry> Entries);

/// <summary>
/// Creates a CS2 cfg "playlist": a key jumps to the next highlight (demo_gototick)
/// and points the camera at the player. CS2 has no .vdm scripting like CS:GO had,
/// so a cfg with an alias chain is the robust solution.
/// </summary>
public static class Cs2Exporter
{
    public const string CfgName = "cs2hl";

    /// <summary>
    /// CS2 takes 32 KB from a cfg and ignores the rest ("Command buffer full"), also the playdemo at the end.
    /// Longer playlists are split; each part is loaded by the last clip of the part before it.
    /// </summary>
    public const int MaxCfgBytes = 24_000;
    public const double EndScreenSeconds = 8;

    /// <summary>
    /// CS2's console log, read by the auto-player to see when a seek has finished.
    /// CS2 writes it to game/csgo/console.log when started with the launch option -condebug.
    /// (con_logfile does not work in the CS2 client.)
    /// </summary>
    public static IEnumerable<string> ConsoleLogCandidates(string csgoFolder) =>
    [
        Path.Combine(csgoFolder, "console.log")
    ];

    private const string Cs2SubPath = "steamapps/common/Counter-Strike Global Offensive/game/csgo";

    /// <summary>Where Steam may be installed.</summary>
    public static string[] SteamRoots()
    {
        if (OperatingSystem.IsWindows()) return WindowsSteamRoots();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return
        [
            Path.Combine(home, ".local/share/Steam"),
            Path.Combine(home, ".steam/steam"),
            Path.Combine(home, ".var/app/com.valvesoftware.Steam/.local/share/Steam")
        ];
    }

    /// <summary>Finds CS2 via Steam's libraryfolders.vdf, so other Steam libraries are found too.</summary>
    public static string GuessCsgoFolder()
    {
        var libraries = new List<string>();
        foreach (var root in SteamRoots())
        {
            libraries.Add(root);
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;

            try
            {
                foreach (var line in File.ReadLines(vdf))
                {
                    // Lines look like:   "path"		"/games/SteamLibrary"
                    var parts = line.Split('"', StringSplitOptions.RemoveEmptyEntries)
                        .Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
                    if (parts.Length == 2 && parts[0] == "path")
                        libraries.Add(parts[1].Replace(@"\\", @"\"));
                }
            }
            catch (IOException) { }
        }

        var candidates = libraries.Distinct().Select(l => Path.GetFullPath(Path.Combine(l, Cs2SubPath))).ToList();
        return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
    }

    /// <summary>Steam's install folder from the registry (it may be on any drive), then the default locations.</summary>
    [SupportedOSPlatform("windows")]
    private static string[] WindowsSteamRoots()
    {
        string?[] roots =
        [
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string,
            @"C:\Program Files (x86)\Steam",
            @"C:\Program Files\Steam"
        ];
        return roots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!).ToArray();
    }

    /// <returns>Instructions for the user and the playlist steps (for the auto-player).</returns>
    public static ExportResult Export(DemoData data, IReadOnlyList<Highlight> highlights, ExportOptions o)
    {
        if (!Directory.Exists(o.CsgoFolder))
            throw new DirectoryNotFoundException($"csgo folder not found: {o.CsgoFolder}");
        if (highlights.Count == 0)
            throw new InvalidOperationException("No highlights selected.");

        // playdemo only finds demos in the csgo folder
        var demoName = "cs2hl_" + Sanitize(Path.GetFileNameWithoutExtension(data.FilePath), keepUnderscore: true);
        var demoTarget = Path.Combine(o.CsgoFolder, demoName + ".dem");
        if (o.CopyDemo && !string.Equals(Path.GetFullPath(data.FilePath), Path.GetFullPath(demoTarget), StringComparison.Ordinal))
        {
            // Skip the (large) copy when the same demo is already there, so re-exporting is quick
            var alreadyThere = File.Exists(demoTarget) &&
                               new FileInfo(demoTarget).Length == new FileInfo(data.FilePath).Length;
            if (!alreadyThere)
                File.Copy(data.FilePath, demoTarget, overwrite: true);
        }

        // The keys are bound to +/- aliases: on PRESS it seeks (demo_gototick),
        // on RELEASE it sets the view (spec_player or spec_goto). CS2 ignores spec_player
        // if it comes on the same tick as demo_gototick, and cfg files have no 'wait' in CS2.
        // spec_player uses the controller's entity index, because spec_lock_to_accountid doesn't
        // work when watching your own demo (see cs-demo-manager issue #775).
        var n = highlights.Count;
        var steps = new List<PlaylistStep>();
        var bullets = highlights.Any(h => h.SelectedView.Kind == ViewKind.Bullet);

        if (o.IntroCamera != null)
            steps.Add(new PlaylistStep(o.IntroTick, CameraView(o.IntroCamera), $"[intro] {Sanitize(o.IntroLabel)}",
                o.IntroSeconds, $"Intro: {o.IntroLabel}"));

        for (var i = 0; i < n; i++)
        {
            var h = highlights[i];
            var selected = h.SelectedView;
            if (selected.Bullet is { } bullet)
            {
                var name = $"bullet camera {bullet.Label}";
                steps.AddRange(BulletCfg.Steps(bullet, h, h.EntityIndex > 0 ? FirstPerson(h.EntityIndex) : [], $"[{i + 1}/{n}] {Sanitize(h.Title)}  {name}", $"{h.Title}  {name}"));
                continue;
            }
            IReadOnlyList<PlaylistCut>? cuts = null;
            if (selected is { Kind: ViewKind.Cuts, Cuts: { Count: > 0 } views })
            {
                cuts = views.Skip(1).Select(c =>
                {
                    var (commands, name) = ViewOf(c.View, h, o);
                    return new PlaylistCut((c.Tick - h.StartTick) / (double)DemoAnalyzer.TickRate, commands,
                        name.Length > 0 ? name : "first-person");
                }).ToList();
                selected = views[0].View;
            }
            var (view, viewName) = ViewOf(selected, h, o);
            var cam = viewName.Length > 0 ? "  " + viewName : "";
            if (cuts is { Count: > 0 }) cam += $"  +{cuts.Count} cut{(cuts.Count > 1 ? "s" : "")}";
            var echo = $"[{i + 1}/{n}] {Sanitize(h.Title)}  {Sanitize(h.ClockRange.Replace("→", "-"))} ({h.Seconds:0}s){cam}";
            steps.Add(new PlaylistStep(h.StartTick, view, echo, h.Seconds, $"{h.Title}{cam}", h, Cuts: cuts));
        }

        // End screen: from just before the last round ends, so the win sound and the MVP music are heard
        // (also under the outro in auto-play), until the scoreboard; never past the end of the demo
        var lastRound = data.Rounds.LastOrDefault();
        var endTick = lastRound != null
            ? lastRound.EndTick - DemoAnalyzer.TickRate / 2
            : data.LastTick - 5 * DemoAnalyzer.TickRate;
        endTick = Math.Max(0, Math.Min(endTick, data.LastTick - DemoAnalyzer.TickRate));
        var demoLeft = (data.LastTick - endTick) / (double)DemoAnalyzer.TickRate;
        steps.Add(new PlaylistStep(endTick, Array.Empty<string>(), "[end] End screen",
            Math.Min(EndScreenSeconds + 3, Math.Max(1, demoLeft - 0.5)), "End screen", DemoSecondsLeft: demoLeft));

        var m = steps.Count;
        var blocks = StepBlocks(steps, demoName);
        var sb = new StringBuilder();
        sb.AppendLine($"// CS2 Highlights — {Path.GetFileName(data.FilePath)} ({data.MapName}), {n} clips");
        sb.AppendLine($"// Generated {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine();
        sb.AppendLine("spec_autodirector 0");
        sb.AppendLine($"bind \"{o.KeyNext}\" \"+hl_next\"");
        sb.AppendLine($"bind \"{o.KeyPrev}\" \"+hl_prev\"");
        sb.AppendLine($"bind \"{o.KeyReplay}\" \"+hl_cur\"");
        sb.AppendLine($"bind \"{o.KeyView}\" \"hl_view\"");
        sb.AppendLine($"bind \"{o.KeyCut}\" \"hl_cut\"");
        sb.AppendLine($"bind \"{o.KeyStop}\" \"{(bullets ? "+hl_stop" : "disconnect")}\"");
        sb.AppendLine($"bind \"{o.KeyPause}\" \"demo_pause\"");
        sb.AppendLine($"bind \"{o.KeyResume}\" \"demo_resume\"");
        sb.AppendLine("alias hl_view \"\"");
        sb.AppendLine("alias hl_cut_none \"\"");
        sb.AppendLine("alias hl_cut hl_cut_none");
        if (bullets) sb.Append(BulletCfg.Setup(demoName, o));
        sb.AppendLine("alias +hl_next +hl_1");
        sb.AppendLine("alias -hl_next -hl_1");
        var last = blocks.Count > 1 ? 1 : m; // the last clip is not loaded yet when there are more parts
        sb.AppendLine($"alias +hl_prev +hl_{last}");
        sb.AppendLine($"alias -hl_prev -hl_{last}");
        sb.AppendLine("alias +hl_cur +hl_1");
        sb.AppendLine("alias -hl_cur -hl_1");
        sb.AppendLine();

        sb.Append(blocks[0]);
        sb.AppendLine();
        sb.AppendLine("cl_drawhud 1");
        sb.AppendLine($"cl_draw_only_deathnotices {(o.CleanHud ? 1 : 0)}");
        sb.AppendLine($"spec_show_xray {(o.XRay ? 1 : 0)}");
        if (o.FlashOpacity is { } flash)
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"r_spectator_flashbang_opacity {Math.Clamp(flash, 0.2, 1):0.00}"));
        // 0 = demo controls hidden, 2 = full bar (default). Shift+F2 / demoui still shows them.
        sb.AppendLine($"demo_ui_mode {(o.HideDemoUi ? 0 : 2)}");
        sb.AppendLine("demo_timescale 1");
        sb.AppendLine($"echo CS2 Highlights: {n} clips. Press Auto-play in CS2 Highlights to play them.");
        if (bullets) sb.AppendLine($"fps_max {BulletCamera.Fps}"); // CS2 refuses this while a demo is open
        sb.AppendLine($"playdemo {demoName}");

        var cfgDir = Path.Combine(o.CsgoFolder, "cfg");
        Directory.CreateDirectory(cfgDir);
        File.WriteAllText(Path.Combine(cfgDir, CfgName + ".cfg"), sb.ToString(), new UTF8Encoding(false));
        for (var p = 1; p < blocks.Count; p++)
            File.WriteAllText(Path.Combine(cfgDir, PartName(demoName, p + 1) + ".cfg"),
                $"// CS2 Highlights - part {p + 1} of {CfgName}.cfg, loaded by it\n" + blocks[p], new UTF8Encoding(false));

        BulletCfg.WriteFiles(cfgDir, demoName, steps, o.OwnFpsMax);

        var saved = $"Saved: cfg/{CfgName}.cfg{(o.CopyDemo ? $" and {demoName}.dem" : "")}";
        var instructions = !bullets
            ? $"""
                {saved}

                1. Start CS2 and open the console (~)
                2. Type:  exec {CfgName}   and wait until the demo has loaded
                3. Press Auto-play… here, then Start, and click into CS2 before the countdown ends
                """
            : $"""
                {saved}

                1. Start CS2 and open the console (~). Is a demo open? Type:  disconnect   and wait for the main menu
                2. Type:  exec {CfgName}   and wait until the demo has loaded
                3. Press Auto-play… here, then Start, and click into CS2 before the countdown ends

                The bullet camera sets fps_max to {BulletCamera.Fps}. Auto-play puts it back to {o.OwnFpsMax} at the end.
                Did you stop it before that? Type in the main menu:  exec {BulletCfg.EndName}
                """;

        var entries = steps.Select((st, i) => new PlaylistEntry(
            st.Label, st.Seconds, st.Tick, i + 1, st.Echo[..(st.Echo.IndexOf(']') + 1)], st.Clip,
            st.DemoSecondsLeft, st.Cuts is { Count: > 0 } cuts ? cuts.Select(c => c.At).ToList() : null, st.Bullet, st.Flight)).ToList();
        return new ExportResult(instructions, entries);
    }

    /// <summary>The aliases of all steps, in parts that CS2 can load. Every part but the last loads the next one.</summary>
    private static List<string> StepBlocks(IReadOnlyList<PlaylistStep> steps, string demoName)
    {
        // The first part also has the binds and the settings, and every part ends with a line of text for the next
        const int room = MaxCfgBytes - 2_000;
        var m = steps.Count;
        var parts = new List<string>();
        var part = new StringBuilder();
        var bytes = 0;
        for (var i = 0; i < m; i++)
        {
            var step = StepAliases(steps, i, null, demoName);
            var size = Encoding.UTF8.GetByteCount(step);
            if (bytes > 0 && bytes + size > room)
            {
                // Rewrite the step before, so it loads the next part while its clip plays
                var before = StepAliases(steps, i - 1, null, demoName);
                part.Length -= before.Length;
                part.Append(StepAliases(steps, i - 1, PartName(demoName, parts.Count + 2), demoName));
                parts.Add(part.ToString());
                part.Clear();
                bytes = 0;
            }
            part.Append(step);
            bytes += size;
        }
        parts.Add(part.ToString());
        return parts;
    }

    private static string PartName(string demoName, int part) => $"{demoName}_part{part}";

    private static string StepAliases(IReadOnlyList<PlaylistStep> steps, int i, string? loadPart, string demoName)
    {
        var sb = new StringBuilder();
        var m = steps.Count;
        var step = steps[i];
        var idx = i + 1;
        var next = idx == m ? 1 : idx + 1;
        var prev = idx == 1 ? 1 : idx - 1;

        // Press: seek and pause, so nothing of the clip is lost while the key is held
        // and the game finishes seeking (it may move the camera for up to ~2 s).
        // After a bullet camera the speed and the picture are put back too.
        var bullets = steps.Any(s => s.Bullet != BulletRole.None);
        sb.AppendLine($"alias +hl_{idx} \"demo_gototick {step.Tick}; demo_pause{(bullets ? "; hl_normal" : "")}\"");
        if (step.Bullet != BulletRole.None) sb.Append(BulletCfg.StepLines(step, idx, demoName));

        // Store the view so it can be re-applied with KeyView without seeking
        sb.AppendLine($"alias hl_view_{idx} \"{string.Join("; ", step.View.Append($"echo [view {idx}]"))}\"");

        // Views inside the clip: each tap of KeyCut sets the next one and moves hl_cut on. The seconds are for auto-play.
        var cutCount = step.Cuts?.Count ?? 0;
        for (var c = 1; c <= cutCount; c++)
        {
            var cut = step.Cuts![c - 1];
            var nextCut = c == cutCount ? "hl_cut_none" : $"hl_cut_{idx}_{c + 1}";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"// cut {idx} at={cut.At:0.00} view={cut.Name}"));
            sb.AppendLine($"alias hl_view_{idx}_{c} \"{string.Join("; ", cut.View)}\"");
            sb.AppendLine($"alias hl_cut_{idx}_{c} \"{string.Join("; ", cut.View)}; alias hl_view hl_view_{idx}_{c}; alias hl_cut {nextCut}\"");
        }

        // Release: set view, resume playback and advance the chain
        var release = new List<string>(step.View);
        if (step.Bullet != BulletRole.Flight) release.Add("demo_resume"); // a flight starts while the demo stands still
        release.AddRange(
        [
            $"alias hl_view hl_view_{idx}",
            $"alias hl_cut {(cutCount > 0 ? $"hl_cut_{idx}_1" : step.Bullet == BulletRole.Flight ? $"hl_fly_{idx}" : "hl_cut_none")}",
            $"alias +hl_cur +hl_{idx}",
            $"alias -hl_cur -hl_{idx}",
            $"alias +hl_next +hl_{next}",
            $"alias -hl_next -hl_{next}",
            $"alias +hl_prev +hl_{prev}",
            $"alias -hl_prev -hl_{prev}"
        ]);
        if (loadPart != null) release.Add($"exec {loadPart}");
        release.Add($"echo {step.Echo}");
        sb.AppendLine($"alias -hl_{idx} \"{string.Join("; ", release)}\"");
        return sb.ToString();
    }

    /// <summary>The commands for a view, and its name for the echo line ("" = first-person on the clip's player).</summary>
    private static (IReadOnlyList<string> Commands, string Name) ViewOf(ViewOption v, Highlight h, ExportOptions o)
    {
        var player = v.EntityIndex > 0 ? v.EntityIndex : h.EntityIndex;
        return v switch
        {
            { Kind: ViewKind.Chase } when player > 0 => (ChaseView(player, o), "chase cam"),
            { Kind: ViewKind.Victim } when h.VictimEntityIndex > 0 =>
                (PlayerView(h.VictimEntityIndex, o), $"victim view {Sanitize(h.VictimName)}"),
            { Kind: ViewKind.Camera, Shot: { } shot } => (CameraView(shot), $"camera {Sanitize(shot.Spot.Name)}"),
            _ => (player > 0 ? PlayerView(player, o) : [], v.EntityIndex > 0 ? Sanitize(v.Label) : "")
        };
    }

    /// <summary>Fixed camera. Since the CS2 update of 2026-10-14 the demo free camera must be turned off, otherwise spec_goto is ignored.</summary>
    private static string[] CameraView(CameraShot cam) => ["cl_demo_freecam 0", cam.SpecGoto];

    /// <summary>
    /// First-person on a player, or – with <see cref="ExportOptions.ChaseCam"/> – the chase camera: the player is
    /// selected in first-person first (spec_player needs spec_mode set before it) and then switched to chase mode.
    /// </summary>
    private static string[] PlayerView(int entityIndex, ExportOptions o) =>
        o.ChaseCam
            ? [..FirstPerson(entityIndex), $"spec_mode {o.ChaseSpecMode}"]
            : FirstPerson(entityIndex);

    /// <summary>Chase camera on a player, chosen per clip in the view dropdown.</summary>
    private static string[] ChaseView(int entityIndex, ExportOptions o) =>
        [..FirstPerson(entityIndex), $"spec_mode {o.ChaseSpecMode}"];

    /// <summary>
    /// Same order as CS Demo Manager: spec_mode 1 leaves the free camera that spec_goto set, cl_demo_freecam 1
    /// gives the demo camera back, and spec_player may be ignored if spec_mode is not set first.
    /// </summary>
    private static string[] FirstPerson(int entityIndex) =>
        ["spec_mode 1", "cl_demo_freecam 1", $"spec_player {entityIndex}"];

    /// <summary>The CS2 console dislikes quotes, semicolons and non-ASCII characters (e.g. æøå) inside an alias.</summary>
    private static string Sanitize(string s, bool keepUnderscore = false)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            switch (c)
            {
                case 'æ': sb.Append("ae"); break;
                case 'ø': sb.Append("oe"); break;
                case 'å': sb.Append("aa"); break;
                case 'Æ': sb.Append("AE"); break;
                case 'Ø': sb.Append("OE"); break;
                case 'Å': sb.Append("AA"); break;
                case '—': sb.Append('-'); break;
                default:
                    if (keepUnderscore)
                        sb.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_');
                    else if (c < 128 && c is not ('"' or ';' or '\'' or '\\'))
                        sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }
}
