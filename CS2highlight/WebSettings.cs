using System.Text.Json;

namespace CS2highlight;

/// <summary>Where the app keeps its own files: settings and the user's web templates.</summary>
public static class AppPaths
{
    /// <summary>~/.config/CS2highlight on Linux, %APPDATA%\CS2highlight on Windows.</summary>
    public static string ConfigDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CS2highlight");

    /// <summary>The user's templates: web/intro, web/outro, web/overlay and web/assets.</summary>
    public static string WebDir { get; } = Path.Combine(ConfigDir, "web");

    /// <summary>The templates shipped with the app (copied to the output on build).</summary>
    public static string DefaultWebDir { get; } = Path.Combine(AppContext.BaseDirectory, "Web");

    public static string SettingsFile { get; } = Path.Combine(ConfigDir, "web-settings.json");
}

/// <summary>The kinds of page the web server renders. Each has its own template folder.</summary>
public enum PageKind { Intro, Outro, Overlay }

/// <summary>Settings for the web server and its pages. Saved as JSON in <see cref="AppPaths.SettingsFile"/>.</summary>
public sealed class WebSettings
{
    public int Port { get; set; } = 8765;
    /// <summary>Listen on all network interfaces (OBS on another computer), not only localhost.</summary>
    public bool AllowLan { get; set; }
    public bool StartWithApp { get; set; } = true;

    public string IntroTemplate { get; set; } = "standard.html";
    public string IntroTitle { get; set; } = "CS2 Highlights";
    public string IntroContent { get; set; } = "";
    public bool IntroShowPlayers { get; set; } = true;
    public double IntroSeconds { get; set; } = 6;
    public bool IntroInAutoPlay { get; set; } = true;
    /// <summary>Sound file in assets/sounds played while the intro is on ("" = none).</summary>
    public string IntroSound { get; set; } = "";

    public string OutroTemplate { get; set; } = "standard.html";
    public string OutroTitle { get; set; } = "Thanks for watching";
    public string OutroContent { get; set; } = "";
    public bool OutroShowScoreboard { get; set; } = true;
    public double OutroSeconds { get; set; } = 10;
    public bool OutroInAutoPlay { get; set; } = true;
    public string OutroSound { get; set; } = "";

    /// <summary>Volume of the intro/outro sounds, 0–100.</summary>
    public int SoundVolume { get; set; } = 80;

    public string OverlayTemplate { get; set; } = "standard.html";
    public bool OverlayInAutoPlay { get; set; } = true;

    /// <summary>Draw the bullet on the overlay page in the bullet camera.</summary>
    public bool BulletDraw { get; set; } = true;
    /// <summary>Play the bullet's sounds; auto-play mutes the game in OBS meanwhile.</summary>
    public bool BulletSound { get; set; } = true;

    public string TemplateFor(PageKind kind) => kind switch
    {
        PageKind.Intro => IntroTemplate,
        PageKind.Outro => OutroTemplate,
        _ => OverlayTemplate
    };

    public string SoundFor(PageKind kind) => kind switch
    {
        PageKind.Intro => IntroSound,
        PageKind.Outro => OutroSound,
        _ => ""
    };

    public double SecondsFor(PageKind kind) => kind switch
    {
        PageKind.Intro => IntroSeconds,
        PageKind.Outro => OutroSeconds,
        _ => 0
    };

    /// <summary>A copy for the web server, so later edits in the UI don't change it under the server's feet.</summary>
    public WebSettings Clone() => (WebSettings)MemberwiseClone();

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static WebSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<WebSettings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new();
        }
        catch
        {
            // a broken settings file gives the defaults
        }
        return new WebSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // settings are a convenience; never crash on them
        }
    }
}

/// <summary>The user's template files. The shipped standard templates are copied in when missing.</summary>
public static class Templates
{
    public static string Folder(PageKind kind) => Path.Combine(AppPaths.WebDir, kind.ToString().ToLowerInvariant());

    /// <summary>Copies the shipped templates (and assets) into the user's folder, without overwriting anything.</summary>
    public static void EnsureDefaults()
    {
        Directory.CreateDirectory(AppPaths.WebDir);
        foreach (var kind in Enum.GetValues<PageKind>()) Directory.CreateDirectory(Folder(kind));
        Directory.CreateDirectory(Path.Combine(AppPaths.WebDir, "assets"));
        Directory.CreateDirectory(SoundsFolder);

        if (!Directory.Exists(AppPaths.DefaultWebDir)) return;
        var hadBulletSounds = Directory.Exists(BulletOverlay.SoundsFolder); // the user may have replaced or deleted some
        foreach (var src in Directory.EnumerateFiles(AppPaths.DefaultWebDir, "*", SearchOption.AllDirectories))
        {
            var dst = Path.Combine(AppPaths.WebDir, Path.GetRelativePath(AppPaths.DefaultWebDir, src));
            if (File.Exists(dst) || (hadBulletSounds && Path.GetDirectoryName(dst) == BulletOverlay.SoundsFolder)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst);
        }
    }

    /// <summary>Sounds for the intro/outro: web/assets/sounds, served as /assets/sounds/&lt;file&gt;.</summary>
    public static string SoundsFolder => Path.Combine(AppPaths.WebDir, "assets", "sounds");

    public static readonly string[] SoundExtensions = [".mp3", ".ogg", ".wav", ".m4a", ".flac", ".opus", ".webm"];

    /// <summary>The sound files the browser can play, sorted by name.</summary>
    public static List<string> ListSounds()
    {
        if (!Directory.Exists(SoundsFolder)) return [];
        return Directory.EnumerateFiles(SoundsFolder)
            .Where(f => SoundExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Select(Path.GetFileName)
            .OfType<string>()
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Overwrites the user's standard.html of this kind with the shipped one.</summary>
    public static bool RestoreStandard(PageKind kind)
    {
        var src = Path.Combine(AppPaths.DefaultWebDir, kind.ToString().ToLowerInvariant(), "standard.html");
        if (!File.Exists(src)) return false;
        Directory.CreateDirectory(Folder(kind));
        File.Copy(src, Path.Combine(Folder(kind), "standard.html"), overwrite: true);
        return true;
    }

    /// <summary>The .html files in the kind's folder, standard.html first.</summary>
    public static List<string> List(PageKind kind)
    {
        var dir = Folder(kind);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.htm*")
            .Select(Path.GetFileName)
            .OfType<string>()
            .OrderBy(n => n.Equals("standard.html", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Full path of a template, or null if the name is unsafe or the file is missing.</summary>
    public static string? PathOf(PageKind kind, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name)) return null;
        var path = Path.Combine(Folder(kind), name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Makes a safe file name ending in .html from what the user typed.</summary>
    public static string SafeName(string typed)
    {
        var name = new string(typed.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
        name = name.Trim('.');
        if (name.Length == 0) name = "my-template";
        return name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? name : name + ".html";
    }
}
