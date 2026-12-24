namespace CS2highlight.Tests;

/// <summary>Positions and angles are the ones Demo Dojo's own code gives for the same set-up.</summary>
public static class CameraTests
{
    private static void Is(PlacedCamera? c, double x, double y, double z, double pitch, double yaw)
    {
        Test.True(c != null, "no camera found");
        Test.Near(x, c!.Position.X, 0.1, "x");
        Test.Near(y, c.Position.Y, 0.1, "y");
        Test.Near(z, c.Position.Z, 0.1, "z");
        Test.Near(pitch, c.Pitch, 0.02, "pitch");
        Test.Near(yaw, c.Yaw, 0.02, "yaw");
    }

    public static void FromTheSide() => Is(new Stage().Find(CameraAngle.Side), 92.8, 258.7, 104, 12.15, -84.01);

    public static void OverTheShoulder() => Is(new Stage().Find(CameraAngle.Shoulder), -110, -36, 88, 5.83, 5.27);

    public static void ThePlayerAlone() => Is(new Stage().Find(CameraAngle.PlayerOnly), -183.8, 183.8, 104, 8.96, -31.18);

    /// <summary>The victim must be clearly visible too, so the camera stands closer to him.</summary>
    public static void FromBehind() => Is(new Stage().Find(CameraAngle.Behind), -99.5, 240.2, 104, 9.76, -47.58);

    public static void InACorridorOnlyTheShoulderWorks()
    {
        var stage = new Stage(Stage.WallY(100), Stage.WallY(-100, -16));
        Test.True(stage.Find(CameraAngle.Side) == null, "there is no room at the side");
        Is(stage.Find(CameraAngle.Shoulder), -110, -36, 88, 5.83, 5.27);
    }

    public static void AWallMovesTheCameraToTheOtherSide()
    {
        var c = new Stage(Stage.WallY(100)).Find(CameraAngle.Side);
        Test.True(c != null && c.Position.Y < 0, "the camera must be on the free side");
    }

    public static void SmokeMovesTheCamera()
    {
        Is(new Stage().Smoke(200, 0, 64).Find(CameraAngle.Side), 200, -360, 104, 8.63, 102.53);
        Is(new Stage().Smoke(200, -300, 64).Find(CameraAngle.Side), 92.8, 258.7, 104, 12.15, -84.01);
    }

    public static void TooFarApart()
    {
        var stage = new Stage();
        stage.Player("w", Team.CT, _ => new Vec3(1600, 0, 0), 180, 3);
        var c = new ClipCameras(stage.Data).Find(CameraAngle.Side, 1224, 1448, [new KeyMoment(Stage.T, "s", "w")]);
        Test.True(c == null, "1600 units is too long for a camera at the side");
    }

    public static void APlayerWalkingThroughTheCamera()
    {
        // He walks along y = 258.7, where the camera would stand, long before the kill
        var stage = new Stage();
        stage.Player("w", Team.T, t => new Vec3((t - 1224) * 3, 258.7f, 40), 0, 3, diesAt: 1300);
        var c = stage.Find(CameraAngle.Side);
        Test.True(c != null && (c.Position - new Vec3(92.8f, 258.7f, 104)).Length > 40, "the camera must stand somewhere else");
    }

    public static void ThePlayerMustStayInView()
    {
        // He runs away behind a wall right after the kill
        var stage = new Stage((new Vec3(-600, -600, 0), new Vec3(-500, 600, 300)));
        stage.Player("r", Team.T, t => t < 1330 ? new Vec3(0, 0, 0) : new Vec3(MathF.Max(-900, (t - 1330) * -12f), 0, 0), 0, 3);
        KeyMoment[] keys = [new KeyMoment(Stage.T, "r", "v")];
        var cameras = new ClipCameras(stage.Data);
        Test.True(cameras.Find(CameraAngle.Shoulder, 1224, 1900, keys) == null, "gone most of the clip");
        Test.True(cameras.Find(CameraAngle.Shoulder, 1224, 1328, keys) != null, "fine up to the kill");
    }
}
