namespace CS2highlight.Tests;

public static class SightTests
{
    public static void PositionsBetweenSamplesAreInterpolated()
    {
        var t = new Tracks();
        t.Add("a", 100, new Vec3(0, 0, 0), 0, 170, 0);
        t.Add("a", 104, new Vec3(40, 0, 0), 0, -170, 1);
        var p = t.At("a", 102)!.Value;
        Test.Near(20, p.Feet.X, 0.01, "x");
        Test.Near(180, MathF.Abs(Angles.Wrap(p.Yaw)), 0.01, "yaw goes the short way round");
        Test.Near(0.5, p.Duck, 0.01, "duck");
        Test.True(t.At("a", 99) == null, "nothing is known before the first sample");
    }

    public static void ADeadPlayerStaysWhereHeDied()
    {
        var t = new Tracks();
        t.Add("a", 100, new Vec3(5, 0, 0), 0, 0, 0);
        t.Add("a", 1000, new Vec3(900, 0, 0), 0, 0, 0);   // next round
        var p = t.At("a", 600)!.Value;
        Test.Equal(new Vec3(5, 0, 0), p.Feet);
        Test.True(!p.Alive, "he is dead");
        Test.True(t.At("a", 103)!.Value.Alive, "alive right after the last sample");
    }

    public static void ThePictureIs16By9()
    {
        // 90° at 4:3 is 106.26° across and 73.74° down at 16:9
        var lens = new Lens(default, 0, 0);
        Vec3 At(double degrees, bool up) => up
            ? new Vec3(1000, 0, (float)(1000 * Math.Tan(degrees * Math.PI / 180)))
            : new Vec3(1000, (float)(1000 * Math.Tan(degrees * Math.PI / 180)), 0);
        Test.True(lens.Shows(At(53, false)) && !lens.Shows(At(53.3, false)), "53.13° to each side");
        Test.True(lens.Shows(At(36.8, true)) && !lens.Shows(At(37, true)), "36.87° up");
        Test.True(!lens.Shows(new Vec3(-10, 0, 0)), "nothing behind the camera");
        Test.True(!lens.Shows(At(50, false), 0.8f), "outside the middle 80 %");
    }

    public static void WallsBlockTheViewButTheirMarginDoesNot()
    {
        var g = new Stage(Stage.WallY(100)).Data.Space.Geometry!;
        Test.True(!g.Blocks(new Vec3(0, 85, 64), new Vec3(800, 85, 64), 16), "a line 15 units from the wall is free");
        Test.True(g.Blocks(new Vec3(0, 0, 64), new Vec3(0, 300, 64), 16), "a line through the wall is not");
        Test.True(!g.IsCameraSpot(new Vec3(0, 80, 64)), "a camera keeps its distance from the wall");
        Test.True(g.IsCameraSpot(new Vec3(0, 60, 64)), "and may stand 40 units from it");
    }

    public static void SmokeHidesWhatIsBehindIt()
    {
        var smoke = new[] { new SmokeCloud(100, 200, new Vec3(200, 0, 60)) };
        var (a, b) = (new Vec3(0, 0, 60), new Vec3(400, 0, 60));
        Test.True(Sight.ThroughSmoke(a, b, 150, smoke), "through the middle");
        Test.True(!Sight.ThroughSmoke(a, b, 201, smoke), "gone after its time");
        Test.True(!Sight.ThroughSmoke(a with { Y = 150 }, b with { Y = 150 }, 150, smoke), "past its edge");
    }
}
