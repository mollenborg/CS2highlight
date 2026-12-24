using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace CS2highlight;

/// <summary>
/// Small web server (ASP.NET Core / Kestrel, runs on Linux and Windows) that serves the pages OBS shows as
/// browser sources: <c>/intro</c>, <c>/outro</c> and <c>/overlay</c>, plus a control page at <c>/</c>.
///
/// Pages are the user's HTML templates with <c>{{placeholders}}</c> filled in. Every page gets a small script
/// that polls <c>/api/state</c>: it adds the class <c>cs2hl-show</c> to &lt;html&gt; while the page should be
/// visible and reloads the page when anything changes (new clip, new settings). So in OBS all three pages can sit
/// on top of the game capture in one scene; only the one that is "on" shows.
/// </summary>
public sealed class OverlayServer
{
    public static OverlayServer Shared { get; } = new();

    private WebApplication? _app;
    private readonly object _lock = new();

    // ---- What the pages show (replaced as a whole, so the server thread never sees half an update)
    private WebSettings _settings = new();
    private MatchSummary _match = MatchSummary.Sample();
    private OverlayClip? _clip;

    private PageKind? _visible;
    private DateTime? _visibleUntil; // null = until hidden
    private DateTime _visibleSince;
    private int _generation = 1;

    public bool IsRunning => _app != null;

    /// <summary>The settings the pages are rendered with (a copy; read-only use).</summary>
    public WebSettings Settings
    {
        get { lock (_lock) return _settings; }
    }
    public int Port { get; private set; }
    public bool Lan { get; private set; }
    public event Action? StateChanged;

    /// <summary>Base address for OBS on this computer, e.g. http://localhost:8765</summary>
    public string LocalUrl => $"http://localhost:{Port}";

