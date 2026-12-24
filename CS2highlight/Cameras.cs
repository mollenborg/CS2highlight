using System.Globalization;
using System.Text.RegularExpressions;

namespace CS2highlight;

public readonly record struct Vec3(float X, float Y, float Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, float f) => new(a.X * f, a.Y * f, a.Z * f);
    public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);
    public float Length2D => MathF.Sqrt(X * X + Y * Y);
}

/// <summary>What a camera is for, decided by its name.</summary>
public enum CameraKind { Normal, Spawn, BombSite, DefuseSite }

/// <summary>Camera from the camera file. Pitch/Yaw are set if the line had "setang".</summary>
public sealed record CameraSpot(string Name, float X, float Y, float Z, float? Pitch = null, float? Yaw = null)
{
    public bool HasAngles => Pitch.HasValue && Yaw.HasValue;

    /// <summary>
    /// "T-spawn"/"CT spawn" → Spawn, "A-bomb-site" → BombSite, "B-defuse-site" → DefuseSite, anything else → Normal.
    /// Several cameras of the same kind are allowed (e.g. "A-bomb-site 2"); one is picked at random.
    /// </summary>
    public CameraKind Kind
    {
        get
        {
            var n = Name.ToLowerInvariant();
            if (n.Contains("spawn")) return CameraKind.Spawn;
            if (n.Contains("bomb")) return CameraKind.BombSite;
            if (n.Contains("defuse")) return CameraKind.DefuseSite;
            return CameraKind.Normal;
        }
    }

    /// <summary>'A' or 'B' for site cameras (first letter of the name), otherwise '\0'.</summary>
    public char Site
    {
        get
        {
            var c = Name.TrimStart().Length > 0 ? char.ToUpperInvariant(Name.TrimStart()[0]) : '\0';
            return c is 'A' or 'B' ? c : '\0';
        }
    }
}

/// <param name="Share">Checked auto cameras: the part of the clip where the player can be seen (0–1).</param>
public sealed record CameraShot(CameraSpot Spot, float Pitch, float Yaw, float Distance = 0, float? Share = null)
{
    /// <summary>Distance in meters (1 unit ≈ 1 inch).</summary>
    public float Meters => Distance / 39.37f;

    public string SpecGoto =>
        string.Create(CultureInfo.InvariantCulture,
            $"spec_goto {Spot.X:0.##} {Spot.Y:0.##} {Spot.Z:0.##} {Pitch:0.##} {Yaw:0.##}");
}

/// <summary>
/// Reads cam_&lt;map&gt;.cfg, e.g. cam_inferno.cfg. A line is a camera name + the output of 'getpos':
///   T-spawn;-2102.640625 635.241455 233.857651;setang 23.712042 -44.581783 0.000000
/// The numbers are x y z (setpos) and pitch yaw roll (setang). The old format "A;45.2;34.6;200.1;" also works.
/// Lines without at least three numbers (header, empty lines, // comments) are skipped.
/// </summary>
public static class Cameras
{
    /// <summary>Aim at the chest rather than the feet (the player's origin is at the feet).</summary>
    private const float AimHeight = 48f;

    private static readonly Regex Number = new(@"-?\d+(?:\.\d+)?", RegexOptions.Compiled);

    public static string FileNameFor(string mapName) => $"cam_{ShortMapName(mapName)}.cfg";

    /// <summary>"de_nuke" → "nuke".</summary>
    public static string ShortMapName(string mapName)
    {
        var m = mapName.Trim().ToLowerInvariant();
        foreach (var prefix in new[] { "de_", "cs_", "ar_" })
            if (m.StartsWith(prefix)) return m[prefix.Length..];
        return m;
    }

    public static (List<CameraSpot> cameras, string path) Load(string folder, string mapName)
    {
        var path = Path.Combine(folder, FileNameFor(mapName));
        if (!File.Exists(path))
        {
            // Also accept cam_de_nuke.cfg
            var alt = Path.Combine(folder, $"cam_{mapName.Trim().ToLowerInvariant()}.cfg");
            if (File.Exists(alt)) path = alt;
            else return ([], path);
        }

        var list = new List<CameraSpot>();
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//")) continue;

            var sep = line.IndexOf(';');
            if (sep <= 0) continue;

            var name = line[..sep].Trim();
            var numbers = Number.Matches(line[(sep + 1)..])
                .Select(m => float.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture))
                .ToList();
            if (numbers.Count < 3) continue;

