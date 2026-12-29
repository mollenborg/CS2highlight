using System.Diagnostics;
using System.Net.WebSockets;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace CS2highlight;

/// <summary>
/// Plays the whole playlist automatically by "pressing" keys in CS2, using CS2's console log
/// (game/csgo/console.log, written when CS2 runs with -condebug) to know what the game is doing:
///
///  1. Press numpad +            → demo_gototick (the seek runs over several frames)
///  2. Wait for "Demo Skipping finished at tick N" in the log, then a short settle time
///  3. Release numpad +          → the view is set, playback resumes, the chain advances
///  4. Tap numpad 5 a few times  → re-apply the view (CS2 may move the camera after a seek)
///  5. Wait the clip length – tapping numpad / where a clip changes view – then the next step
///
/// A bullet camera (see <see cref="BulletCfg"/>) starts while the demo stands still: numpad / makes CS2 fly the camera,
/// and the log shows when it has arrived. The frame rate decides the speed, so it is measured before anything is recorded.
///
/// If no console log is found it falls back to fixed timing.
/// </summary>
public partial class AutoPlayWindow : Window
{
    private readonly IReadOnlyList<PlaylistEntry> _entries;
    private readonly string[] _logCandidates;
    /// <summary>The overlay is only shown on clips of these players (none given = every clip).</summary>
    private readonly HashSet<string> _focusKeys;
    private CancellationTokenSource? _cts;

    // OBS remote control (null = disabled)
    private ObsClient? _obs;
    private bool _obsPaused;
    private bool _obsStartedByUs;
    private bool _obsCannotPause; // OBS accepted PauseRecord but did not pause – stop trying
    /// <summary>OBS was not recording: the recording is started at the first "resume", i.e. when the first thing
    /// to record (the intro page or the first clip) is on screen, so nothing else ends up at the start of the film.</summary>
    private bool _obsNeedsStart;

    /// <summary>OBS Browser sources showing our pages, by page (found via the WebSocket at the start).</summary>
    private Dictionary<PageKind, List<string>> _obsPages = new();

    private bool HasBullets => _entries.Any(e => e.Bullet != BulletRole.None);

    /// <summary>When CS2 answered "demo_goto" (the first and last line of a flight and of the frame rate test).</summary>
    private readonly List<DateTime> _tickAnswers = [];

    /// <summary>Seconds after resuming when the view is re-applied.</summary>
    private static readonly double[] ReapplyAfterResume = [0.25, 0.7, 1.5];

    /// <summary>Longest a seek may take before we give up waiting for it.</summary>
    private const double SeekTimeoutSeconds = 20;

    /// <summary>Hold time used when there is no console log to read.</summary>
    private const double FallbackHoldSeconds = 2.5;

    public AutoPlayWindow() : this([], [], []) { }

    public AutoPlayWindow(IReadOnlyList<PlaylistEntry> entries, string[] logCandidates,
        IReadOnlyCollection<string> focusKeys, string cfgName = Cs2Exporter.CfgName)
    {
        InitializeComponent();
        // The cfg that runs in CS2 must be the one these steps come from
        HelpText.Text = HelpText.Text?.Replace($"exec {Cs2Exporter.CfgName}", $"exec {cfgName}");
        Title += $" – {cfgName}.cfg";
        _entries = entries;
        _logCandidates = logCandidates;
        _focusKeys = focusKeys.ToHashSet();
        var total = entries.Sum(e => e.Seconds);
        TotalText.Text = $"{entries.Count} steps · approx. {total / 60:0.0} min of footage";
        WebText.Text = WebPlan();
        UiSettings.Load(this);
        Closing += (_, _) =>
        {
            _cts?.Cancel();
            UiSettings.Save(this);
        };
    }

    private async void Start_Click(object? sender, RoutedEventArgs e)
    {
        if (_entries.Count == 0) return;

        UiSettings.Save(this);
        _cts = new CancellationTokenSource();
        (_soundChecked, _muteGame) = (false, false);
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        var settle = (double)(HoldBox.Value ?? 0.3m);
        var countdown = (int)(CountdownBox.Value ?? 5m);
        var reapply = ReapplyBox.IsChecked == true;
        var resumeAfter = (double)(ResumeBox.Value ?? 1.7m);
        var started = false; // nothing has been sent to CS2 yet

        try
        {
            // Made before the countdown: the desktop needs a moment to find a new (virtual) keyboard
            using var keys = KeySender.Create(Log);
            if (ObsBox.IsChecked == true) await ConnectObsAsync(_cts.Token);
            started = true;
            await RunAsync(keys, settle, countdown, reapply, resumeAfter, _cts.Token);
            await FinishObsAsync();

            // The recording is done: stop the demo in CS2 (numpad . = disconnect, bound in cs2hl.cfg)
            if (HasBullets) await StopAndUnlockAsync(keys);
            else await keys.TapAsync(GameKey.NumpadDel);
            Log("Demo stopped in CS2 (numpad . → disconnect).");
            StepText.Text = _obs != null && _obsStartedByUs
                ? "Done – the recording has been stopped."
                : "Done – stop the recording in OBS.";
        }
        catch (OperationCanceledException)
        {
            StepText.Text = "Stopped." + (HasBullets ? $" {UnlockHint}" : "");
            await FinishObsAsync();
        }
        catch (Exception ex)
        {
            StepText.Text = "Error: " + ex.Message;
            Log("Error: " + ex.Message);
            if (HasBullets && started) Log(UnlockHint);
            await FinishObsAsync();
        }
        finally
        {
            if (OverlayServer.Shared.IsRunning) OverlayServer.Shared.Hide();
            OverlayServer.Shared.ClearFlight();
            await UnmuteGameAsync();
            if (_obs != null) await _obs.DisposeAsync();
            _obs = null;
            StartButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            StepProgress.Value = 0;
        }
    }

