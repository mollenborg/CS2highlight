namespace CS2highlight;

// Translated from Demo Dojo (klip/kamera/pladser.py and konfig/standard.json), MIT License, Copyright (c) 2026 Demo
// Dojo. The placement itself started as this program's KillCamera. See THIRD-PARTY-NOTICES.txt.

/// <summary>A moment a camera must show: the player it is about and, if there is one, the other party.</summary>
public sealed record KeyMoment(int Tick, string Subject, string? Other);

public enum CameraAngle
{
    /// <summary>From the side, both players in the picture.</summary>
    Side,
    /// <summary>Behind the player and to one side, both in the picture.</summary>
    Shoulder,
    /// <summary>The player at an angle from behind, with the other party clearly visible too.</summary>
    Behind,
    /// <summary>As <see cref="Behind"/>, but the other party may be out of sight (long shots, tight corners).</summary>
    PlayerOnly,
    /// <summary>Further away and higher up.</summary>
    Overview
}

/// <summary>A checked camera. Share = the part of the clip where the player can be seen (0–1).</summary>
public sealed record PlacedCamera(CameraAngle Angle, Vec3 Position, float Pitch, float Yaw, float Share, float Score);

/// <summary>Limits and weights for placing cameras. Distances in units, angles in degrees.</summary>
public static class CameraRules
{
    public static readonly float[] SideDistances = [200, 280, 360, 440, 520, 580];
    public static readonly float[] BehindDistances = [140, 200, 260, 320, 380, 420];
    public static readonly float[] OverviewDistances = [420, 520, 640, 760, 900];
    public static readonly float[] Heights = [40, 0, 96, 156];           // above eye height, best first
    public static readonly float[] OverviewHeights = [156, 96, 40];
    public const int Directions = 16;

    public const float SideBest = 280, BehindBest = 260, OverviewBest = 640;
    public const float BehindBestAngle = 53, BehindWidestAngle = 102;
    public const float LongestDuel = 1500;       // longer: they cannot both be seen well from the side

    public static readonly float[] ShoulderBack = [110, 160, 220, 300], ShoulderAside = [36, 70, 110], ShoulderUp = [24, 60, 100];
    /// <summary>Over the shoulder the player may hardly move: at most this part of the distance.</summary>
    public const float ShoulderMovement = 0.87f;

    public const float AimHeight = 48, SteepestPitch = 35;
    public const float NearestPlayer = 120, HeightDifference = 200;
    public const float FarthestSide = 600, FarthestOther = 1200;
    public static readonly (float Min, float Max) SideAngle = (8, 70), ShoulderAngle = (10, 35);
    /// <summary>At the key moments head and chest must be inside this part of the picture.</summary>
    public const float SafePicture = 0.8f;

    /// <summary>Body points (of nine) that must be free: the player, the other party, and in the rest of the clip.</summary>
    public const int PointsSubject = 4, PointsOther = 7, PointsAlways = 3;
    public const float ShareSeen = 0.85f;

    /// <summary>Closer to the middle of a smoke than this the picture is grey (measured in CS2 by Demo Dojo).</summary>
    public const float SmokeCamera = 230;
    public const float PlayerAtCamera = 48, PlayerInTheWay = 64;

    /// <summary>How long around a key moment everything must be visible.</summary>
    public const float KeySeconds = 0.25f;
    public const int EveryTick = 8;

    /// <summary>Two cameras of the same kind in a row must look at least this much in different directions.</summary>
    public const float LeastTurn = 30;

    /// <summary>Candidates that get the full check, and how many at a time (the best of a batch wins).</summary>
    public const int MostFullChecks = 480, Batch = 24;
}

/// <summary>
/// Places cameras for a stretch of a demo and checks them through all of it: free view of the players past walls and
/// smoke, players inside the picture, nobody walking through the camera or standing in front of it.
/// </summary>
public sealed class ClipCameras(DemoData data)
{
    private readonly Sight _sight = new(data);
    private readonly List<Vec3> _stands = data.Space.StandPlaces().Where(s => s.Count >= 2).Select(s => s.Feet).ToList();

    private const int Rate = DemoAnalyzer.TickRate;

    private readonly record struct Candidate(Vec3 Pos, float Pitch, float Yaw, float Score);

    public Sight Sight => _sight;

