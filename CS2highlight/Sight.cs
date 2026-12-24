namespace CS2highlight;

// The rules in this file are translated from Demo Dojo (kerne/geometri/synlighed.py and klip/kamera/pladser.py),
// MIT License, Copyright (c) 2026 Demo Dojo. See THIRD-PARTY-NOTICES.txt.

public static class Angles
{
    private const float ToRad = MathF.PI / 180f;

    /// <summary>An angle in degrees as -180…180.</summary>
    public static float Wrap(float degrees)
    {
        degrees %= 360f;
        return degrees > 180f ? degrees - 360f : degrees < -180f ? degrees + 360f : degrees;
    }

    /// <summary>The direction something looks. Positive pitch is down.</summary>
    public static Vec3 Forward(float pitch, float yaw)
    {
        var (sp, cp) = MathF.SinCos(pitch * ToRad);
        var (sy, cy) = MathF.SinCos(yaw * ToRad);
        return new Vec3(cp * cy, cp * sy, -sp);
    }

    /// <summary>Pitch and yaw from one point toward another.</summary>
    public static (float Pitch, float Yaw) Toward(Vec3 from, Vec3 to)
    {
        var d = to - from;
        return (-MathF.Atan2(d.Z, d.Length2D) / ToRad, MathF.Atan2(d.Y, d.X) / ToRad);
    }
}

/// <summary>Nine points on a player's body, used to see how much of him is visible.</summary>
public static class Body
{
    public const int Count = 9;
    public const int Head = 0, UpperChest = 1, Chest = 2;

    /// <summary>Eye height standing, and how much lower it is when crouched.</summary>
    private const float Eye = 64.06f, EyeDuck = 18.02f;

    /// <summary>A crouched body is this much shorter.</summary>
    private const float Shorter = 0.27f;

    private static readonly (float Height, float Side)[] Points =
        [(62, 0), (54, 0), (40, 0), (25, 0), (8, 0), (50, 14), (50, -14), (25, 10), (25, -10)];

    public static Vec3 EyeOf(Pose p) => p.Feet with { Z = p.Feet.Z + Eye - EyeDuck * p.Duck };

    /// <summary>One of the points; the ones to the sides lie across the line of sight from <paramref name="from"/>.</summary>
    public static Vec3 Point(Pose p, int i, Vec3 from)
    {
        var (height, side) = Points[i];
        height *= 1 - Shorter * p.Duck;
        if (side == 0) return p.Feet with { Z = p.Feet.Z + height };
        var (dx, dy) = (p.Feet.X - from.X, p.Feet.Y - from.Y);
        var len = MathF.Sqrt(dx * dx + dy * dy) + 1e-6f;
        return new Vec3(p.Feet.X - dy / len * side, p.Feet.Y + dx / len * side, p.Feet.Z + height);
    }
}

/// <summary>
/// What a camera has in its picture: CS2's field of view 90, which is 106° across on a 16:9 screen. Wider screens
/// show more to the sides, so what fits here fits there too.
/// </summary>
public readonly struct Lens
{
    private const float HalfWidth = 4f / 3f, HalfHeight = 3f / 4f;

    private readonly Vec3 _pos, _forward, _right, _up;

    public Lens(Vec3 pos, float pitch, float yaw)
    {
        var (sp, cp) = MathF.SinCos(pitch * MathF.PI / 180f);
        var (sy, cy) = MathF.SinCos(yaw * MathF.PI / 180f);
        _pos = pos;
        _forward = new Vec3(cp * cy, cp * sy, -sp);
        _right = new Vec3(sy, -cy, 0);
        _up = new Vec3(sp * cy, sp * sy, cp);
    }

    /// <summary>Inside the picture? <paramref name="part"/> 0.8 = the middle 80 % of it.</summary>
    public bool Shows(Vec3 point, float part = 1f)
    {
        var d = point - _pos;
        var depth = Vec3.Dot(d, _forward);
        return depth > 0 && MathF.Abs(Vec3.Dot(d, _right)) <= depth * HalfWidth * part
                         && MathF.Abs(Vec3.Dot(d, _up)) <= depth * HalfHeight * part;
    }
}

/// <summary>Who can see what in a demo: walls, smoke and the players' bodies.</summary>
public sealed class Sight(DemoData data)
{
    /// <summary>Without the map's geometry a line check is slow and uncertain; then only head and chest are tested.</summary>
    private static readonly int[] AllPoints = [0, 1, 2, 3, 4, 5, 6, 7, 8], FewPoints = [Body.Head, Body.Chest];

    private bool Exact => data.Space.Geometry != null;

    /// <summary>The smokes that exist at some time during from–to.</summary>
    public List<SmokeCloud> SmokesDuring(int from, int to) =>
        data.Smokes.Where(s => s.StartTick <= to && s.EndTick >= from).ToList();

    /// <summary>Does the line pass through smoke at that tick?</summary>
    public static bool ThroughSmoke(Vec3 a, Vec3 b, int tick, IReadOnlyList<SmokeCloud> smokes)
    {
        foreach (var s in smokes)
            if (tick >= s.StartTick && tick <= s.EndTick && DistanceToLine(a, b, s.Center) < SmokeCloud.Radius)
                return true;
        return false;
    }

    /// <summary>How close the line a→b comes to a point.</summary>
    public static float DistanceToLine(Vec3 a, Vec3 b, Vec3 point)
    {
        var u = b - a;
        var w = point - a;
        var f = Math.Clamp(Vec3.Dot(u, w) / (Vec3.Dot(u, u) + 1e-9f), 0f, 1f);
        return (u * f - w).Length;
    }

    /// <summary>
    /// How many of the nine body points are free of walls, seen from <paramref name="from"/> (0–9), and whether the
    /// head is one of them. Stops as soon as it is clear whether <paramref name="enough"/> are (0 = count all). With a <paramref name="lens"/>
    /// the points must be inside the picture too.
    /// </summary>
    public (int Count, bool Head) Visible(Vec3 from, Pose body, int enough = 0, Lens? lens = null)
    {
        var points = Exact ? AllPoints : FewPoints;
        int n = 0, left = points.Length;
        var weight = Body.Count / (float)points.Length;
        var head = false;
        foreach (var i in points)
        {
            left--;
            var p = Body.Point(body, i, from);
            if ((lens is not { } l || l.Shows(p)) && data.Space.CanSee(from, p))
            {
                n++;
                if (i == Body.Head) head = true;
            }
            if (enough > 0 && (n * weight >= enough || (n + left) * weight < enough)) break;
        }
        return ((int)MathF.Round(n * weight), head);
    }

    /// <summary>Is the player's head inside smoke? Then his own eyes show nothing but grey.</summary>
    public bool InSmoke(string player, int from, int to, float seconds, float distance = 160f)
    {
        var smokes = SmokesDuring(from, to);
        if (smokes.Count == 0) return false;
        var ticks = 0;
        for (var t = from; t <= to; t += Tracks.Step)
            if (data.Tracks.At(player, t) is { Alive: true } p &&
                smokes.Any(s => t >= s.StartTick && t <= s.EndTick && (Body.EyeOf(p) - s.Center).Length < distance))
                ticks += Tracks.Step;
        return ticks > seconds * DemoAnalyzer.TickRate;
    }
}
