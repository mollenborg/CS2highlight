using System.Text.RegularExpressions;

namespace CS2highlight.Tests;

public static class BulletTests
{
    /// <summary>The stage with a second enemy, "w", far enough away for the bullet camera.</summary>
    private static Stage Far(params (Vec3, Vec3)[] walls) =>
        new Stage(walls).Player("w", Team.CT, _ => new Vec3(1200, 300, 0), 180, 3);

    private static List<BulletView> Find(Stage s) => BulletCamera.Find(s.Data, s.Data.Kills[^1], out _);

    private static string Names(List<BulletView> b) => b.Count == 0 ? "none" : string.Join(", ", b.Select(a => a.Name));

    public static void AnOpenMapGivesAllThreeAngles()
    {
        var b = Find(Far().Kill(Stage.T, "s", "w", "awp"));
        Test.Equal("beside, behind, from the victim", Names(b));
        var victim = new Vec3(1200, 300, 40);
        foreach (var a in b)
        {
            var end = a.Steps[^1];
            var left = (end.Pos - victim).Length;
            Test.True(a.Name == "from the victim" ? left < 170 : left is > 170 and < 300, $"{a.Name} ends near the victim, with room for him to fall ({left:0})");
            var speeds = a.Steps.Zip(a.Steps.Skip(1)).Select(x => (x.Second.Pos - x.First.Pos).Length).ToList();
            Test.True(speeds[0] < 0.2 && speeds[^1] < 0.2, $"{a.Name} starts and stops softly");
        }
        Test.Equal("4 4 3", string.Join(" ", b.Select(a => a.FlightSeconds)));
    }

    public static void TheBulletGoesOnWhenTheCameraStops()
    {
        foreach (var end in (float[])[330, 600, 1200, 3000])
        {
            var s = new Stage().Player("w", Team.CT, _ => new Vec3(end, 0, 0), 180, 3).Kill(Stage.T, "s", "w", "awp");
            foreach (var a in Find(s).Where(a => a.Name != "from the victim"))
            {
                float Gap(int i) => (a.Path[i]!.Value - a.Steps[i].Pos).Length;
                int hit = a.HitStep, followed = (a.Steps.Count - 1) / 2;
                Test.True(Gap(hit) > Gap(followed) + 45, $"{end}, {a.Name}: far from the camera when it hits ({Gap(followed):0} -> {Gap(hit):0})");
                var speeds = Enumerable.Range(followed, hit - followed).Select(i => (a.Path[i + 1]!.Value - a.Path[i]!.Value).Length).ToList();
                Test.True(speeds[^1] >= speeds[0] * 0.95f, $"{end}, {a.Name}: does not slow down");
            }
        }
    }

    public static void ACorridorBringsTheCameraCloser()
    {
        // The bullet goes along the x axis between two walls, 65 units to each side
        var s = new Stage(Stage.WallY(65), Stage.WallY(-65, -16)).Player("w", Team.CT, _ => new Vec3(1200, 0, 0), 180, 3);
        var b = Find(s.Kill(Stage.T, "s", "w", "awp"));
        Test.True(b.Count > 0, "there is a way");
        Test.True(b.SelectMany(a => a.Steps).All(p => MathF.Abs(p.Pos.Y) < 50 && p.Pos.Z > 0), "the camera stays between the walls");
    }

    public static void TheCameraStartsWhereTheShotIsSeenFrom()
    {
        var s = Far().Kill(Stage.T, "s", "w", "awp");
        foreach (var a in Find(s).Where(a => a.Name != "from the victim"))
        {
            var ahead = (new Vec3(1200, 300, 60) - a.From) * (1 / (new Vec3(1200, 300, 60) - a.From).Length);
            var from = a.Steps[0].Pos - a.From;
            Test.Near(46, Vec3.Dot(from, ahead), 1.5, $"{a.Name}: just outside the barrel");
            Test.True((from - ahead * Vec3.Dot(from, ahead)).Length < 3, $"{a.Name}: in the line of the shot");
            var way = a.Steps.Select(p => Vec3.Dot(p.Pos - a.From, ahead)).ToList();
            Test.True(way.Zip(way.Skip(1)).All(x => x.Second > x.First - 0.05), $"{a.Name}: never backwards");
        }
    }