    /// <summary>
    /// The best camera for the ticks from–to that shows all the key moments, or null if none passes.
    /// </summary>
    /// <param name="shift">How far from the player toward the other party the camera aims (0–0.5).</param>
    /// <param name="neighbour">The camera right after this one in the film.</param>
    /// <param name="wholeClip">Also require the player to be visible through from–to (else only at the key moments).</param>
    public PlacedCamera? Find(CameraAngle angle, int from, int to, IReadOnlyList<KeyMoment> keys, float shift = 0.3f,
        PlacedCamera? neighbour = null, bool wholeClip = true)
    {
        if (keys.Count == 0 || to <= from) return null;
        var both = angle is CameraAngle.Side or CameraAngle.Shoulder or CameraAngle.Behind;
        if (both && keys.Any(k => k.Other == null)) return null;
        if (angle is CameraAngle.Side or CameraAngle.Behind && keys.Any(k => DuelLength(k) > CameraRules.LongestDuel)) return null;

        var candidates = keys.SelectMany(k => Candidates(angle, k, from, to, shift));
        if (neighbour != null && neighbour.Angle == angle)
            candidates = candidates.Where(c => MathF.Abs(Angles.Wrap(c.Yaw - neighbour.Yaw)) >= CameraRules.LeastTurn);

        // First every candidate at the very moments, then the whole stretch for the best of the ones that are left
        var passed = candidates.AsParallel().AsOrdered()
            .Where(c => keys.All(k => ShowsMoment(c, angle, k, Math.Clamp(k.Tick, from, to))))
            .ToList().OrderBy(c => c.Score).Take(CameraRules.MostFullChecks).ToList();

        var smokes = _sight.SmokesDuring(from, to);
        for (var i = 0; i < passed.Count; i += CameraRules.Batch)
        {
            var best = passed.Skip(i).Take(CameraRules.Batch).AsParallel().AsOrdered()
                .Select(c => FullCheck(c, angle, from, to, keys, smokes, wholeClip))
                .Where(p => p != null).MinBy(p => p!.Score);
            if (best != null) return best;
        }
        return null;
    }

    private Pose? At(string player, int tick) => data.Tracks.At(player, tick);

    private float DuelLength(KeyMoment k) =>
        At(k.Subject, k.Tick) is { } a && k.Other != null && At(k.Other, k.Tick) is { } b ? (a.Feet - b.Feet).Length : float.MaxValue;

    // ---------------- Where could a camera stand? ----------------

    private IEnumerable<Candidate> Candidates(CameraAngle angle, KeyMoment key, int from, int to, float shift)
    {
        if (At(key.Subject, key.Tick) is not { } a) yield break;
        var looks = Flat(Angles.Forward(0, a.Yaw));
        var b = key.Other != null ? At(key.Other, key.Tick)?.Feet : null;
        if (key.Other != null && b == null) yield break;
        var toOther = b is { } bb ? bb - a.Feet : looks;
        var length = toOther.Length2D;
        var u = length > 1 ? Flat(toOther) : looks;           // the direction of the shot
        var right = new Vec3(u.Y, -u.X, 0);
        var chest = new Vec3(0, 0, CameraRules.AimHeight);

        if (angle == CameraAngle.Shoulder)
        {
            var moved = data.Tracks.Movement(key.Subject, from, to, key.Tick);
            var n = 0;
            var total = CameraRules.ShoulderBack.Length * CameraRules.ShoulderAside.Length * CameraRules.ShoulderUp.Length * 2f;
            foreach (var back in CameraRules.ShoulderBack)
            foreach (var aside in CameraRules.ShoulderAside)
            foreach (var up in CameraRules.ShoulderUp)
            foreach (var side in new[] { 1f, -1f })
            {
                n++;
                if (moved >= back * CameraRules.ShoulderMovement) continue;
                var pos = a.Feet - u * back + right * (aside * side) + new Vec3(0, 0, 64 + up);
                if (Spot(pos)) yield return Aimed(pos, a.Feet + toOther * 0.7f + chest, n / total * 0.5f);
            }
            yield break;
        }

        var (distances, best, heights) = angle switch
        {
            CameraAngle.Side => (CameraRules.SideDistances, CameraRules.SideBest, CameraRules.Heights),
            CameraAngle.Overview => (CameraRules.OverviewDistances, CameraRules.OverviewBest, CameraRules.OverviewHeights),
            _ => (CameraRules.BehindDistances, CameraRules.BehindBest, CameraRules.Heights)
        };
        var middle = angle == CameraAngle.Side ? a.Feet + toOther * 0.5f : a.Feet;
        shift = Math.Clamp(shift, 0f, 0.5f);
        var aim = angle switch
        {
            CameraAngle.Side => a.Feet + toOther * shift,
            CameraAngle.Overview => a.Feet,
            _ => b != null && length > 1 ? a.Feet + toOther * MathF.Min(120 / length, shift) : a.Feet
        } + chest;

        foreach (var (floor, stood) in Places(middle, distances, a.Feet.Z, u, right))
            for (var h = 0; h < heights.Length; h++)
            {
                var pos = floor with { Z = floor.Z + 64 + heights[h] };
                var fromMiddle = pos - middle;
                var distance = fromMiddle.Length2D;
                if (distance < 1) continue;
                // 1 = the camera looks the same way as the shot, 0 = straight from the side
                var along = Math.Clamp(-(fromMiddle.X * u.X + fromMiddle.Y * u.Y) / distance, -1f, 1f);
                float skew;
                if (angle == CameraAngle.Side) skew = MathF.Asin(MathF.Abs(along)) * 180f / MathF.PI;
                else
                {
                    var degrees = MathF.Acos(along) * 180f / MathF.PI;
                    if (degrees > CameraRules.BehindWidestAngle) continue;   // never in the player's face
                    skew = MathF.Abs(degrees - CameraRules.BehindBestAngle);
                }
                if (!Spot(pos)) continue;
                yield return Aimed(pos, aim, MathF.Abs(distance - best) / best + skew / 90f + 0.2f * h - (stood ? 0.1f : 0f));
            }
    }

