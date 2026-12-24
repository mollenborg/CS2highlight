namespace CS2highlight;

/// <summary>What bullet.js on the overlay page needs to draw the bullet of one flight, and to play its sounds.</summary>
public static class BulletOverlay
{
    /// <summary>The page's own script, a part of the program.</summary>
    public static string Script { get; } = ReadScript();

    /// <summary>The user can replace these files; one that is missing is not played.</summary>
    public static string SoundsFolder => Path.Combine(Templates.SoundsFolder, "bullet");

    private static readonly string[] SoundNames = ["shot", "flight", "hit"];

    public static object Data(BulletView view, string shooter)
    {
        var points = view.Path.OfType<Vec3>().ToList();
        var ahead = points[^1] - points[0];
        ahead *= 1 / ahead.Length;
        return new
        {
            fps = BulletCamera.Fps,
            hit = view.HitStep,
            view = view.Name == "from the victim" ? "victim" : view.Name,
            plain = view.Plain,
            player = shooter,
            to = view.VictimName,
            from = Numbers(view.From),
            ahead = new[] { ahead.X, ahead.Y, ahead.Z }.Select(x => MathF.Round(x, 5)),
            cam = view.Steps.Select(s => Numbers(s.Pos).Append(MathF.Round(s.Pitch, 2)).Append(MathF.Round(s.Yaw, 2))),
            path = view.Path.Select(p => p is { } x ? Numbers(x) : null)
        };
    }

    /// <summary>A made-up flight for the preview, so the bullet can be seen and heard without CS2.</summary>
    public static object Sample()
    {
        var from = new Vec3(0, 0, 64);
        var to = new Vec3(1100, 60, 50);
        var view = BulletCamera.OpenAir(from, to);
        return Data(view with { VictimName = "Player Two" }, "Player One");
    }

    /// <summary>The addresses of the sound files that exist: shot, flight and hit.</summary>
    public static Dictionary<string, string> Sounds()
    {
        var found = new Dictionary<string, string>();
        foreach (var name in SoundNames)
            if (Templates.SoundExtensions.Select(e => name + e).FirstOrDefault(f => File.Exists(Path.Combine(SoundsFolder, f))) is { } file)
                found[name] = "/assets/sounds/bullet/" + file;
        return found;
    }

    private static IEnumerable<float> Numbers(Vec3 p) => new[] { p.X, p.Y, p.Z }.Select(x => MathF.Round(x, 1));

    private static string ReadScript()
    {
        using var s = typeof(BulletOverlay).Assembly.GetManifestResourceStream("bullet.js")!;
        return new StreamReader(s).ReadToEnd();
    }
}