    public async Task StartAsync(int port, bool lan)
    {
        await StopAsync();
        Templates.EnsureDefaults();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            if (lan) k.ListenAnyIP(port);
            else k.ListenLocalhost(port);
        });

        var app = builder.Build();
        // OBS' browser must never reuse an old page or script
        app.Use(async (ctx, next) =>
        {
            if (!ctx.Request.Path.StartsWithSegments("/assets"))
                ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            await next();
        });
        // Assets (images, fonts, css) the templates refer to: /assets/logo.png
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(Path.Combine(AppPaths.WebDir, "assets")),
            RequestPath = "/assets"
        });

        app.MapGet("/", () => Html(ControlPage()));
        app.MapGet("/intro", (HttpRequest r) => Page(PageKind.Intro, r));
        app.MapGet("/outro", (HttpRequest r) => Page(PageKind.Outro, r));
        app.MapGet("/overlay", (HttpRequest r) => Page(PageKind.Overlay, r));
        app.MapGet("/cs2hl.js", () => Results.Text(ClientScript, "text/javascript; charset=utf-8"));
        app.MapGet("/api/state", (string? page, int? gen) => Json(StateFor(page, gen)));
        app.MapGet("/api/flight", async (int? gen, int? plain, HttpContext ctx) => await FlightStart(gen, plain, ctx.RequestAborted));
        app.MapGet("/api/data", () => Json(DataSnapshot()));
        app.MapPost("/api/show/{page}", (string page) =>
        {
            if (!Enum.TryParse<PageKind>(page, true, out var kind)) return Results.NotFound();
            Show(kind);
            return Results.Ok();
        });
        app.MapPost("/api/hide", () =>
        {
            Hide();
            return Results.Ok();
        });

        await app.StartAsync();
        _app = app;
        Port = port;
        Lan = lan;
        StateChanged?.Invoke();
    }

    public async Task StopAsync()
    {
        var app = _app;
        _app = null;
        if (app == null) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await app.StopAsync(cts.Token);
            await app.DisposeAsync();
        }
        catch
        {
            // shutting down anyway
        }
        StateChanged?.Invoke();
    }

    /// <summary>The addresses OBS (or a browser) can use, LAN addresses included when enabled.</summary>
    public IReadOnlyList<string> BaseUrls()
    {
        var list = new List<string> { LocalUrl };
        if (!Lan) return list;
        try
        {
            list.AddRange(Dns.GetHostAddresses(Dns.GetHostName())
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                .Select(a => $"http://{a}:{Port}"));
        }
        catch
        {
            // no network info – localhost only
        }
        return list.Distinct().ToList();
    }

    // ---------- Updates from the app ----------

    public void UpdateSettings(WebSettings settings)
    {
        lock (_lock)
        {
            _settings = settings;
            _generation++;
        }
    }

    public void UpdateMatch(MatchSummary match)
    {
        lock (_lock)
        {
            _match = match;
            _generation++;
        }
    }

    /// <summary>Shows a page. Intro and outro hide by themselves after their configured time.</summary>
    /// <param name="startSound">Start the page's sound right away. Auto-play passes false and calls
    /// <see cref="StartSound"/> when the recording starts, so the sound is recorded from its beginning.</param>
    public void Show(PageKind kind, double? seconds = null, bool startSound = true)
    {
        lock (_lock)
        {
            _soundOn = startSound;
            if (startSound) _soundGen++;
            var s = seconds ?? _settings.SecondsFor(kind);
            _visible = kind;
            _visibleSince = DateTime.UtcNow;
            _visibleUntil = s > 0 ? DateTime.UtcNow.AddSeconds(s) : null;
            _shownAt = DateTime.UtcNow;
            _generation++;
        }
        StateChanged?.Invoke();
    }

    public void StartSound()
    {
        lock (_lock)
        {
            _soundOn = true;
            _soundGen++;
        }
    }

    private bool _soundOn;
    private int _soundGen;

    /// <summary>Shows the overlay for a clip until the next call.</summary>
    public void ShowClip(OverlayClip clip)
    {
        lock (_lock) _clip = clip;
        Show(PageKind.Overlay, 0);
    }

    // ---------- The bullet camera ----------

    private object? _flight; // BulletOverlay.Data for the clip that is about to be shown
    private DateTime? _flightStart;
    private DateTime _flightArmedAt;

    /// <summary>Gives the overlay page the bullet of the next clip. It draws nothing until <see cref="StartFlight"/>.</summary>
    public void ArmFlight(object flight)
    {
        lock (_lock)
        {
            _flight = flight;
            _flightStart = null;
            _flightArmedAt = DateTime.UtcNow;
            _generation++;
        }
    }

    /// <summary>CS2 has started to fly the camera, this long ago.</summary>
    public void StartFlight(double secondsAgo)
    {
        lock (_lock) _flightStart = DateTime.UtcNow.AddSeconds(-secondsAgo);
    }

    public void ClearFlight()
    {
        lock (_lock) (_flight, _flightStart) = (null, null); // the page has stopped by itself
    }

    /// <summary>Waits until the overlay page in OBS has loaded the flight.</summary>
    public async Task<bool> WaitForFlightPageAsync(double timeoutSeconds, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < until)
        {
            lock (_lock)
                if (_polls.TryGetValue(PageKind.Overlay, out var p) && p.At > _flightArmedAt && p.Gen == _generation) return true;
            await Task.Delay(50, ct);
        }
        return false;
    }

    /// <summary>The page has no graphics card to draw with, so it shows the simple bullet.</summary>
    public bool PlainBullet { get; private set; }

    /// <summary>
    /// The page asks when to start. The answer is held back until the flight starts, so the bullet is only a few
    /// thousandths of a second behind the camera.
    /// </summary>
    private async Task<IResult> FlightStart(int? gen, int? plain, CancellationToken gone)
    {
        PlainBullet = plain == 1;
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until && !gone.IsCancellationRequested && _app != null)
        {
            lock (_lock)
            {
                if (gen != _generation || _flight == null) break;
                if (_flightStart is { } t) return Json(new { elapsed = Math.Round((DateTime.UtcNow - t).TotalMilliseconds, 1) });
            }
            await Task.Delay(3, CancellationToken.None);
        }
        return Results.NoContent();
    }

    public void Hide()
    {
        lock (_lock)
        {
            _visible = null;
            _visibleUntil = null; // no reload: the page fades out
        }
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Waits until the page open in OBS has reloaded with the newest version and reports itself visible.
    /// False if it did not within the timeout (no Browser source with that address, or it did not update).
    /// </summary>
    public async Task<bool> WaitForPageAsync(PageKind kind, double timeoutSeconds, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < until)
        {
            lock (_lock)
            {
                if (_polls.TryGetValue(kind, out var p) && p.Visible && p.At > _shownAt && p.Gen == _generation)
                    return true;
            }
            await Task.Delay(100, ct);
        }
        return false;
    }

    /// <summary>Human-readable: when the page in OBS last checked in.</summary>
    public string PageContact(PageKind kind)
    {
        lock (_lock)
        {
            if (!_polls.TryGetValue(kind, out var p)) return "never contacted the server";
            var age = (DateTime.UtcNow - p.At).TotalSeconds;
            var version = p.Gen == _generation ? "current version" : "an old version";
            return $"last contact {age:0.0} s ago, showing {version}";
        }
    }

    /// <summary>Pages loaded in OBS that checked in within the last few seconds.</summary>
    public IReadOnlyList<PageKind> ConnectedPages()
    {
        lock (_lock)
            return _polls.Where(kv => (DateTime.UtcNow - kv.Value.At).TotalSeconds < 3).Select(kv => kv.Key).ToList();
    }

    public PageKind? Showing
    {
        get
        {
            StateFor(null); // expire timed pages
            lock (_lock) return _visible;
        }
    }

    // ---------- State ----------

    private sealed record State(int Gen, string Page, bool Visible, double Remaining, double Elapsed, string? Showing,
        bool Sound, int SoundGen);

    /// <summary>Last time each page (as loaded in OBS, not previews) asked for its state, and with which version.</summary>
    private readonly Dictionary<PageKind, (int Gen, bool Visible, DateTime At)> _polls = new();
    private DateTime _shownAt;

    /// <param name="pageGen">The version the asking page was rendered with (null for previews / the control page).</param>
    private State StateFor(string? page, int? pageGen = null)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (_visibleUntil is { } until && now >= until)
            {
                // Timed page has run out: hide it. No reload, so the page can fade out.
                _visible = null;
                _visibleUntil = null;
            }

            var on = _visible?.ToString().ToLowerInvariant();
            var visible = on != null && string.Equals(page, on, StringComparison.OrdinalIgnoreCase);
            var remaining = _visibleUntil is { } u ? Math.Max(0, (u - now).TotalSeconds) : 0;
            var elapsed = on != null ? (now - _visibleSince).TotalSeconds : 0;
            if (pageGen is { } g && Enum.TryParse<PageKind>(page, true, out var kind))
                _polls[kind] = (g, visible && g == _generation, now);
            return new State(_generation, page ?? "", visible, Math.Round(remaining, 2), Math.Round(elapsed, 2), on,
                visible && _soundOn, _soundGen);
        }
    }

    private object DataSnapshot()
    {
        lock (_lock)
            return new { settings = _settings, match = _match, clip = _clip ?? OverlayClip.Sample() };
    }

    // ---------- Pages ----------

    /// <summary>The last error while rendering a page (shown in the auto-play log), or null.</summary>
    public string? LastError { get; private set; }

    private IResult Page(PageKind kind, HttpRequest request)
    {
        try
        {
            return RenderPage(kind, request);
        }
        catch (Exception ex)
        {
            // Keep the page alive (transparent, still polling) so it recovers on the next change
            LastError = $"{kind}: {ex.Message}";
            int gen;
            lock (_lock) gen = _generation;
            var info = JsonSerializer.Serialize(new { page = kind.ToString().ToLowerInvariant(), gen, preview = false });
            return Html($"<html><head><script>window.CS2HL={info};</script><script>{ClientScript}</script></head>" +
                        $"<body><!-- {E(ex.Message)} --></body></html>");
        }
    }

    private IResult RenderPage(PageKind kind, HttpRequest request)
    {
        WebSettings s;
        MatchSummary m;
        OverlayClip clip;
        object? flight;
        int gen;
        lock (_lock)
        {
            flight = _flight;
            s = _settings;
            m = _match;
            clip = _clip ?? OverlayClip.Sample();
            gen = _generation;
        }

        var preview = request.Query.ContainsKey("preview");
        var name = request.Query.TryGetValue("template", out var t) && t.ToString().Length > 0
            ? t.ToString()
            : s.TemplateFor(kind);
        var path = Templates.PathOf(kind, name) ?? Templates.PathOf(kind, "standard.html");
        if (path == null)
            return Html($"<html><body style='color:#fff;font:20px sans-serif'>Template not found: {E(name)} " +
                        $"in {E(Templates.Folder(kind))}</body></html>");

        string template;
        try { template = File.ReadAllText(path); }
        catch (Exception ex) { return Html($"<html><body>Could not read {E(path)}: {E(ex.Message)}</body></html>"); }

        var values = Values(kind, s, m, clip);
        var html = Fill(template, values);

        var visible = StateFor(kind.ToString()).Visible || preview;
        var dataJson = JsonSerializer.Serialize(new
        {
            page = kind.ToString().ToLowerInvariant(),
            gen,
            preview,
            seconds = s.SecondsFor(kind),
            sound = s.SoundFor(kind) is { Length: > 0 } snd && File.Exists(Path.Combine(Templates.SoundsFolder, snd))
                ? "/assets/sounds/" + Uri.EscapeDataString(snd)
                : "",
            volume = Math.Clamp(s.SoundVolume, 0, 100) / 100.0,
            values
        });
        var head =
            "<style>.cs2hl-hidden{display:none!important}" +
            // Preview in a normal browser: a checkerboard shows where the page is transparent
            "html.cs2hl-preview{background:repeating-conic-gradient(#3a3a3a 0 25%,#2e2e2e 0 50%) 0 0/40px 40px}</style>" +
            $"<script>window.CS2HL={dataJson};" +
            (visible ? "document.documentElement.classList.add('cs2hl-show');" : "") +
            (preview ? "document.documentElement.classList.add('cs2hl-preview');" : "") +
            $"document.documentElement.style.setProperty('--cs2hl-seconds','{s.SecondsFor(kind).ToString(System.Globalization.CultureInfo.InvariantCulture)}s');" +
            "</script><script>document.addEventListener('DOMContentLoaded',function(){" + ClientScript + "});</script>" +
            (kind == PageKind.Overlay ? BulletHead(preview, request.Query.ContainsKey("bullet"), flight, s, gen) : "");
        return Html(Inject(html, head));
    }

    /// <summary>The bullet for the overlay page: the clip's own, or a made-up one that is repeated in the preview.</summary>
    private static string BulletHead(bool preview, bool sample, object? flight, WebSettings s, int gen)
    {
        var data = preview ? sample ? BulletOverlay.Sample() : null : flight;
        if (data == null) return "";
        var options = new { gen, loop = preview, volume = s.BulletSound ? Math.Clamp(s.SoundVolume, 0, 100) / 100.0 : 0, sounds = BulletOverlay.Sounds() };
        // "</" in a player's name must not end the script; the serializer escapes < and >
        return $"<script>{BulletOverlay.Script}</script><script>document.addEventListener('DOMContentLoaded',function(){{" +
               $"Cs2hlBullet.run({JsonSerializer.Serialize(data)},{JsonSerializer.Serialize(options)});}});</script>";
    }

    /// <summary>All placeholder values for a page. Names ending in _html (and players/scoreboard) are HTML.</summary>
    private static Dictionary<string, string> Values(PageKind kind, WebSettings s, MatchSummary m, OverlayClip clip)
    {
        var v = new Dictionary<string, string>
        {
            ["map"] = E(m.MapName),
            ["map_name"] = E(PrettyMap(m.MapName)),
            ["demo"] = E(m.DemoName),
            ["date"] = DateTime.Now.ToString("yyyy-MM-dd"),
            ["page"] = kind.ToString().ToLowerInvariant()
        };

        string title = "", content = "";
        if (kind == PageKind.Intro) (title, content) = (s.IntroTitle, s.IntroContent);
        if (kind == PageKind.Outro) (title, content) = (s.OutroTitle, s.OutroContent);
        v["title"] = E(title);
        v["title_hidden"] = Hidden(title.Trim().Length == 0);
        v["content"] = E(content).Replace("\r\n", "\n").Replace("\n", "<br>");
        v["content_html"] = content;
        v["content_hidden"] = Hidden(content.Trim().Length == 0);
        v["seconds"] = s.SecondsFor(kind).ToString(System.Globalization.CultureInfo.InvariantCulture);

        var showPlayers = kind != PageKind.Intro || s.IntroShowPlayers;
        v["players"] = string.Concat(m.FocusPlayers.Select(p => $"<span class=\"player\">{E(p)}</span>"));
        v["players_text"] = E(string.Join(", ", m.FocusPlayers));
        v["players_count"] = m.FocusPlayers.Count.ToString();
        v["players_hidden"] = Hidden(!showPlayers || m.FocusPlayers.Count == 0);

        var a = m.Teams.ElementAtOrDefault(0);
        var b = m.Teams.ElementAtOrDefault(1);
        v["team_a"] = E(a?.Name ?? "");
        v["team_b"] = E(b?.Name ?? "");
        v["score_a"] = a?.Score.ToString() ?? "";
        v["score_b"] = b?.Score.ToString() ?? "";
        v["scoreboard"] = Scoreboard(m);
        v["scoreboard_hidden"] = Hidden(!s.OutroShowScoreboard || m.Teams.All(t => t.Players.Count == 0));

        v["player"] = E(clip.Player);
        v["round"] = clip.Round.ToString();
        v["tags"] = E(clip.Tags);
        v["details"] = E(clip.Details);
        v["clock"] = E(clip.Clock);
        v["clip_index"] = clip.Index.ToString();
        v["clip_count"] = clip.Count.ToString();
        v["clip_title"] = E(clip.Title);
        return v;
    }

    private static string Scoreboard(MatchSummary m)
    {
        var sb = new StringBuilder("<div class=\"scoreboard\">");
        if (m.Teams.Count == 2)
        {
            sb.Append("<div class=\"sb-score\">")
                .Append($"<span class=\"sb-name sb-{Side(m.Teams[0])}\">{E(m.Teams[0].Name)}</span>")
                .Append($"<span class=\"sb-num sb-{Side(m.Teams[0])}\">{m.Teams[0].Score}</span>")
                .Append("<span class=\"sb-sep\">:</span>")
                .Append($"<span class=\"sb-num sb-{Side(m.Teams[1])}\">{m.Teams[1].Score}</span>")
                .Append($"<span class=\"sb-name sb-{Side(m.Teams[1])}\">{E(m.Teams[1].Name)}</span>")
                .Append("</div>");
        }

        sb.Append("<div class=\"sb-teams\">");
        foreach (var t in m.Teams.Where(t => t.Players.Count > 0))
        {
            sb.Append($"<table class=\"sb-table sb-{Side(t)}\"><caption>{E(t.Name)} <span class=\"sb-num\">{t.Score}</span></caption>")
                .Append("<thead><tr><th class=\"sb-player\">Player</th><th>K</th><th>A</th><th>D</th><th>HS%</th><th>K/D</th>")
                .Append("<th title=\"Enemies flashed\">EF</th><th title=\"Utility damage (HE + fire)\">UD</th></tr></thead><tbody>");
            foreach (var p in t.Players)
            {
                sb.Append(p.Focus ? "<tr class=\"focus\">" : "<tr>")
                    .Append($"<td class=\"sb-player\">{E(p.Name)}</td><td>{p.Kills}</td><td>{p.Assists}</td><td>{p.Deaths}</td>")
                    .Append($"<td>{p.HeadshotPercent}</td><td>{p.KdText}</td>")
                    .Append($"<td class=\"sb-ef\">{p.Flashed}</td><td class=\"sb-ud\">{p.UtilityDamage}</td></tr>");
            }
            sb.Append("</tbody></table>");
        }
        sb.Append("</div></div>");
        return sb.ToString();
    }

    private static string Side(TeamSummary t) => t.EndSide == Team.CT ? "ct" : "t";

    private static string PrettyMap(string map)
    {
        var name = map.StartsWith("de_") ? map[3..] : map;
        return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : "";
    }

    private static string Hidden(bool hidden) => hidden ? "cs2hl-hidden" : "";

    // HTML comments are matched too, so placeholders mentioned in a template's comments are left alone
    private static readonly Regex Placeholder = new(@"<!--[\s\S]*?-->|\{\{\s*([a-zA-Z0-9_]+)\s*\}\}", RegexOptions.Compiled);

    public static string Fill(string template, IReadOnlyDictionary<string, string> values) =>
        Placeholder.Replace(template, m =>
            m.Groups[1].Success && values.TryGetValue(m.Groups[1].Value.ToLowerInvariant(), out var v) ? v : m.Value);

    /// <summary>Puts our script right after &lt;head&gt; (or at the very top if the template has no head).</summary>
    private static string Inject(string html, string snippet)
    {
        var m = Regex.Match(html, "<head[^>]*>", RegexOptions.IgnoreCase);
        return m.Success ? html.Insert(m.Index + m.Length, snippet) : snippet + html;
    }

    /// <summary>HTML-escapes the few characters that matter; letters like æøå stay as they are.</summary>
    private static string E(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
            sb.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&#39;",
                _ => c.ToString()
            });
        return sb.ToString();
    }

    private static IResult Html(string html) => Results.Content(html, "text/html; charset=utf-8");

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static IResult Json(object o) =>
        Results.Content(JsonSerializer.Serialize(o, JsonOptions), "application/json; charset=utf-8");

    // Inlined into every page (never cached). Polls with setInterval and aborts slow requests, so a single hung
    // request can never stop the page from updating.
    private const string ClientScript = """
        (function () {
          var root = document.documentElement;
          var info = window.CS2HL || {};
          var busy = false, reloading = false;
          // The page's sound (intro/outro): starts when the app says so, stops when the page is hidden
          var audio = null, playedGen = -1;
          if (info.sound) { audio = new Audio(info.sound); audio.volume = info.volume; audio.preload = 'auto'; }
          function sound(s) {
            if (!audio) return;
            if (s.sound && s.soundGen !== playedGen) {
              playedGen = s.soundGen; audio.currentTime = 0;
              var p = audio.play(); if (p && p.catch) p.catch(function () { /* autoplay blocked in a normal browser */ });
            } else if (!s.visible && !audio.paused) {
              audio.pause();
            }
          }
          function poll() {
            if (busy || reloading) return;
            busy = true;
            var ctl = window.AbortController ? new AbortController() : null;
            var timer = setTimeout(function () { if (ctl) ctl.abort(); busy = false; }, 2000);
            fetch('/api/state?page=' + info.page + (info.preview ? '' : '&gen=' + info.gen),
                  { cache: 'no-store', signal: ctl ? ctl.signal : undefined })
              .then(function (r) { return r.json(); })
              .then(function (s) {
                if (s.gen !== info.gen) { reloading = true; location.reload(); return; }
                root.classList.toggle('cs2hl-show', !!(info.preview || s.visible));
                root.style.setProperty('--cs2hl-remaining', s.remaining);
                root.style.setProperty('--cs2hl-elapsed', s.elapsed);
                if (!info.preview) sound(s);
                window.dispatchEvent(new CustomEvent('cs2hl', { detail: s }));
              })
              .catch(function () { /* app closed or slow – try again */ })
              .then(function () { clearTimeout(timer); busy = false; });
          }
          setInterval(poll, 250);
          poll();
        })();
        """;

    // ---------- Control page (the web interface) ----------

    private string ControlPage()
    {
        string showing;
        lock (_lock) showing = _visible?.ToString() ?? "nothing";
        var baseUrl = LocalUrl;
        var rows = new StringBuilder();
        foreach (var kind in Enum.GetValues<PageKind>())
        {
            var p = kind.ToString().ToLowerInvariant();
            rows.Append($"""
                <tr><td><b>{kind}</b></td><td><code>{baseUrl}/{p}</code></td>
                <td><a href="/{p}?preview=1" target="_blank">Preview</a></td>
                <td>{(kind == PageKind.Overlay ? "" : $"<button onclick=\"post('/api/show/{p}')\">Show in OBS</button>")}</td></tr>
                """);
        }
        return $$"""
            <!doctype html><html><head><meta charset="utf-8"><title>CS2 Highlights – OBS pages</title>
            <style>
              body{font:15px system-ui,sans-serif;background:#16181d;color:#e6e6e6;margin:32px;max-width:980px}
              h1{font-size:22px} code{background:#262a33;padding:2px 6px;border-radius:4px}
              table{border-collapse:collapse;width:100%} td{padding:8px;border-bottom:1px solid #2c313b}
              a{color:#7ab7ff} button{background:#2f6fde;color:#fff;border:0;border-radius:4px;padding:6px 12px;cursor:pointer}
              .muted{opacity:.7} iframe{width:480px;height:270px;border:1px solid #333;background:#000;margin:6px 6px 0 0}
            </style></head><body>
            <h1>CS2 Highlights – OBS pages</h1>
            <p class="muted">Add each address in OBS as a <b>Browser</b> source (1920×1080) on top of the game capture,
            in the same scene. Only the page that is "on" is visible; the others are transparent.</p>
            <table>{{rows}}</table>
            <p>Showing now: <b id="showing">{{showing}}</b> &nbsp; <button onclick="post('/api/hide')">Hide all</button></p>
            <h2 style="font-size:17px">Previews</h2>
            <iframe src="/intro?preview=1"></iframe><iframe src="/outro?preview=1"></iframe><iframe src="/overlay?preview=1"></iframe>
            <p class="muted">Templates: <code>{{E(AppPaths.WebDir)}}</code> (intro/, outro/, overlay/, assets/)</p>
            <script>
              function post(u){fetch(u,{method:'POST'});}
              setInterval(function(){fetch('/api/state?page=',{cache:'no-store'}).then(r=>r.json()).then(s=>{
                document.getElementById('showing').textContent=s.showing||'nothing';});},500);
            </script></body></html>
            """;
    }
}