    /// <summary>
    /// Floor positions around the action: rings (only when the map's geometry is known, so the camera's room can be
    /// checked) and the places where players have stood.
    /// </summary>
    private IEnumerable<(Vec3 Floor, bool Stood)> Places(Vec3 middle, float[] distances, float z, Vec3 u, Vec3 right)
    {
        if (data.Space.Geometry != null)
            foreach (var d in distances)
                for (var i = 0; i < CameraRules.Directions; i++)
                {
                    var (sin, cos) = MathF.SinCos(i * 2 * MathF.PI / CameraRules.Directions);
                    yield return (middle + (right * cos + u * sin) * d, false);
                }
        foreach (var s in _stands)
        {
            var d = (s - middle).Length2D;
            if (d >= distances[0] && d <= distances[^1] && MathF.Abs(s.Z - z) <= CameraRules.HeightDifference)
                yield return (s, true);
        }
    }

    /// <summary>Room for a camera, clear of walls. On maps without geometry: a place people have walked, at a height proven free.</summary>
    private bool Spot(Vec3 pos)
    {
        if (data.Space.Geometry is { } g) return g.IsCameraSpot(pos);
        if (!data.Space.IsInterior(pos with { Z = pos.Z - 64 })) return false;
        return !data.Space.IsNearWall(pos) && !data.Space.IsUnderFloor(pos) && (data.Space.IsStandSpace(pos) || data.Space.IsAir(pos));
    }

    private static Candidate Aimed(Vec3 pos, Vec3 aim, float score)
    {
        var (pitch, yaw) = Angles.Toward(pos, aim);
        // Rounded, so mirrored places tie and the first one wins every time
        return new Candidate(pos, pitch, yaw, MathF.Round(score, 5));
    }

    private static Vec3 Flat(Vec3 v)
    {
        var l = v.Length2D;
        return l < 1e-3f ? new Vec3(1, 0, 0) : new Vec3(v.X / l, v.Y / l, 0);
    }

    // ---------------- Does it show what it must? ----------------

