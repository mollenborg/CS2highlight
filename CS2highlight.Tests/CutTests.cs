namespace CS2highlight.Tests;

public static class CutTests
{
    private const int T = Stage.T;

    /// <summary>Demo Dojo's cases for moving a cut out of a spray: 26 ticks before it, 13 after it.</summary>
    public static void ACutIsNeverInsideASpray()
    {
        int? Cut(int firstShot) => CutPlanner.Move(904, 1000 - 64, 1000 - 256, [(firstShot, 1000)], 26, 13);
        Test.Equal(774, Cut(800));
        Test.Equal(754, Cut(780));
        Test.Equal(null, Cut(760), "a spray of more than four seconds");
        Test.Equal(904, CutPlanner.Move(904, 936, 744, [(100, 200)], 26, 13), "no spray in the way");
    }

    private static string OneKill(params int[] shotsBefore) =>
        new Stage().Shots("s", "ak47", shotsBefore.Select(t => T + t).ToArray()).Kill(T, "s", "v").Cuts(700, 1448);

    public static void TheViewChangesBeforeTheKill()
    {
        Test.Equal($"700 eyes, {T - 96} side", OneKill());
        Test.Equal($"700 eyes, {T - 96} side", OneKill(-200, -170, -5), "earlier shots are not in the way");
        Test.Equal($"700 eyes, {T - 153} side", OneKill(-127, -122, -63, -10), "0.4 s before the first shot");
        Test.Equal($"700 eyes, {T - 106} side", OneKill(-80, -20));
        Test.Equal($"700 eyes, {T - 77} side", OneKill(-130, -90), "just after an earlier spray");
        Test.Equal($"700 eyes, {T - 156} side", OneKill(-130, -70), "or before it, when that would be too late");
    }

    public static void ALongSprayGivesOneView() =>
        Test.Equal("one view", OneKill(Enumerable.Range(0, 30).Select(i => -290 + i * 10).ToArray()));

    public static void KillsCloseTogetherShareAView()
    {
        var s = new Stage().Player("w", Team.CT, _ => new Vec3(420, 60, 0), 180, 3);
        s.Kill(T, "s", "v").Kill(T + 100, "s", "w");
        Test.Equal($"700 eyes, {T - 96} side", s.Cuts(700, T + 230));
    }

    public static void OwnEyesBetweenTwoCameras()
    {
        var s = new Stage().Player("w", Team.CT, _ => new Vec3(420, 60, 0), 180, 3).Player("x", Team.CT, _ => new Vec3(380, -60, 0), 180, 4);
        s.Kill(T, "s", "v").Kill(T + 400, "s", "w").Kill(T + 800, "s", "x");
        Test.Equal($"700 eyes, {T - 96} side, {T + 304} eyes, {T + 704} side", s.Cuts(700, T + 1000));
    }

    public static void AKillThroughAWallIsSeenThroughHisOwnEyes()
    {
        var plan = new Stage().Kill(T, "s", "v", penetrated: 1).Cuts(700, 1448);
        Test.Equal($"700 killer, {T - 96} eyes", plan);
    }

    public static void KnifeAndGrenadeClipsKeepTheirOwnView()
    {
        Test.Equal("one view", new Stage().Kill(T, "s", "v", "knife_t").Cuts(700, 1448));
        Test.Equal("one view", new Stage().Kill(T, "s", "v", "hegrenade").Cuts(700, 1448));
    }

    public static void AClutchOpensWithAnOverview()
    {
        var plan = new Stage().Kill(T, "s", "v").Cuts(700, 1448, "1v2 clutch");
        Test.True(plan.StartsWith("700 overview, "), plan);
    }

    public static void AShortClipHasOneView() =>
        Test.Equal("one view", new Stage().Kill(T, "s", "v").Cuts(T - 128, T + 64));
}