    private void Stop_Click(object? sender, RoutedEventArgs e) => _cts?.Cancel();

    // ---------- Web pages (intro / overlay / outro, see the Web / OBS tab) ----------

    /// <summary>What the web server will show during the run, for the info line.</summary>
    private static string WebPlan()
    {
        var web = OverlayServer.Shared;
        if (!web.IsRunning) return "Web pages: the web server is not running (Web / OBS tab) – no intro, overlay or outro.";
        var s = web.Settings;
        var parts = new List<string>();
        if (s.IntroInAutoPlay) parts.Add($"intro {s.IntroSeconds:0} s");
        if (s.OverlayInAutoPlay) parts.Add("overlay on the focus players' clips");
        if (s.BulletDraw) parts.Add("the bullet in the bullet camera");
        if (s.OutroInAutoPlay) parts.Add($"outro {s.OutroSeconds:0} s over the end of the match (with its sound)");
        return parts.Count > 0 ? "Web pages: " + string.Join(", ", parts) + "." : "Web pages: none selected (Web / OBS tab).";
    }

    /// <summary>
    /// Shows the intro or outro page and records it for its configured time: the recording is paused while the
    /// page loads and fades in, then runs for the page's time, then is paused again before the page is hidden.
    /// </summary>
    /// <param name="pauseAfter">Pause and hide afterwards. False for the outro: the recording is stopped right after,
    /// with the page still on, and stopping from a running recording is what OBS handles best.</param>
    private async Task RecordWebPageAsync(PageKind kind, double seconds, CancellationToken ct, bool pauseAfter = true)
    {
        var web = OverlayServer.Shared;
        await PauseObsAsync(ct);
        web.Show(kind, seconds + 2, startSound: false); // a little longer than recorded, so it never fades out on camera
        StepText.Text = $"{kind} page ({seconds:0} s)";

        // Wait until the page in OBS has reloaded and is visible, then give it time to fade in
        var page = kind.ToString().ToLowerInvariant();
        if (await ConfirmPageAsync(kind, 3, ct))
            Log($"{kind} page is showing in OBS – recording it for {seconds:0} s.");
        else
            Log($"Check the Browser source {web.LocalUrl}/{page} in OBS (no ?preview=1, eye icon on, above the game capture). Recording anyway.");
        await Task.Delay(900, ct);

        await ResumeObsAsync(ct);
        web.StartSound(); // the page picks it up within 1/4 s
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            StepProgress.Value = Math.Min(1, sw.Elapsed.TotalSeconds / seconds);
            await Task.Delay(30, ct);
        }
        StepProgress.Value = 1;

