namespace CS2highlight;

/// <summary>The camera settings of the main window, read before the work moves to the background.</summary>
/// <param name="FileCameras">Cameras from cam_&lt;map&gt;.cfg.</param>
/// <param name="FileNote">About the camera file, for the status line.</param>
/// <param name="ByDefault">Clips start on a camera (else first-person).</param>
/// <param name="Cuts">Clips start on auto cuts where there is time for more than one view.</param>
/// <param name="Shift">How far toward the victim a camera aims (0–0.5).</param>
/// <param name="MaxYaw">File cameras: how far to the side the action may be.</param>
public sealed record CameraChoices(IReadOnlyList<CameraSpot> FileCameras, string FileNote, bool ByDefault, bool Cuts,
    float Shift, float MaxYaw);

/// <summary>Fills each clip's view dropdown: first-person, auto cuts, bullet camera, victim view, auto cameras and the nearest file cameras.</summary>
public static class CameraAssigner
{
    /// <returns>A line for the window about what was found.</returns>
    public static string Assign(DemoData data, IReadOnlyList<Highlight> highlights, CameraChoices o)
    {
        var planner = new CutPlanner(data, new ClipCameras(data));
        var cameras = o.FileCameras;
        int withCamera = 0, withCuts = 0;

        foreach (var h in highlights)
        {
            // Bomb explosion / defuse: a camera built on the fly from the bomb's position (first choice),
            // then any bomb-site / defuse-site cameras from the camera file.
            if (h.SiteCameraKind != CameraKind.Normal && SiteShots(data, h, cameras) is { Count: > 0 } siteShots)
            {
                h.BuildViewOptions(siteShots, null, selectFirstCamera: true);
                withCamera++;
                continue;
            }

            // Part 2 of a dual grenade clip follows the victim: an auto camera centred on the victim by default
            var victimPart = h.DualPart == 2;
            var clipShift = victimPart ? 0f : o.Shift;

            // On-the-fly cameras (primary), checked through the clip. Clips without a kill of their own (e.g. a massacre)
            // and dual clips are built around a fixed point instead.
            var (autoShots, wholeClip) = h.DualGroup == 0 ? planner.Dropdown(h, clipShift) : ([], false);
            var cuts = h.DualGroup == 0 ? planner.Plan(h, clipShift) : null;
            var fixedPoint = h.DualGroup != 0 || (h.OwnDeath == null && planner.KeyMoments(h).Count == 0);
            if (fixedPoint && h.FocusPos is { } focus)
            {
                autoShots = KillCamera.Build(data.Space, focus, h.OtherPos, clipShift);
                wholeClip = autoShots.Count > 0;
            }

            // In the victim part the camera's "killer" is the victim (the grenade is the other point): name it so
            if (victimPart)
                autoShots = autoShots.Select(a => a with
                {
                    Spot = a.Spot with { Name = a.Spot.Name == "auto killer" ? "auto victim" : a.Spot.Name + " (victim)" }
                }).ToList();

            var shots = cameras.Count > 0 && h.FocusPos is { } pos
                ? Cameras.NearestN(cameras, pos, 3, h.OtherPos, clipShift, maxYawOffset: o.MaxYaw)
                : new List<CameraShot>();

            // Camera nearest the victim, aimed at the victim (shifted toward the attacker)
            var victimCam = cameras.Count > 0 && h.VictimPos is { } vpos
                ? Cameras.NearestN(cameras, vpos, 1, h.KillerPos, o.Shift, maxYawOffset: o.MaxYaw).FirstOrDefault()
                : null;

            // Only start on a camera that shows the player through the clip; otherwise first-person
            // (the other cameras are still in the dropdown)
            var startOnCamera = victimPart
                ? autoShots.Count > 0 || shots.Count > 0 // victim part: any camera beats first-person
                : o.ByDefault && wholeClip;
            h.BuildViewOptions(shots, victimCam, startOnCamera, autoCameras: autoShots, cuts: cuts,
                selectCuts: cuts != null && o.ByDefault && o.Cuts);
            if (autoShots.Count > 0 || shots.Count > 0 || victimCam != null) withCamera++;
            if (cuts != null) withCuts++;
        }

        var withBullet = BulletCamera.Assign(data, highlights);
        var space = data.SpaceFile.Length > 0 ? $"auto cameras + {data.SpaceFile}" : "auto cameras (this demo only)";
        return $"{space} · {o.FileNote} · camera available for {withCamera} of {highlights.Count} clips · auto cuts for {withCuts} · bullet camera for {withBullet}";
    }

    private static List<CameraShot> SiteShots(DemoData data, Highlight h, IReadOnlyList<CameraSpot> cameras)
    {
        var target = h.SiteTarget ?? h.FocusPos;
        var shots = new List<CameraShot>();
        if (target is { } bomb && BombCamera.Build(data.Space, bomb, h.SiteCameraKind, h.Site) is { } auto) shots.Add(auto);
        if (cameras.Count == 0) return shots;

        var site = h.Site != '\0' ? h.Site : target is { } st ? Cameras.SiteFromPosition(cameras, st) : '\0';
        shots.AddRange(Cameras.SiteCameras(cameras, h.SiteCameraKind, site)
            .OrderBy(_ => Random.Shared.Next())
            .Select(c => target is { } t ? Cameras.FixedOrAim(c, t) : new CameraShot(c, c.Pitch ?? 0, c.Yaw ?? 0)));
        return shots;
    }
}