            float? pitch = numbers.Count >= 5 ? numbers[3] : null;
            float? yaw = numbers.Count >= 5 ? numbers[4] : null;
            list.Add(new CameraSpot(name, numbers[0], numbers[1], numbers[2], pitch, yaw));
        }
        return (list, path);
    }

    /// <summary>
    /// The <paramref name="count"/> nearest cameras that can see the action, best first.
    /// A camera with a direction in the file (setang) keeps its yaw locked and only adjusts pitch
    /// (up/down); it is skipped if the player is more than <paramref name="maxYawOffset"/> degrees
    /// to the side of where it points (e.g. behind it). A camera without a direction turns freely.
    /// </summary>
    /// <param name="other">The other party (the victim). The aim point is moved <paramref name="shiftFraction"/>
    /// of the way toward it, at most <paramref name="maxShift"/> units, so the player stays in frame.
    /// Cameras that can also see the other party are preferred.</param>
    public static List<CameraShot> NearestN(IReadOnlyList<CameraSpot> cameras, Vec3 player, int count,
        Vec3? other = null, float shiftFraction = 0f, float maxShift = 400f, float maxYawOffset = 40f)
    {
        var target = player with { Z = player.Z + AimHeight };
        Vec3? otherTarget = other is { } ot ? ot with { Z = ot.Z + AimHeight } : null;

        var candidates = new List<(CameraSpot cam, float score)>();
        foreach (var c in cameras)
        {
            if (c.Yaw is { } yaw && YawOffset(c, target, yaw) > maxYawOffset)
                continue;

            var score = DistSq(c, target);
            // Prefer cameras where the victim is in view too
            if (c.Yaw is { } y2 && otherTarget is { } o2 && YawOffset(c, o2, y2) > maxYawOffset)
                score *= 4;
            candidates.Add((c, score));
        }

        return candidates
            .OrderBy(x => x.score)
            .Take(count)
            .Select(x => ShotFor(x.cam, target, otherTarget, shiftFraction, maxShift))
            .ToList();
    }

    private static CameraShot ShotFor(CameraSpot cam, Vec3 target, Vec3? otherTarget, float shiftFraction, float maxShift)
    {
        var distance = MathF.Sqrt(DistSq(cam, target));

        if (otherTarget is { } o && shiftFraction > 0)
        {
            var dx = o.X - target.X;
            var dy = o.Y - target.Y;
            var dz = o.Z - target.Z;
            var dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            // Limit the shift to about 20° from the player as seen from the camera (tan 20° ≈ 0.36),
            // otherwise the player leaves the frame when the camera is close.
            var limit = MathF.Min(maxShift, distance * 0.36f);
            if (dist > 1f)
            {
                var shift = MathF.Min(dist * shiftFraction, limit) / dist;
                target = new Vec3(target.X + dx * shift, target.Y + dy * shift, target.Z + dz * shift);
            }
        }

        var shot = cam.Yaw is { } fixedYaw
            ? new CameraShot(cam, PitchTo(cam, target), fixedYaw)
            : Aim(cam, target);
        return shot with { Distance = distance };
    }

    /// <summary>How many degrees the target is to the side of the camera's yaw (0-180).</summary>
    private static float YawOffset(CameraSpot cam, Vec3 target, float yaw)
    {
        var toTarget = MathF.Atan2(target.Y - cam.Y, target.X - cam.X) * 180f / MathF.PI;
        var diff = (toTarget - yaw) % 360f;
        if (diff > 180f) diff -= 360f;
        if (diff < -180f) diff += 360f;
        return MathF.Abs(diff);
    }

    private static float PitchTo(CameraSpot cam, Vec3 target)
    {
        var dx = target.X - cam.X;
        var dy = target.Y - cam.Y;
        var dz = target.Z - cam.Z;
        // Source engine: positive pitch = look down
        return -MathF.Atan2(dz, MathF.Sqrt(dx * dx + dy * dy)) * 180f / MathF.PI;
    }

    private static float DistSq(CameraSpot c, Vec3 t) => Sq(c.X - t.X) + Sq(c.Y - t.Y) + Sq(c.Z - t.Z);

    /// <summary>
    /// Spawn camera: the name contains "spawn" and starts with "CT" or "T" (e.g. "T-spawn", "CT spawn").
    /// If there are several for the team, one is picked at random.
    /// </summary>
    public static CameraSpot? FindSpawn(IReadOnlyList<CameraSpot> cameras, Team team)
    {
        var matches = cameras.Where(c =>
        {
            if (c.Kind != CameraKind.Spawn) return false;
            var n = c.Name.Trim().ToLowerInvariant();
            var isCt = n.StartsWith("ct");
            var isT = !isCt && n.StartsWith('t');
            return (team == Team.CT && isCt) || (team == Team.T && isT);
        }).ToList();
        return matches.Count == 0 ? null : matches[Random.Shared.Next(matches.Count)];
    }

    /// <summary>Bomb-site or defuse-site cameras for a site ('A'/'B'; '\0' = any site).</summary>
    public static List<CameraSpot> SiteCameras(IReadOnlyList<CameraSpot> cameras, CameraKind kind, char site) =>
        cameras.Where(c => c.Kind == kind && (site == '\0' || c.Site == site)).ToList();

    /// <summary>Guesses the site of a position from the nearest bomb-/defuse-site camera.</summary>
    public static char SiteFromPosition(IReadOnlyList<CameraSpot> cameras, Vec3 pos)
    {
        var siteCams = cameras.Where(c => c.Kind is CameraKind.BombSite or CameraKind.DefuseSite && c.Site != '\0').ToList();
        return siteCams.Count == 0 ? '\0' : siteCams.MinBy(c => DistSq(c, pos))!.Site;
    }

    /// <summary>Use the angle from the file (setang) if present, otherwise aim at the players.</summary>
    public static CameraShot FixedOrAim(CameraSpot cam, Vec3 player) =>
        cam.HasAngles ? new CameraShot(cam, cam.Pitch!.Value, cam.Yaw!.Value) : AimAtPlayer(cam, player);

    /// <summary>Aim the camera at a point (the player's feet + aim height).</summary>
    public static CameraShot AimAtPlayer(CameraSpot cam, Vec3 player) =>
        Aim(cam, player with { Z = player.Z + AimHeight });

    /// <summary>Aim the camera at an exact point.</summary>
    public static CameraShot AimAt(CameraSpot cam, Vec3 target) => Aim(cam, target);

    private static CameraShot Aim(CameraSpot cam, Vec3 target)
    {
        var dx = target.X - cam.X;
        var dy = target.Y - cam.Y;
        var dz = target.Z - cam.Z;
        var yaw = MathF.Atan2(dy, dx) * 180f / MathF.PI;
        var pitch = -MathF.Atan2(dz, MathF.Sqrt(dx * dx + dy * dy)) * 180f / MathF.PI;
        return new CameraShot(cam, pitch, yaw);
    }

    private static float Sq(float v) => v * v;
}