        if (!pauseAfter) return;
        await PauseObsAsync(ct);
        web.Hide();
    }

    /// <summary>
    /// Finds the Browser sources in OBS that show our pages and reloads them (no cache), so OBS runs the newest
    /// page and script. Logs sources that point at a preview address.
    /// </summary>
    private async Task FindAndRefreshObsPagesAsync(CancellationToken ct)
    {
        _obsPages = new();
        if (_obs == null) return;
        var web = OverlayServer.Shared;
        try
        {
            foreach (var (name, url) in await _obs.GetBrowserSourcesAsync(ct))
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Port != web.Port) continue;
                if (!Enum.TryParse<PageKind>(uri.AbsolutePath.Trim('/'), true, out var kind)) continue;
                if (uri.Query.Contains("preview", StringComparison.OrdinalIgnoreCase))
                    Log($"WARNING: OBS source '{name}' uses {url} – remove ?preview=1, otherwise it is always on.");
                if (!_obsPages.TryGetValue(kind, out var names)) _obsPages[kind] = names = new List<string>();
                names.Add(name);
                await _obs.RefreshBrowserSourceAsync(name, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log("OBS: could not list/refresh Browser sources: " + ex.Message);
            return;
        }

        foreach (var kind in Enum.GetValues<PageKind>())
            Log(_obsPages.TryGetValue(kind, out var n)
                ? $"OBS Browser source for {kind}: {string.Join(", ", n.Select(x => $"'{x}'"))} (reloaded)"
                : $"No OBS Browser source shows {web.LocalUrl}/{kind.ToString().ToLowerInvariant()}.");
    }

    /// <summary>
    /// Waits for a page in OBS to confirm it is showing; if it does not, reloads its Browser source via OBS and
    /// waits once more. Logs what happened.
    /// </summary>
    private async Task<bool> ConfirmPageAsync(PageKind kind, double seconds, CancellationToken ct)
    {
        var web = OverlayServer.Shared;
        if (await web.WaitForPageAsync(kind, seconds, ct)) return true;

        Log($"The {kind} page in OBS did not confirm ({web.PageContact(kind)}){(web.LastError is { } e ? $" – page error: {e}" : "")}.");
        if (_obs != null && _obsPages.TryGetValue(kind, out var names))
        {
            foreach (var n in names)
            {
                try { await _obs.RefreshBrowserSourceAsync(n, ct); }
                catch (ObsRequestException ex) { Log("OBS: " + ex.Message); }
            }
            Log($"Reloaded the OBS source{(names.Count > 1 ? "s" : "")} {string.Join(", ", names)} – waiting again.");
            if (await web.WaitForPageAsync(kind, 4, ct))
            {
                Log($"The {kind} page is showing now.");
                return true;
            }
        }
        Log($"WARNING: the {kind} page is still not confirmed – continuing without it.");
        return false;
    }

    // ---------- OBS ----------

    private async Task ConnectObsAsync(CancellationToken ct)
    {
        var host = string.IsNullOrWhiteSpace(ObsHostBox.Text) ? "localhost" : ObsHostBox.Text.Trim();
        var port = (int)(ObsPortBox.Value ?? 4455m);
        _obs = new ObsClient();
        try
        {
            await _obs.ConnectAsync(host, port, ObsPasswordBox.Text, ct);
        }
        catch (WebSocketException ex)
        {
            throw new InvalidOperationException($"Could not connect to OBS at {host}:{port} ({ex.Message}). Is OBS open, and is the WebSocket server " +
                "enabled with the same port (OBS → Tools → WebSocket Server Settings)? To play without recording, untick 'Control OBS'.", ex);
        }
        Log($"Connected to OBS at {host}:{port}.");

        var (active, paused) = await _obs.GetRecordStatusAsync(ct);
        _obsStartedByUs = false;
        _obsCannotPause = false;
        if (!active)
        {
            if (ObsAutoStartBox.IsChecked != true)
                throw new InvalidOperationException("OBS is not recording – start the recording or enable automatic start.");
            // Started later, when the first thing to record is on screen
            _obsNeedsStart = true;
            _obsPaused = true;
            Log("OBS is ready – the recording starts with the first page/clip.");
            return;
        }
        _obsNeedsStart = false;
        _obsPaused = paused;
        await PauseObsAsync(ct); // stay paused until the first clip is ready
    }

    /// <summary>
    /// Pauses the recording and checks that OBS really paused. OBS errors never stop the auto-play;
    /// they are logged and the clip plays on (just without cutting the transition).
    /// </summary>
    private async Task PauseObsAsync(CancellationToken ct)
    {
        if (_obs == null || _obsPaused || _obsCannotPause) return;
        try
        {
            await _obs.RequestAsync("PauseRecord", ct);
        }
        catch (ObsRequestException ex) when (ex.Code == 502) // already paused
        {
        }
        catch (ObsRequestException ex)
        {
            Log("OBS: " + ex.Message);
            return;
        }

        // Verify – some recording setups accept the request but cannot pause
        var (active, paused) = await _obs.GetRecordStatusAsync(ct);
        if (!active)
        {
            Log("OBS is not recording.");
            return;
        }
        if (!paused)
        {
            await Task.Delay(300, ct); // give OBS a moment and check once more
            (_, paused) = await _obs.GetRecordStatusAsync(ct);
        }
        if (!paused)
        {
            _obsCannotPause = true;
            Log("OBS did NOT pause the recording. Pausing is not possible with this OBS output setup – " +
                "check Settings → Output → Recording: 'Recording Quality' must not be 'Same as stream', " +
                "and the recording type must be Standard (not Custom Output/FFmpeg). Continuing without pausing.");
            return;
        }

        _obsPaused = true;
        Log("OBS paused.");
    }

    private async Task ResumeObsAsync(CancellationToken ct)
    {
        if (_obs == null || !_obsPaused) return;
        if (_obsNeedsStart)
        {
            await StartRecordingAsync(ct);
            return;
        }
        try
        {
            await _obs.RequestAsync("ResumeRecord", ct);
            Log("OBS recording.");
        }
        catch (ObsRequestException ex) when (ex.Code == 503) // was not paused after all
        {
            Log("OBS was not paused (503) – continuing.");
        }
        catch (ObsRequestException ex)
        {
            Log("OBS: " + ex.Message);
        }
        _obsPaused = false;
    }

    /// <summary>Starts the recording and waits until OBS reports it running, so timing counts from the real start.</summary>
    private async Task StartRecordingAsync(CancellationToken ct)
    {
        if (_obs == null) return;
        try
        {
            await _obs.RequestAsync("StartRecord", ct);
        }
        catch (ObsRequestException ex) when (ex.Code == 500) // already running
        {
        }
        _obsNeedsStart = false;
        _obsStartedByUs = true;
        _obsPaused = false;
        for (var i = 0; i < 30; i++)
        {
            var (active, _) = await _obs.GetRecordStatusAsync(ct);
            if (active) break;
            await Task.Delay(100, ct);
        }
        Log("OBS recording started.");
    }

    /// <summary>At the end (or when stopped): stop the recording if we started it, otherwise leave it paused.</summary>
    private async Task FinishObsAsync()
    {
        if (_obs == null || !_obs.IsOpen) return;
        if (_obsNeedsStart)
        {
            Log("The recording was never started.");
            return;
        }
        try
        {
            if (_obsStartedByUs || ObsAutoStartBox.IsChecked == true)
            {
                // OBS can hang in "Stopping recording…" when StopRecord arrives while the recording is paused,
                // so resume first (a fraction of a second of footage) and stop from a running recording.
                var (active, paused) = await _obs.GetRecordStatusAsync(CancellationToken.None);
                if (active && paused)
                {
                    await _obs.RequestAsync("ResumeRecord", CancellationToken.None);
                    _obsPaused = false;
                    await Task.Delay(300);
                }

                if (active)
                {
                    await _obs.RequestAsync("StopRecord", CancellationToken.None);
                    _obsStartedByUs = true;
                    Log(await WaitForStopAsync() ? "OBS recording stopped." : "OBS is still stopping the recording – check OBS.");
                }
                else
                {
                    Log("OBS was not recording.");
                }
            }
            else
            {
                await PauseObsAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            Log("OBS: " + ex.Message);
        }
    }

    private async Task<bool> WaitForStopAsync()
    {
        if (_obs == null) return false;
        for (var i = 0; i < 30; i++)
        {
            var (active, _) = await _obs.GetRecordStatusAsync(CancellationToken.None);
            if (!active) return true;
            await Task.Delay(500);
        }
        return false;
    }

    private void ClearLog_Click(object? sender, RoutedEventArgs e) => LogBox.Text = "";

    /// <summary>Shows where the console log is looked for, whether it exists and its last lines.</summary>
    private void CheckLog_Click(object? sender, RoutedEventArgs e)
    {
        var log = new ConsoleLogTail(_logCandidates);
        log.Start();

        Log("Looking for the console log in:");
        foreach (var c in log.Candidates)
            Log($"  {(File.Exists(c) ? "found  " : "missing")}  {c}");

        if (log.Path == null)
        {
            Log("No console log found. In Steam: CS2 → Properties → Launch options, add  -condebug  and restart CS2.");
            return;
        }

        var age = DateTime.Now - File.GetLastWriteTime(log.Path);
        Log($"Using {log.Path} (last written {age.TotalSeconds:0} s ago). Last lines:");
        foreach (var line in log.LastLines(8))
            Log("  CS2 │ " + line);
    }

    private const int MaxLogLines = 500;

    private void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.f}  {message}";
        var text = string.IsNullOrEmpty(LogBox.Text) ? line : LogBox.Text + "\n" + line;

        // Keep the box from growing forever
        var lines = text.Split('\n');
        if (lines.Length > MaxLogLines) text = string.Join('\n', lines[^MaxLogLines..]);

        LogBox.Text = text;
        LogBox.CaretIndex = text.Length;
    }

    private static bool IsInteresting(string line) =>
        line.Contains("Demo Skipping") ||
        line.Contains("[view ") ||
        line.Contains("[Console]") ||
        line.Contains("Unknown command") ||
        (line.Contains("error", StringComparison.OrdinalIgnoreCase) && !line.Contains("error texture"));

    private async Task RunAsync(IKeySender keys, double settle, int countdown, bool reapply, double resumeAfter,
        CancellationToken ct)
    {
        var log = new ConsoleLogTail(_logCandidates);
        log.LineRead += line =>
        {
            if (line.Contains("Currently playing")) _tickAnswers.Add(DateTime.UtcNow);
            if (IsInteresting(line)) Log("  CS2 │ " + line);
        };
        log.Start();
        LogText.Text = log.Path != null
            ? $"Console log: {log.Path}"
            : "Console log not found – add -condebug to CS2's launch options and restart CS2.";
        Log(log.Path != null ? $"Reading console log {log.Path}" : "Console log not found yet – will keep looking.");

        for (var s = countdown; s > 0; s--)
        {
            StepText.Text = $"Click into CS2 … starting in {s}";
            await Task.Delay(1000, ct);
        }

        if (HasBullets) await CheckFrameRateAsync(keys, log, ct);

        var web = OverlayServer.Shared;
        var webSettings = web.Settings;
        var useWeb = web.IsRunning;
        if (useWeb)
        {
            // Reload our Browser sources in OBS, so they run the newest page, and give them a moment
            await FindAndRefreshObsPagesAsync(ct);
            for (var w = 0; w < 30 && web.ConnectedPages().Count < _obsPages.Count; w++)
                await Task.Delay(100, ct);

            // Which pages are open in OBS right now (they check in 4 times a second)
            var connected = web.ConnectedPages();
            var wanted = new List<PageKind>();
            if (webSettings.IntroInAutoPlay) wanted.Add(PageKind.Intro);
            if (webSettings.BulletDraw && HasBullets && _entries.All(e => e.Flight == null))
                Log("NOTE: this playlist was opened from a file, so the bullet is not drawn. Create the playlist again to get it.");
            if (webSettings.OverlayInAutoPlay || (webSettings.BulletDraw && _entries.Any(e => e.Flight != null))) wanted.Add(PageKind.Overlay);
            if (webSettings.OutroInAutoPlay) wanted.Add(PageKind.Outro);
            var missing = wanted.Where(k => !connected.Contains(k)).ToList();
            Log(missing.Count == 0
                ? $"OBS pages connected: {string.Join(", ", connected)}."
                : $"WARNING: not open in OBS: {string.Join(", ", missing)} (connected: {(connected.Count > 0 ? string.Join(", ", connected) : "none")}).");
        }

        if (useWeb && webSettings.IntroInAutoPlay)
        {
            // The demo is paused under the intro, so no game sound is recorded; it resumes before the first seek
            await keys.TapAsync(GameKey.NumpadMultiply);
            Log("Demo paused for the intro.");
            await RecordWebPageAsync(PageKind.Intro, webSettings.IntroSeconds, ct);
            await PauseObsAsync(ct);
            await keys.TapAsync(GameKey.Numpad0);
            Log("Demo resumed.");
        }

        var clipCount = _entries.Where(e => e.Clip != null).Select(e => e.Clip).Distinct().Count(); // a bullet camera has two steps with its clip
        Task<bool>? overlayCheck = null;
        var clipNo = 0;
        var outroDone = false;
        var plainTold = false;

        var useLog = true;
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var outroHere = useWeb && webSettings.OutroInAutoPlay && entry.EchoKey == "[end]";
            StepText.Text = $"[{i + 1}/{_entries.Count}] {entry.Label}";
            Log($"Step {i + 1}/{_entries.Count}: {entry.Label} – seeking to tick {entry.Tick}");
            await PauseObsAsync(ct);
            await UnmuteGameAsync();
            web.ClearFlight();

            if (useWeb)
            {
                if (entry.Clip != null && !_entries.Take(i).Any(e => e.Clip == entry.Clip)) clipNo++;
                if (entry.Flight is { } flight && webSettings.BulletDraw)
                    web.ArmFlight(BulletOverlay.Data(flight, entry.Clip?.PlayerName ?? ""));
                if (outroHere)
                {
                    // The outro goes on while the recording is paused and the demo seeks, so the end of the match
                    // can be recorded from the first frame after the seek (it is hidden when the run ends)
                    web.Show(PageKind.Outro, webSettings.OutroSeconds + SeekTimeoutSeconds + 5, startSound: false);
                    overlayCheck = web.WaitForPageAsync(PageKind.Outro, 3, ct);
                }
                else if (webSettings.OverlayInAutoPlay && entry.Clip != null &&
                    (_focusKeys.Count == 0 || _focusKeys.Contains(entry.Clip.PlayerKey)))
                {
                    web.ShowClip(OverlayClip.From(entry.Clip, clipNo, clipCount));
                    overlayCheck = web.WaitForPageAsync(PageKind.Overlay, 3, ct);
                }
                else
                {
                    web.Hide();
                }
            }
            var seekTimer = Stopwatch.StartNew();

            // 1-3: seek, wait for it to finish, release
            keys.Press(GameKey.NumpadPlus);
            try
            {
                if (useLog)
                {
                    var finished = await log.WaitForAsync(
                        l => l.Contains($"Demo Skipping finished at tick {entry.Tick}"), SeekTimeoutSeconds, ct);
                    if (!finished && log.Path == null)
                    {
                        useLog = false; // no log at all: fall back to fixed timing from now on
                        LogText.Text = "No console log found – using fixed timing.";
                        Log("No console log found – switching to fixed timing.");
                    }
                    else if (!finished)
                    {
                        LogText.Text = $"Seek to tick {entry.Tick} not confirmed in the log – continuing.";
                        Log($"Seek NOT confirmed after {seekTimer.Elapsed.TotalSeconds:0.0} s – continuing anyway.");
                    }
                    else
                    {
                        LogText.Text = $"Console log: {log.Path}";
                        Log($"Seek finished after {seekTimer.Elapsed.TotalSeconds:0.0} s.");
                    }
                    await Task.Delay(TimeSpan.FromSeconds(settle), ct);
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(FallbackHoldSeconds), ct);
                }

                // The overlay reloaded during the seek; if not, reload its OBS source while the key is still held
                // (the recording is paused and the clip has not started yet)
                if (overlayCheck != null)
                {
                    if (!await overlayCheck)
                        await ConfirmPageAsync(outroHere ? PageKind.Outro : PageKind.Overlay, 0.1, ct);
                    overlayCheck = null;
                }
            }
            finally
            {
                keys.Release(GameKey.NumpadPlus);
            }
            var released = Stopwatch.StartNew();
            if (entry.Bullet == BulletRole.Before)
            {
                await PlayUntilShotAsync(released, keys, reapply, ct);
                continue;
            }
            if (entry.Bullet == BulletRole.WarmUp)
            {
                await Task.Delay(1000, ct); // the demo must play a little with a free camera
                continue;
            }
            if (entry.Bullet == BulletRole.Flight)
            {
                if (useWeb && entry.Flight != null && webSettings.BulletDraw && !await web.WaitForFlightPageAsync(3, ct))
                    Log("WARNING: the overlay page in OBS is not ready – the bullet may be missing in this clip.");
                await PlayFlightAsync(entry, keys, log, reapply, ct);
                if (useWeb && web.PlainBullet && !plainTold)
                {
                    plainTold = true;
                    Log("NOTE: OBS draws the page without the graphics card, so the bullet is a simple one. Turn on 'Browser source hardware acceleration' in OBS (Settings → Advanced) and restart OBS.");
                }
                continue;
            }

            if (entry.Cuts is { Count: > 0 } cuts)
                Log($"View changes at {string.Join(" / ", cuts.Select(c => c.ToString("0.0")))} s.");
            Log($"Released – playing {entry.Seconds:0.0} s{(reapply ? $", re-applying view at {string.Join(" / ", ReapplyAfterResume)} s" : "")}.");

            // The outro is shown over the end of the match, so the game's own end sound is recorded with it
            if (outroHere)
            {
                await RecordOutroOverDemoAsync(entry, keys, webSettings.OutroSeconds, ct);
                outroDone = true;
                continue;
            }

            // 4-5: play the clip, re-applying the view a couple of times
            await PlayClipAsync(entry, keys, log, useLog, reapply, resumeAfter, ct);
        }

        if (useWeb)
        {
            web.Hide();
            if (webSettings.OutroInAutoPlay && !outroDone)
            {
                // No end screen in the playlist: pause the demo (stopping it would start the menu music)
                await PauseObsAsync(ct);
                await keys.TapAsync(GameKey.NumpadMultiply);
                Log("Demo paused for the outro.");
                await RecordWebPageAsync(PageKind.Outro, webSettings.OutroSeconds, ct, pauseAfter: false);
            }
        }
    }

    /// <summary>
    /// The outro over the end screen: the demo has just been sought to the end of the last round and plays on under
    /// the page, so the win sound and the MVP music are recorded. The demo is paused before it runs out (the end of
    /// a demo sends CS2 back to the menu and its music); the outro then stays on, silent, for the rest of its time.
    /// </summary>
    private async Task RecordOutroOverDemoAsync(PlaylistEntry entry, IKeySender keys, double seconds,
        CancellationToken ct)
    {
        var web = OverlayServer.Shared;
        // The page was put on (and has faded in) during the seek; the demo has just started playing
        StepText.Text = $"Outro over the end screen ({seconds:0} s)";
        await ResumeObsAsync(ct);
        web.StartSound(); // an outro sound from the Web tab plays on top of the game sound, if one is chosen
        var playFor = entry.DemoSecondsLeft > 0 ? entry.DemoSecondsLeft - 0.8 : seconds;
        var paused = false;
        Log($"Outro is on – the end of the match plays under it{(playFor < seconds ? $" for {Math.Max(0, playFor):0.0} s, then the demo is paused" : "")}.");

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (!paused && sw.Elapsed.TotalSeconds >= playFor)
            {
                await keys.TapAsync(GameKey.NumpadMultiply);
                paused = true;
                Log("Demo paused before its end (no menu music).");
            }
            StepProgress.Value = Math.Min(1, sw.Elapsed.TotalSeconds / seconds);
            await Task.Delay(30, ct);
        }
        StepProgress.Value = 1;
        if (!paused) await keys.TapAsync(GameKey.NumpadMultiply);
    }

    private async Task PlayClipAsync(PlaylistEntry entry, IKeySender keys, ConsoleLogTail log,
        bool useLog, bool reapply, double resumeAfter, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var taps = reapply ? ReapplyAfterResume : Array.Empty<double>();
        var nextTap = 0;
        var cuts = entry.Cuts ?? [];
        var nextCut = 0;

        while (sw.Elapsed.TotalSeconds < entry.Seconds)
        {
            // The next view of a clip with cuts (numpad /). Not re-applied: by now the recording is running
            if (nextCut < cuts.Count && sw.Elapsed.TotalSeconds >= cuts[nextCut])
            {
                nextCut++;
                await keys.TapAsync(GameKey.NumpadDivide);
            }

            if (nextTap < taps.Length && sw.Elapsed.TotalSeconds >= taps[nextTap] && taps[nextTap] < entry.Seconds)
            {
                await TapViewAsync(entry, keys, log, useLog, ct);
                nextTap++;
            }

            if (_obsPaused && sw.Elapsed.TotalSeconds >= Math.Min(resumeAfter, entry.Seconds * 0.5))
                await ResumeObsAsync(ct);

            StepProgress.Value = Math.Min(1, sw.Elapsed.TotalSeconds / entry.Seconds);
            await Task.Delay(30, ct);
        }
        StepProgress.Value = 1;
    }

    // ---------- Bullet camera ----------

    private static string UnlockHint =>
        $"The bullet camera has locked CS2 to {BulletCamera.Fps} frames per second. To undo it, type  disconnect  in CS2 and then  exec {BulletCfg.EndName}  in the main menu.";

    /// <summary>
    /// Makes CS2 run a file with a known number of lines, one per frame. Stops the run if the frame rate is not locked:
    /// the flights would be several times too fast.
    /// </summary>
    private async Task CheckFrameRateAsync(IKeySender keys, ConsoleLogTail log, CancellationToken ct)
    {
        StepText.Text = "Checking the frame rate for the bullet camera";
        await keys.TapAsync(GameKey.NumpadDivide); // sv_cheats 1
        await Task.Delay(400, ct);
        _tickAnswers.Clear();
        await keys.TapAsync(GameKey.NumpadDivide);
        if (!await log.WaitForAsync(_ => _tickAnswers.Count >= 2, 6, ct))
        {
            if (log.Path != null)
                throw new InvalidOperationException("CS2 did not answer. Click into CS2 before the countdown ends. If you did, type  disconnect  in CS2, " +
                    "wait for the main menu, type the exec line again and press Start." + (keys.BlockedHint is { } hint ? " " + hint : ""));
            Log("WARNING: without the console log the frame rate cannot be checked – the bullet camera may be too fast.");
            return;
        }
        var fps = (BulletCfg.TestLines + 1) / (_tickAnswers[1] - _tickAnswers[0]).TotalSeconds;
        Log($"CS2 runs at {fps:0} frames per second (the bullet camera needs {BulletCamera.Fps}).");
        if (fps > BulletCamera.Fps * 1.15)
            throw new InvalidOperationException($"CS2 runs at {fps:0} frames per second and not {BulletCamera.Fps}, because a demo was open " +
                "when the playlist was loaded. Type  disconnect  in CS2, wait for the main menu, type the exec line again and press Start.");
        if (fps < BulletCamera.Fps * 0.8) Log("WARNING: that is low – the bullet camera will be slower than planned.");
    }

    /// <summary>
    /// The shooter's own view: the demo plays, and only the last second before the shot is recorded. The time is counted from
    /// when the key was released, so the recording stops on the tick where the flight takes over.
    /// </summary>
    private async Task PlayUntilShotAsync(Stopwatch released, IKeySender keys, bool reapply, CancellationToken ct)
    {
        async Task Until(double seconds) => await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, seconds - released.Elapsed.TotalSeconds)), ct);
        const double shot = AutoPlayTiming.ResumeAfter + BulletCamera.SecondsBefore;

        StepProgress.Value = 0;
        var recordAt = _obsNeedsStart ? 0.9 : AutoPlayTiming.ResumeAfter; // OBS takes a while to start a new file
        foreach (var at in ReapplyAfterResume.Where(t => t < recordAt))
        {
            await Until(at);
            if (reapply) await keys.TapAsync(GameKey.Numpad5);
        }
        await Until(recordAt);
        await ResumeObsAsync(ct);
        await Until(shot);
        await PauseObsAsync(ct);
        StepProgress.Value = 1;
    }

    /// <summary>The camera is at its first position and the demo stands still. Records the flight and the hit in slow motion.</summary>
    private async Task PlayFlightAsync(PlaylistEntry entry, IKeySender keys, ConsoleLogTail log, bool reapply, CancellationToken ct)
    {
        // CS2 can move the camera just after a seek
        var sw = Stopwatch.StartNew();
        foreach (var at in (double[])[0.25, 0.6, 1.0])
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, at - sw.Elapsed.TotalSeconds)), ct);
            if (reapply) await keys.TapAsync(GameKey.Numpad5);
        }
        await Task.Delay(300, ct);
        await MuteGameAsync(ct);
        await ResumeObsAsync(ct);
        await Task.Delay(60, ct); // in the film the shot comes right after first-person

        var flight = entry.Seconds - BulletCamera.SecondsAfter;
        sw.Restart();
        await log.WaitForAsync(_ => false, 0, ct); // skip older lines
        _tickAnswers.Clear();
        // The flight starts when the key goes down. The bullet starts on the overlay page when CS2 reports the first line
        var tap = keys.TapAsync(GameKey.NumpadDivide);
        if (log.Path != null) await log.WaitForAsync(_ => _tickAnswers.Count >= 1, 2, ct, everyMs: 3);
        if (log.Path == null || _tickAnswers.Count > 0) OverlayServer.Shared.StartFlight(0.005);
        await tap;
        var limit = log.Path == null ? flight : flight * 3 + 2;
        while (_tickAnswers.Count < 2 && sw.Elapsed.TotalSeconds < limit)
        {
            StepProgress.Value = Math.Min(1, sw.Elapsed.TotalSeconds / entry.Seconds);
            await log.WaitForAsync(_ => _tickAnswers.Count >= 2, 0.05, ct);
            if (_tickAnswers.Count == 0 && sw.Elapsed.TotalSeconds > 2 && log.Path != null) break;
        }
        Log(_tickAnswers.Count >= 2 ? $"The flight took {(_tickAnswers[1] - _tickAnswers[0]).TotalSeconds:0.00} s (planned {flight:0.00})."
            : log.Path == null ? "Flight sent (no console log to check it with)."
            : "WARNING: CS2 did not fly the camera.");
        await Task.Delay(TimeSpan.FromSeconds(BulletCamera.SecondsAfter), ct);
        StepProgress.Value = 1;
    }

    /// <summary>Sources that were on and have been muted for a flight.</summary>
    private readonly List<string> _muted = [];
    private bool _soundChecked, _muteGame;

    /// <summary>
    /// The game is silent while the demo stands still and sounds wrong in slow motion, so it is muted in OBS while the
    /// overlay page plays the bullet's sounds. Not if the page's sound comes through the same source as the game's.
    /// </summary>
    private async Task MuteGameAsync(CancellationToken ct)
    {
        var web = OverlayServer.Shared;
        if (_obs == null || !web.IsRunning || web.Settings is not { BulletDraw: true, BulletSound: true }) return;
        try
        {
            if (!_soundChecked)
            {
                _soundChecked = true;
                var pages = _obsPages.GetValueOrDefault(PageKind.Overlay) ?? [];
                foreach (var name in pages) _muteGame |= await _obs.HasOwnSoundAsync(name, ct);
                if (!_muteGame && pages.Count > 0)
                    Log($"NOTE: tick 'Control audio via OBS' on the Browser source '{pages[0]}' in OBS. Then the bullet's sounds are recorded cleanly and the game's sound is muted meanwhile.");
            }
            if (!_muteGame) return;
            foreach (var name in await _obs.GetSoundCapturesAsync(ct))
            {
                if (_muted.Contains(name) || await _obs.IsMutedAsync(name, ct)) continue;
                await _obs.SetMutedAsync(name, true, ct);
                _muted.Add(name);
            }
            if (_muted.Count > 0) Log($"OBS: muted {string.Join(", ", _muted.Select(n => $"'{n}'"))} during the bullet camera.");
        }
        catch (ObsRequestException ex)
        {
            Log("OBS: " + ex.Message);
        }
    }

    /// <summary>Always runs before the next clip and at the end, also after an error, so nothing stays muted.</summary>
    private async Task UnmuteGameAsync()
    {
        if (_obs == null || _muted.Count == 0) return;
        foreach (var name in _muted.ToList())
        {
            try
            {
                await _obs.SetMutedAsync(name, false, CancellationToken.None);
                _muted.Remove(name);
            }
            catch (Exception ex)
            {
                Log($"WARNING: could not unmute '{name}' in OBS – do it yourself in the audio mixer. ({ex.Message})");
            }
        }
    }

    /// <summary>Closes the demo, and puts the user's fps_max back when the key is released: CS2 refuses it while a demo is open.</summary>
    private async Task StopAndUnlockAsync(IKeySender keys)
    {
        var log = new ConsoleLogTail(_logCandidates);
        log.Start();
        keys.Press(GameKey.NumpadDel);
        try { await Task.Delay(3000); }
        finally { keys.Release(GameKey.NumpadDel); }
        if (await log.WaitForAsync(l => l.Contains($"execing {BulletCfg.EndName}"), 3, CancellationToken.None))
            Log("Your own fps_max is back.");
        else
            Log("WARNING: fps_max may still be locked. " + UnlockHint);
    }

    /// <summary>
    /// Taps numpad 5. CS2 does not write 'echo' output to console.log, so the tap cannot be confirmed; it is sent
    /// several times per clip instead, see <see cref="ReapplyAfterResume"/>.
    /// </summary>
    private static async Task TapViewAsync(PlaylistEntry entry, IKeySender keys, ConsoleLogTail log,
        bool useLog, CancellationToken ct) =>
        await keys.TapAsync(GameKey.Numpad5);
}
