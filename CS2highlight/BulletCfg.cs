using System.Globalization;
using System.Text;

namespace CS2highlight;

/// <summary>
/// The bullet camera in the playlist cfg. A flight is a file of its own that CS2 runs over time (exec_async, which needs
/// sv_cheats 1), one line per frame, started with the key for the next view. Measured in CS2 (Dec 2026):
///
///  - fps_max must be locked, because the frame rate is the speed. CS2 refuses to change it while a demo is open.
///  - While the demo stands still, the picture follows the camera once per tick x demo_timescale: 0.5 gives a jerky 32
///    pictures per second, 4 gives all of them.
///  - The hit is seen when the demo reaches the kill's tick, without delay.
///  - The first free camera after first-person points the wrong way until the demo has played, so a flight needs a warm-up.
/// </summary>
internal static class BulletCfg
{
    public const string EndName = Cs2Exporter.CfgName + "_end";

    /// <summary>demo_timescale after the hit, and while the demo stands still.</summary>
    private const float SlowMotion = 0.5f, Standing = 4;

    /// <summary>The warm-up plays the demo from this many ticks before the kill.</summary>
    private const int WarmUpTicks = 640;

    /// <summary>Lines in the file that measures the frame rate: two seconds at the right rate.</summary>
    public const int TestLines = 2 * BulletCamera.Fps;

    /// <summary>The demo waits this many ticks before the kill.</summary>
    private const int TicksBefore = 3;

    /// <summary>
    /// The kill comes this many seconds after the bullet is at the victim. The page in OBS is a little behind the game, 0 to
    /// 0.15 s in a recording (Dec 2026), and nobody may fall before he is hit.
    /// </summary>
    public const double KillAfterHit = 0.13;

    /// <summary>
    /// The steps that show a clip with the bullet camera: the shooter's own view until the shot, a warm-up that is not
    /// recorded, and the flight. The recording is paused between them, so in the film the flight follows right after the shot.
    /// </summary>
    /// <param name="firstPerson">The commands for the shooter's own view.</param>
    public static IEnumerable<PlaylistStep> Steps(BulletView bullet, Highlight clip, IReadOnlyList<string> firstPerson, string echo, string label)
    {
        var before = (int)Math.Round((AutoPlayTiming.ResumeAfter + BulletCamera.SecondsBefore) * DemoAnalyzer.TickRate);
        yield return new PlaylistStep(Math.Max(1, bullet.Kill.Tick - TicksBefore - before), firstPerson,
            echo[..(echo.IndexOf(']') + 1)] + " first-person until the shot", BulletCamera.SecondsBefore,
            $"{clip.Title}  first-person until the shot", clip, Bullet: BulletRole.Before);
        var view = View(bullet.Steps[0]);
        yield return new PlaylistStep(Math.Max(1, bullet.Kill.Tick - WarmUpTicks), view, "[bullet] getting ready", 0,
            "Bullet camera: getting ready (not recorded)", Bullet: BulletRole.WarmUp);
        yield return new PlaylistStep(bullet.Kill.Tick - TicksBefore, [..view, F($"demo_timescale {Standing:0.00}"), "hl_look"],
            echo, bullet.Seconds, label, clip, Bullet: BulletRole.Flight, Flight: bullet);
    }

    /// <summary>
    /// For the main cfg. The first two taps of the key for the next view measure the frame rate (sv_cheats must be on
    /// before exec_async is sent).
    /// </summary>
    public static string Setup(string demoName, ExportOptions o) => $"""
        // Bullet camera: frame rate test, blurred background, and back to normal
        alias hl_cut hl_test_1
        alias hl_test_1 "sv_cheats 1; alias hl_cut hl_test_2"
        alias hl_test_2 "exec_async {TestName(demoName)}; alias hl_cut hl_cut_none"
        alias hl_look "cl_draw_only_deathnotices 1; spec_show_xray 0; r_dof_override 1; r_dof_override_near_blurry -100; r_dof_override_near_crisp 0; r_dof_override_far_crisp 120; r_dof_override_far_blurry 300"
        alias hl_normal "demo_timescale 1; r_dof_override 0; cl_draw_only_deathnotices {(o.CleanHud ? 1 : 0)}; spec_show_xray {(o.XRay ? 1 : 0)}"
        alias +hl_stop "demo_timescale 1; r_dof_override 0; disconnect"
        alias -hl_stop "exec {EndName}"

        """;

    /// <summary>The lines before the step's own aliases. The comment is for auto-play when it reads the file.</summary>
    public static string StepLines(PlaylistStep step, int idx, string demoName) =>
        F($"// bullet {idx} {step.Bullet.ToString().ToLowerInvariant()} seconds={step.Seconds:0.00}\n") +
        (step.Bullet == BulletRole.Flight ? $"alias hl_fly_{idx} \"exec_async {FlightName(demoName, idx)}\"\n" : "");

    /// <summary>The flights, the frame rate test and the clean-up file. Removes the flights of the last export of this demo.</summary>
    public static void WriteFiles(string cfgDir, string demoName, IReadOnlyList<PlaylistStep> steps, string ownFpsMax)
    {
        foreach (var old in Directory.GetFiles(cfgDir, demoName + "_fly*.cfg")) File.Delete(old);
        var flights = steps.Select((s, i) => (Step: s, Index: i + 1)).Where(x => x.Step.Bullet == BulletRole.Flight).ToList();
        if (flights.Count == 0) return;

        void Write(string name, string text) => File.WriteAllText(Path.Combine(cfgDir, name + ".cfg"), text, new UTF8Encoding(false));
        foreach (var (step, index) in flights) Write(FlightName(demoName, index), Flight(step.Flight!));

        // "demo_goto" without a number makes CS2 write its tick in console.log, so auto-play sees when a file starts and ends
        var still = SpecGoto(flights[0].Step.Flight!.Steps[0]);
        Write(TestName(demoName), "demo_goto\n" + string.Concat(Enumerable.Repeat(still + "\n", TestLines)) + "demo_goto\n");
        Write(EndName, $"""
            // CS2 Highlights - after a playlist with bullet cameras. Run it in the main menu.
            demo_timescale 1
            r_dof_override 0
            sv_cheats 0
            fps_max {ownFpsMax}

            """);
    }

    /// <summary>One camera position per line. The demo starts just before the bullet arrives, so the victim falls right after it.</summary>
    private static string Flight(BulletView view)
    {
        var last = view.Steps.Count - 1;
        var resume = view.HitStep + (int)Math.Round((KillAfterHit - TicksBefore / SlowMotion / DemoAnalyzer.TickRate) * BulletCamera.Fps);
        var sb = new StringBuilder("demo_goto\n");
        for (var i = 1; i <= last; i++)
        {
            sb.Append(SpecGoto(view.Steps[i])).Append('\n');
            if (i == resume) sb.Append(F($"demo_timescale {SlowMotion:0.00}; demo_resume\n"));
        }
        return sb.Append("demo_goto\n").ToString();
    }

    private static string FlightName(string demoName, int idx) => $"{demoName}_fly{idx}";
    private static string TestName(string demoName) => $"{demoName}_flytest";

    private static string[] View(CameraPose p) => ["cl_demo_freecam 0", SpecGoto(p)];

    private static string SpecGoto(CameraPose p) => F($"spec_goto {p.Pos.X:0.00} {p.Pos.Y:0.00} {p.Pos.Z:0.00} {p.Pitch:0.00} {p.Yaw:0.00}");

    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