    public static void OnlyCleanSniperKills()
    {
        Test.Equal("none", Names(Find(Far().Kill(Stage.T, "s", "w", "ak47"))), "rifle");
        Test.Equal("none", Names(Find(Far().Kill(Stage.T, "s", "w", "awp", penetrated: 1))), "wallbang");
        Test.Equal("none", Names(Find(Far().Kill(Stage.T, "s", "w", "awp", smoke: true))), "smoke");
        var near = new Stage().Player("n", Team.CT, _ => new Vec3(200, 0, 0), 180, 4).Kill(Stage.T, "s", "n", "awp");
        Test.True(BulletCamera.Find(near.Data, near.Data.Kills[0], out var why).Count == 0 && why.StartsWith("too close (5 m"), "too close: " + why);
    }

    public static void AKillAtTenMetresIsEnough()
    {
        var b = Find(new Stage().Kill(Stage.T, "s", "v", "awp"));
        Test.True(b.Count >= 2 && b[0].FlightSeconds is > 2.4 and < 2.6, Names(b));
    }

    public static void OtherShotsAreNeitherHeadshotNorNoscope()
    {
        List<string> Tags(string weapon, HighlightOptions o) =>
            HighlightFinder.Find(Far().Kill(Stage.T, "s", "w", weapon).Data, ["s"], o).SelectMany(h => h.Tags).ToList();
        Test.Equal(0, Tags("awp", new HighlightOptions()).Count, "off by default");
        Test.Equal("AWP other shot", string.Join(",", Tags("awp", new HighlightOptions { AwpOther = true })));
        Test.Equal("scout other shot", string.Join(",", Tags("ssg08", new HighlightOptions { ScoutOther = true })));
        Test.Equal(0, Tags("ssg08", new HighlightOptions { AwpOther = true }).Count);
    }

    private static Highlight Clip(Stage s)
    {
        var clip = HighlightFinder.Find(s.Data, ["s"], new HighlightOptions { AwpOther = true, MinMultiKill = 1 }).Single();
        CameraAssigner.Assign(s.Data, [clip], new CameraChoices([], "", true, true, 0.3f, 40));
        return clip;
    }

    public static void TheAnglesAreInTheDropdown()
    {
        var clip = Clip(Far().Kill(Stage.T, "s", "w", "awp"));
        Test.Equal("Bullet: beside · 6.5 s|Bullet: behind · 6.5 s|Bullet: from the victim · 5.5 s|" +
            "Bullet: beside, plain · 6.5 s|Bullet: behind, plain · 6.5 s|Bullet: from the victim, plain · 5.5 s",
            string.Join("|", clip.ViewOptions.Where(v => v.Kind == ViewKind.Bullet).Select(v => v.Label)));
        Test.True(clip.SelectedView.Kind != ViewKind.Bullet, "never chosen by itself");
        Test.Equal("", clip.NoBulletWhy);

        var normal = clip.FilmSeconds;
        clip.SelectedView = clip.ViewOptions.First(v => v.Kind == ViewKind.Bullet);
        Test.Near(6.5, clip.FilmSeconds, 0.01, "a second before the shot, and the flight");
        Test.True(normal > 5.6, "the whole clip before");

        Test.Equal("through smoke", Clip(Far().Kill(Stage.T, "s", "w", "awp", smoke: true)).NoBulletWhy);
        Test.Equal("", Clip(Far().Kill(Stage.T, "s", "w")).NoBulletWhy, "a rifle kill says nothing");
    }