    /// <summary>All the rules for a key moment, seen at one tick. The cheap ones come first.</summary>
    private bool ShowsMoment(Candidate c, CameraAngle angle, KeyMoment key, int tick)
    {
        if (MathF.Abs(c.Pitch) > CameraRules.SteepestPitch) return false;
        if (At(key.Subject, tick) is not { } subject) return false;
        var pair = angle is CameraAngle.Side or CameraAngle.Shoulder;
        var needOther = pair || angle == CameraAngle.Behind;
        Pose? other = needOther && key.Other != null ? At(key.Other, tick) : null;
        if (needOther && other == null) return false;

        var toSubject = subject.Feet - c.Pos;
        if (toSubject.Length > (angle == CameraAngle.Side ? CameraRules.FarthestSide : CameraRules.FarthestOther)) return false;
        if (MathF.Abs(toSubject.Z + 64) > CameraRules.HeightDifference) return false;
        if (angle == CameraAngle.Side && toSubject.Length2D < CameraRules.NearestPlayer) return false;
        if (other is { } o)
        {
            var toOther = o.Feet - c.Pos;
            if (angle == CameraAngle.Side && (toOther.Length2D < CameraRules.NearestPlayer ||
                                              MathF.Abs(toOther.Z + 64) > CameraRules.HeightDifference)) return false;
            if (angle != CameraAngle.Shoulder && toOther.Length > CameraRules.FarthestSide) return false;
            if (pair)
            {
                var apart = MathF.Abs(Angles.Wrap(Angles.Toward(c.Pos, subject.Feet).Yaw - Angles.Toward(c.Pos, o.Feet).Yaw));
                var (min, max) = angle == CameraAngle.Side ? CameraRules.SideAngle : CameraRules.ShoulderAngle;
                if (apart < min || apart > max) return false;
            }
        }

        var lens = new Lens(c.Pos, c.Pitch, c.Yaw);
        var smokes = _sight.SmokesDuring(tick, tick);
        return Clear(subject, CameraRules.PointsSubject) && (other is not { } ot || Clear(ot, CameraRules.PointsOther));

        bool Clear(Pose p, int points)
        {
            var head = Body.Point(p, Body.Head, c.Pos);
            if (!lens.Shows(head, CameraRules.SafePicture) ||
                !lens.Shows(Body.Point(p, Body.Chest, c.Pos), CameraRules.SafePicture)) return false;
            if (Sight.ThroughSmoke(c.Pos, head, tick, smokes)) return false;
            var (count, headFree) = _sight.Visible(c.Pos, p, points);
            return headFree && count >= points;
        }
    }

    private PlacedCamera? FullCheck(Candidate c, CameraAngle angle, int from, int to, IReadOnlyList<KeyMoment> keys,
        List<SmokeCloud> smokes, bool wholeClip)
    {
        if (smokes.Any(s => (c.Pos - s.Center).Length < CameraRules.SmokeCamera)) return null;

        var around = (int)(CameraRules.KeySeconds * Rate);
        foreach (var k in keys)
            for (var t = k.Tick - around; t <= k.Tick; t += CameraRules.EveryTick)
                if (t >= from && t <= to && !ShowsMoment(c, angle, k, t)) return null;

        // Nobody may walk through the camera, or stand right in front of it at a key moment
        var involved = keys.SelectMany(k => new[] { k.Subject, k.Other }).ToHashSet();
        var front = c.Pos + Angles.Forward(c.Pitch, c.Yaw) * 200;
        foreach (var player in data.Tracks.Players)
        {
            for (var t = from; t <= to; t += CameraRules.EveryTick)
                if (At(player, t) is { Alive: true } p && DistanceToBody(c.Pos, p) < CameraRules.PlayerAtCamera) return null;
            if (involved.Contains(player)) continue;
            foreach (var k in keys)
                for (var t = k.Tick - around; t <= k.Tick; t += CameraRules.EveryTick)
                    if (At(player, t) is { Alive: true } p &&
                        (Sight.DistanceToLine(c.Pos, front, p.Feet with { Z = p.Feet.Z + 40 }) < CameraRules.PlayerInTheWay ||
                         Sight.DistanceToLine(c.Pos, front, p.Feet with { Z = p.Feet.Z + 62 }) < CameraRules.PlayerInTheWay))
                        return null;
        }

        var (share, clear) = Share(c.Pos, c.Pitch, c.Yaw, keys[^1].Subject, from, to, smokes);
        if (wholeClip && share < CameraRules.ShareSeen) return null;
        return new PlacedCamera(angle, c.Pos, c.Pitch, c.Yaw, share, MathF.Round(c.Score + (1 - clear), 5));
    }

    private static float DistanceToBody(Vec3 pos, Pose p) =>
        MathF.Min((p.Feet with { Z = p.Feet.Z + 40 } - pos).Length, (p.Feet with { Z = p.Feet.Z + 62 } - pos).Length);

    /// <summary>
    /// The part of from–to where at least three points of the player are visible inside the picture, and the average
    /// part of his body that is.
    /// </summary>
    private (float Share, float Clear) Share(Vec3 pos, float pitch, float yaw, string player, int from, int to,
        List<SmokeCloud> smokes)
    {
        var lens = new Lens(pos, pitch, yaw);
        int n = 0, seen = 0, points = 0;
        for (var t = from; t <= to; t += CameraRules.EveryTick)
        {
            if (At(player, t) is not { } p) continue;
            n++;
            if (Sight.ThroughSmoke(pos, Body.Point(p, Body.Chest, pos), t, smokes)) continue;
            var (count, _) = _sight.Visible(pos, p, lens: lens);
            points += count;
            if (count >= CameraRules.PointsAlways) seen++;
        }
        return n == 0 ? (0, 0) : (seen / (float)n, points / (float)(n * Body.Count));
    }
}