    public static void ThePlainBulletFliesTheSameWay()
    {
        var views = Clip(Far().Kill(Stage.T, "s", "w", "awp")).ViewOptions.Select(v => v.Bullet).OfType<BulletView>().ToList();
        foreach (var plain in views.Where(v => v.Plain))
        {
            var large = views.Single(v => !v.Plain && v.Name == plain.Name);
            Test.True(plain.Steps.SequenceEqual(large.Steps) && plain.Path.SequenceEqual(large.Path), $"{plain.Name}: same camera and path");
            string Page(BulletView v) => System.Text.Json.JsonSerializer.Serialize(BulletOverlay.Data(v, "s"));
            Test.True(Page(plain).Contains("\"plain\":true") && Page(large).Contains("\"plain\":false"), $"{plain.Name}: the page knows");
        }
        Test.Equal(3, views.Count(v => v.Plain));
    }

    public static void ThePlaylistFliesTheCamera()
    {
        Run(true, (folder, result) =>
        {
            var main = File.ReadAllText(Path.Combine(folder, "cs2hl.cfg"));
            Test.Equal("Before WarmUp Flight None", string.Join(" ", result.Entries.Select(e => e.Bullet)));
            Test.True(main.IndexOf("\nfps_max 120", StringComparison.Ordinal) is > 0 and var at && at < main.IndexOf("\nplaydemo", StringComparison.Ordinal), "fps_max before the demo");
            Test.True(File.ReadAllText(Path.Combine(folder, "cs2hl_end.cfg")).Contains("fps_max 237"), "the user's own value comes back");
            Test.True(main.Split('\n').All(l => l.Length < 500), "no line is too long for the console");

            // Every alias and file that is used exists
            var defined = Regex.Matches(main, @"^alias (\S+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToHashSet();
            foreach (Match m in Regex.Matches(main, @"(?:; |"")(hl_\w+)|alias \S+ ([+-]?hl_\w+)"))
            {
                var name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                Test.True(defined.Contains(name), $"{name} is not defined");
            }
            var files = Regex.Matches(main, @"exec(?:_async)? ([\w-]+)[""; ]").Select(m => m.Groups[1].Value).ToList();
            Test.Equal(3, files.Count, "the flight, the test and the clean-up");
            foreach (var f in files) Test.True(new FileInfo(Path.Combine(folder, f + ".cfg")).Length is > 0 and < 32_000, f);

            // The demo starts so its tick is the kill's just after the bullet is there: 3 ticks at half speed
            var lines = File.ReadAllLines(Path.Combine(folder, files.Single(f => Regex.IsMatch(f, @"_fly\d+$")) + ".cfg"));
            Test.True(lines[0] == "demo_goto" && lines[^1] == "demo_goto", "the tick is written at both ends");
            var resume = Array.FindIndex(lines, l => l.EndsWith("demo_resume"));
            var hit = result.Entries[2].Flight!.HitStep;
            Test.Near(0.13, (resume - 1 - hit) / 120.0 + 3 / 0.5 / 64, 0.01, "seconds from the hit to the kill");
            Test.Equal(3, Stage.T - result.Entries[2].Tick);

            // First-person: 1.7 s to settle and 1 s in the film, and then it is where the flight takes over
            Test.Near(3, Stage.T - result.Entries[0].Tick - 2.7 * 64, 0.6, "ticks from the end of first-person to the shot");
            Test.True(Regex.IsMatch(main, @"alias -hl_1 ""spec_mode 1.*spec_player \d+.*demo_resume"), "the shooter's own view");

            var loaded = PlaylistFile.Load(Path.Combine(folder, "cs2hl.cfg"));
            Test.True(result.Entries.Zip(loaded).All(x => x.First.Bullet == x.Second.Bullet && x.First.Tick == x.Second.Tick), "same steps from the file");
            Test.Near(5.5, loaded[2].Seconds, 0.01, "length of a flight and the hit");
        });
    }

    public static void TheBulletFliesFromTheGunToTheVictim()
    {
        var victim = new Vec3(1200, 300, 0);
        foreach (var a in Find(Far().Kill(Stage.T, "s", "w", "awp")))
        {
            var seen = a.Path.Select((p, i) => (Pos: p, Step: i)).Where(x => x.Pos != null).ToList();
            Test.Equal(a.Steps.Count, a.Path.Count, a.Name);
            Test.Near(a.Name == "from the victim" ? 42 : 66, (seen[0].Pos!.Value - a.From).Length, 5, $"{a.Name}: from the end of the barrel");
            Test.Equal(a.HitStep, seen[^1].Step, $"{a.Name}: gone after the hit");
            var end = seen[^1].Pos!.Value;
            Test.True(MathF.Abs(end.X - victim.X) < 25 && MathF.Abs(end.Y - victim.Y) < 25, $"{a.Name}: ends in the victim");
            var way = seen.Select(x => (x.Pos!.Value - a.From).Length).ToList();
            Test.True(way.Zip(way.Skip(1)).All(x => x.Second > x.First), $"{a.Name}: never backwards");
        }
    }

    public static void TheOverlayPageGetsTheFlight()
    {
        var view = Find(Far().Kill(Stage.T, "s", "w", "awp"))[0] with { VictimName = "</script><b>w" };
        var web = OverlayServer.Shared;
        const int port = 18765;
        using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}") };
        string Get(string url) => http.GetStringAsync(url).Result;
        try
        {
            web.StartAsync(port, false).Wait();
            Test.True(!Get("/overlay").Contains("Cs2hlBullet"), "nothing without a flight");
            Test.True(Get("/overlay?preview=1&bullet=1").Contains("Cs2hlBullet.run("), "the preview has its own");

            web.ArmFlight(BulletOverlay.Data(view, "s"));
            var page = Get("/overlay");
            Test.True(page.Contains("Cs2hlBullet.run(") && !page.Contains("<b>w"), "the flight, with a safe name");
            var gen = Regex.Match(page, @"""gen"":(\d+)").Groups[1].Value;
            Test.Equal(System.Net.HttpStatusCode.NoContent, http.GetAsync("/api/flight?gen=0").Result.StatusCode, "an old page");
            Test.True(!web.WaitForFlightPageAsync(0.1, default).Result, "OBS has not loaded it");
            Get($"/api/state?page=overlay&gen={gen}");
            Test.True(web.WaitForFlightPageAsync(0.5, default).Result, "OBS has loaded it");

            var start = http.GetAsync($"/api/flight?gen={gen}");
            Test.True(!start.Wait(150), "waits for CS2");
            web.StartFlight(0);
            Test.True(start.Wait(1000) && start.Result.StatusCode == System.Net.HttpStatusCode.OK, "starts");
            Test.True(start.Result.Content.ReadAsStringAsync().Result.Contains("elapsed"), "tells how long ago");
            web.ClearFlight();
            Test.True(!Get("/overlay").Contains("Cs2hlBullet"), "gone in the next clip");
        }
        finally
        {
            web.StopAsync().Wait();
        }
    }

    public static void WithoutItNothingIsLocked()
    {
        Run(false, (folder, result) =>
        {
            var main = File.ReadAllText(Path.Combine(folder, "cs2hl.cfg"));
            Test.True(!main.Contains("fps_max") && !main.Contains("sv_cheats") && !main.Contains("r_dof"), "the cfg is as before");
            Test.True(main.Contains("bind \"KP_DEL\" \"disconnect\""), "the stop key");
            Test.Equal(1, Directory.GetFiles(folder).Length, "files");
        });
    }

    private static void Run(bool bullets, Action<string, ExportResult> check)
    {
        var s = Far().Kill(Stage.T, "s", "w", "awp");
        var folder = Directory.CreateTempSubdirectory("cs2hl-test").FullName;
        try
        {
            var clip = Clip(s);
            if (bullets) clip.SelectedView = clip.ViewOptions.First(v => v.Kind == ViewKind.Bullet);
            var result = Cs2Exporter.Export(s.Data, [clip],
                new ExportOptions { CsgoFolder = folder, CopyDemo = false, OwnFpsMax = "237" });
            check(Path.Combine(folder, "cfg"), result);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
