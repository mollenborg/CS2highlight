namespace CS2highlight;

/// <summary>A camera position with its direction.</summary>
public readonly record struct CameraPose(Vec3 Pos, float Pitch, float Yaw);

/// <summary>One camera flight for a kill: one position per frame.</summary>
/// <param name="Name">For the dropdown, e.g. "beside".</param>
/// <param name="From">The shooter's eyes.</param>
/// <param name="Path">Where the bullet is in each of the frames: null before the shot and after the hit.</param>
public sealed record BulletView(string Name, KillRecord Kill, Vec3 From, IReadOnlyList<CameraPose> Steps, IReadOnlyList<Vec3?> Path)
{
    /// <summary>Written on the bullet.</summary>
    public string VictimName { get; init; } = "";
    /// <summary>
    /// The bullet keeps its own size, has no names and stays on its straight line. Otherwise it grows in the middle of the
    /// flight and turns, so the names can be read.
    /// </summary>
    public bool Plain { get; init; }
    /// <summary>For the dropdown and the playlist.</summary>
    public string Label => Plain ? Name + ", plain" : Name;
    /// <summary>The frame where the bullet hits, when the camera has almost stopped.</summary>
    public int HitStep { get; } = BulletCamera.HitStep(Steps.Count);

    public double FlightSeconds => (Steps.Count - 1) / (double)BulletCamera.Fps;

    /// <summary>Length of the recording that starts with the shot: the flight and the hit.</summary>
    public double Seconds => FlightSeconds + BulletCamera.SecondsAfter;

    /// <summary>Length in the film, with the shooter's own view before the shot.</summary>
    public double FilmSeconds => BulletCamera.SecondsBefore + Seconds;
}

/// <summary>
/// The bullet camera: an AWP or Scout kill from one of up to three angles, with a camera that follows the bullet's path
/// while the demo stands still, and slow motion when it hits. In a demo the shot and the kill are on the same tick, so the
/// flight takes no time in the match.
/// </summary>
public static class BulletCamera
{
    /// <summary>
    /// The frame rate (fps_max) while a playlist with bullet cameras plays. CS2 takes one line of a flight per frame, so the
    /// frame rate decides the speed: 120 gives two camera steps for each picture in a 60 fps recording.
    /// </summary>
    public const int Fps = 120;

    /// <summary>Slow motion after the hit, in seconds of film.</summary>
    public const double SecondsAfter = 1.5;

    /// <summary>First-person before the shot.</summary>
    public const double SecondsBefore = 1;

    private const double LongestFlight = 4, ShortestFlight = 2.5, VictimSeconds = 3;
    private const float Shortest = 300, Longest = 3500;

    /// <summary>The camera looks at a point this far in front of the place it follows, and at the end at the victim.</summary>
    private const float AimAhead = 60;

    /// <summary>
    /// The camera follows the bullet to this far before the victim. The bullet flies on alone, so it is small when it hits
    /// and the victim is seen falling. Less on a short way.
    /// </summary>
    private const float Room = 90;

    private static float StopOf(float length) => length - MathF.Min(Room, (length - Start) * 0.35f);

    private static float AimOf(float way, float length)
    {
        var stop = StopOf(length);
        return MathF.Min(way + AimAhead + MathF.Max(0, length - stop - AimAhead) * (way - Start) / (stop - Start), length);
    }

    /// <summary>A flight that turns faster than this somewhere is unpleasant to watch, in degrees per second.</summary>
    private const float FastestTurn = 70;

    /// <summary>Closest a camera comes to a player.</summary>
    private const float PlayerRoom = 38;

    /// <summary>
    /// Adds the bullet camera to the dropdown of every clip with a sniper kill it can show, each angle with the large bullet
    /// and with the plain one; with several, the one with most
    /// angles, then a headshot or noscope. Needs the map's geometry, so there are none on other maps.
    /// </summary>
    /// <returns>The number of clips that got it.</returns>
    public static int Assign(DemoData data, IReadOnlyList<Highlight> highlights)
    {
        foreach (var h in highlights)
        {
            var why = "";
            var best = new List<BulletView>();
            foreach (var k in data.Kills.Where(k => IsSniperKill(k) && k.AttackerKey == h.PlayerKey && k.Tick >= h.StartTick && k.Tick <= h.EndTick)
                         .OrderByDescending(k => k.Headshot || k.Noscope))
            {
                var views = Find(data, k, out var reason);
                if (why.Length == 0) why = reason;
                if (views.Count > best.Count) best = views;
            }
            h.NoBulletWhy = best.Count == 0 ? why : "";

            // After first-person and auto cuts
            var at = h.ViewOptions.TakeWhile(v => v.Kind is ViewKind.FirstPerson or ViewKind.Cuts).Count();
            h.ViewOptions.InsertRange(at, best.Concat(best.Select(v => v with { Plain = true })).Select(v =>
                new ViewOption(ViewKind.Bullet, FormattableString.Invariant($"Bullet: {v.Label} · {v.FilmSeconds:0.#} s"), Bullet: v)));
        }
        return highlights.Count(h => h.ViewOptions.Any(v => v.Kind == ViewKind.Bullet));
    }

    public static bool IsSniperKill(KillRecord kill) => kill is { AttackerKey: not null, IsTeamKill: false, Weapon: "awp" or "ssg08" };

    /// <summary>The angles the kill can be shown from; none if no camera can follow the bullet.</summary>
    /// <param name="why">Why there are none, for the clip list.</param>
    public static List<BulletView> Find(DemoData data, KillRecord kill, out string why)
    {
        why = $"the walls of {data.MapName} are not known";
        if (data.Space.Geometry == null) return [];
        why = "not a sniper kill";
        if (!IsSniperKill(kill) || kill.AttackerKey == null) return [];
        why = kill.Penetrated > 0 ? "through a wall" : "through smoke";
        if (kill.Penetrated > 0 || kill.ThroughSmoke) return [];
        why = "position unknown";
        if (data.Tracks.At(kill.AttackerKey, kill.Tick - 1) is not { } shooter || data.Tracks.At(kill.VictimKey, kill.Tick - 1) is not { } victim)
            return [];
        var from = Body.EyeOf(shooter);
        var to = Body.Point(victim, kill.Headshot ? Body.Head : Body.UpperChest, from);
        var distance = (to - from).Length;
        why = distance < Shortest ? $"too close ({distance / 39.37:0} m)" : distance > Longest ? $"too far ({distance / 39.37:0} m)" : "a grenade explodes in the way";
        if (distance is < Shortest or > Longest || Explosion(data, kill.Tick, from, to)) return [];

        var scene = new Scene(data, kill, shooter, victim, from, to);
        var views = new List<BulletView>();
        if (Beside(scene) is { } beside) views.Add(new BulletView("beside", kill, from, beside.Steps, beside.Path));
        if (Behind(scene) is { } behind) views.Add(new BulletView("behind", kill, from, behind.Steps, behind.Path));
        why = "no free way for the camera";
        if (views.Count == 0) return [];
        why = "";
        if (FromVictim(scene) is { } fromVictim) views.Add(new BulletView("from the victim", kill, from, fromVictim, BulletPath(scene, fromVictim.Length, null)));
        var name = data.Players.GetValueOrDefault(kill.VictimKey)?.Name ?? "";
        return views.Select(v => v with { VictimName = name }).ToList();
    }

    /// <summary>Does an HE grenade go off near the bullet's path around the kill? Then the picture shows only fire and smoke.</summary>
    private static bool Explosion(DemoData data, int tick, Vec3 from, Vec3 to) => data.GrenadeThrows.Any(g =>
        g.DetonatePos is { } p && g.DetonateTick >= tick - 3 * DemoAnalyzer.TickRate && g.DetonateTick <= tick + 2 * DemoAnalyzer.TickRate
        && Sight.DistanceToLine(from, to, p) < 600);

    // ---------- the angles that follow the bullet ----------

    /// <summary>Where the camera is, seen from the bullet: to the right, up and behind it.</summary>
    private readonly record struct Offset(float Side, float Up, float Back)
    {
        public Vec3 Vector(Scene s) => s.Right * Side + new Vec3(0, 0, Up) - s.Ahead * Back;
        public float DistanceSq(Offset o) =>
            (Side - o.Side) * (Side - o.Side) + (Up - o.Up) * (Up - o.Up) + (Back - o.Back) * (Back - o.Back);
        public static Offset operator +(Offset a, Offset b) => new(a.Side + b.Side, a.Up + b.Up, a.Back + b.Back);
        public static Offset operator *(Offset a, float f) => new(a.Side * f, a.Up * f, a.Back * f);
    }

    private static readonly Offset[] Offsets =
        (from side in (float[])[0, 14, -14, 28, -28, 45, -45, 60, -60, 85, -85]
         from up in (float[])[4, 14, 26, 40, 54]
         from back in (float[])[50, 75, 100, 130]
         select new Offset(side, up, back)).ToArray();

    /// <summary>The path is planned in points this far apart, and drawn smooth between them.</summary>
    private const float PointSpacing = 48;

    /// <summary>
    /// The camera starts where the shot is seen from, just outside the barrel with the bullet right in front of it, and
    /// from there it glides out to its place.
    /// </summary>
    private static readonly Offset AtShot = new(0, 2, 20);
    private const float Start = Barrel + 24;

    /// <summary>Along with the bullet, to the right or the left of it.</summary>
    private static (CameraPose[] Steps, Vec3?[] Path)? Beside(Scene s)
    {
        var paths = new[] { 60f, -60f }.Select(side => Follow(s, new Offset(side, 14, 85))).OfType<(CameraPose[] Steps, float Cost, float Side)>();
        var best = paths.Where(p => MathF.Abs(p.Side) >= 22).OrderBy(p => p.Cost).FirstOrDefault(); // closer in is the angle from behind
        return best.Steps == null ? null : (best.Steps, BulletPath(s, best.Steps.Length, Start));
    }

    /// <summary>Right behind the bullet, so the victim comes closer.</summary>
    private static (CameraPose[] Steps, Vec3?[] Path)? Behind(Scene s) =>
        Follow(s, new Offset(0, 24, 120)) is { } p ? (p.Steps, BulletPath(s, p.Steps.Length, Start)) : null;

    /// <summary>
    /// The smoothest free way along the bullet's path that stays near the offset <paramref name="wish"/>: closer to the
    /// bullet through a door, further out in the open.
    /// </summary>
    /// <returns>The flight, how far it is from the wish, and its middle distance to the side; null if there is no way.</returns>
    private static (CameraPose[] Steps, float Cost, float Side)? Follow(Scene s, Offset wish)
    {
        var stop = StopOf(s.Length);
        var points = (int)MathF.Ceiling((stop - Start) / PointSpacing);
        var glideOut = GlideOut(stop);
        var cost = new float[points + 1, Offsets.Length];
        var before = new int[points + 1, Offsets.Length];
        for (var p = 0; p <= points; p++)
        {
            var way = Start + (stop - Start) * p / points;
            var bullet = s.From + s.Ahead * way;
            for (var o = 0; o < Offsets.Length; o++)
            {
                cost[p, o] = float.MaxValue;
                before[p, o] = -1;
                var pos = bullet + Glide(Offsets[o], way, glideOut).Vector(s);
                if (!s.Free(pos) || !s.Clear(pos, bullet)) continue;
                if (p == points && !s.SeesHit(Look(pos, s.To))) continue;

                var best = p == 0 ? 0 : float.MaxValue;
                for (var q = 0; p > 0 && q < Offsets.Length; q++)
                {
                    if (cost[p - 1, q] == float.MaxValue) continue;
                    var c = cost[p - 1, q] + 3 * Offsets[o].DistanceSq(Offsets[q]);
                    if (c < best) (best, before[p, o]) = (c, q);
                }
                if (best < float.MaxValue) cost[p, o] = best + Offsets[o].DistanceSq(wish);
            }
        }

        var end = Enumerable.Range(0, Offsets.Length).MinBy(o => cost[points, o]);
        if (cost[points, end] == float.MaxValue) return null;
        var plan = new List<Offset>();
        for (int p = points, o = end; o >= 0; o = before[p--, o]) plan.Insert(0, Offsets[o]);

        // Drawn as a soft curve the way may touch a corner. There the camera goes closer to the bullet, whose own path is free
        var seconds = Math.Clamp((s.Length - Start) / 200, ShortestFlight, LongestFlight);
        foreach (var width in (float[])[110, 70, 40])
        {
            var closer = new List<float>(); // where along the path; the same place several times = still closer
            Offset At(float way)
            {
                var keep = closer.Aggregate(1f, (k, c) => k * (1 - 0.3f * MathF.Exp(-(way - c) * (way - c) / (90 * 90))));
                return Glide(Smooth(plan, way - Start, (stop - Start) / points, width), way, glideOut, keep);
            }

            for (var round = 0; round < 14; round++)
            {
                var blocked = new List<float>();
                var steps = Steps(seconds, t =>
                {
                    var way = Start + Ease(t) * (stop - Start);
                    var bullet = s.From + s.Ahead * way;
                    var pos = bullet + At(way).Vector(s);
                    if (!s.Free(pos) || !s.Clear(pos, bullet)) blocked.Add(way);
                    return Look(pos, s.From + s.Ahead * AimOf(way, s.Length));
                })!;
                if (blocked.Count == 0)
                {
                    if (!s.SeesHit(steps[^1]) || !steps.Zip(steps.Skip(1)).All(x => Turn(x.First, x.Second) * Fps < FastestTurn)) break;
                    return (steps, cost[points, end] / plan.Count, Enumerable.Range(0, 21).Average(i => At(Start + (stop - Start) * i / 20).Side));
                }
                // The middle of every blocked stretch
                for (int i = 0, from = 0; i < blocked.Count; i++)
                {
                    if (i + 1 < blocked.Count && blocked[i + 1] - blocked[i] < 20) continue;
                    closer.Add((blocked[from] + blocked[i]) / 2);
                    from = i + 1;
                }
            }
        }
        return null;
    }

    /// <summary>How much of the bullet's path the camera takes to come out to its place.</summary>
    private static float GlideOut(float stop) => Math.Clamp((stop - Start) * 0.45f, 120, 320);

    private static Offset Glide(Offset planned, float way, float glideOut, float keep = 1)
    {
        var t = Math.Clamp((way - Start) / glideOut, 0, 1);
        t = t * t * (3 - 2 * t) * keep;
        return AtShot * (1 - t) + planned * t;
    }

    /// <summary>The planned offsets as a soft curve: every point counts, the nearest ones most.</summary>
    private static Offset Smooth(List<Offset> plan, float way, float spacing, float width)
    {
        var sum = new Offset();
        var weights = 0f;
        // The ends are repeated, so the curve does not bend there
        for (var i = -4; i < plan.Count + 4; i++)
        {
            var d = (i * spacing - way) / width;
            var w = MathF.Exp(-d * d * 2);
            sum += plan[Math.Clamp(i, 0, plan.Count - 1)] * w;
            weights += w;
        }
        return sum * (1 / weights);
    }

    // ---------- the angle from the victim ----------

    /// <summary>Over the victim's shoulder toward the shooter. The camera moves slowly in, while the bullet comes closer.</summary>
    private static CameraPose[]? FromVictim(Scene s)
    {
        var aim = s.To - s.Ahead * 250;
        foreach (var extra in (float[])[100, 50])
        foreach (var back in (float[])[80, 60, 105])
        foreach (var up in (float[])[12, 26, 40, 0])
        foreach (var side in (float[])[42, -42, 58, -58, 30, -30])
        {
            var near = s.To + s.Ahead * back + s.Right * side + new Vec3(0, 0, up);
            var far = near + s.Ahead * extra + s.Right * (side * extra / 125) + new Vec3(0, 0, extra / 5);
            if (!s.Free(near) || !s.Free(far)) continue;
            var steps = Steps(VictimSeconds, t =>
            {
                var pos = far + (near - far) * Ease(t);
                return s.Free(pos) && s.Clear(pos, s.To) ? Look(pos, aim) : null;
            });
            if (steps != null && new[] { steps[0], steps[^1] }.All(p => s.Sees(p, s.Shooter, 3) && s.Sees(p, s.Victim, 4))) return steps;
        }
        return null;
    }

    private static CameraPose[]? Steps(double seconds, Func<float, CameraPose?> at)
    {
        var n = (int)Math.Round(seconds * Fps);
        var steps = new CameraPose[n + 1];
        for (var i = 0; i <= n; i++)
        {
            if (at(i / (float)n) is not { } pose) return null;
            steps[i] = pose;
        }
        return steps;
    }

    private static float Turn(CameraPose a, CameraPose b) =>
        MathF.Max(MathF.Abs(Angles.Wrap(b.Yaw - a.Yaw)), MathF.Abs(b.Pitch - a.Pitch));

    private static CameraPose Look(Vec3 pos, Vec3 at)
    {
        var (pitch, yaw) = Angles.Toward(pos, at);
        return new CameraPose(pos, pitch, yaw);
    }

    /// <summary>A flight beside the bullet with nothing in the way, for the preview.</summary>
    public static BulletView OpenAir(Vec3 from, Vec3 to)
    {
        var length = (to - from).Length;
        var ahead = (to - from) * (1 / length);
        var steps = Steps(LongestFlight, t =>
        {
            var way = Start + Ease(t) * (StopOf(length) - Start);
            var o = Glide(new Offset(60, 14, 85), way, GlideOut(StopOf(length)));
            return Look(from + ahead * (way - o.Back) + new Vec3(ahead.Y, -ahead.X, 0) * o.Side + new Vec3(0, 0, o.Up), from + ahead * AimOf(way, length));
        })!;
        var kill = new KillRecord { VictimKey = "", Weapon = "awp" };
        return new BulletView("beside", kill, from, steps, BulletPath(from, ahead, length, steps.Length, Start));
    }

    // ---------- the bullet ----------

    /// <summary>
    /// When the bullet is where the camera follows it, when it flies ahead again and when it hits, as parts of the flight.
    /// The camera starts and stops softly; the bullet leaves the barrel at full speed and does not slow down before it hits.
    /// </summary>
    private const float Followed = 0.3f, Leaves = 0.7f, Hit = 0.93f;

    /// <summary>From the eyes to the end of the barrel.</summary>
    private const float Barrel = 42;

    /// <summary>When the shot is fired in the view from the victim: a moment to see where one is.</summary>
    private const float ShotSeenByVictim = 0.1f;

    public static int HitStep(int steps) => (int)MathF.Round(Hit * (steps - 1));

    /// <param name="start">How far along the path the camera starts to follow it; null = the camera does not follow it.</param>
    private static Vec3?[] BulletPath(Scene s, int steps, float? start) => BulletPath(s.From, s.Ahead, s.Length, steps, start);

    private static Vec3?[] BulletPath(Vec3 from, Vec3 ahead, float length, int steps, float? start)
    {
        float Camera(float t) => start!.Value + Ease(t) * (StopOf(length) - start.Value);
        var speed = start == null ? 0 : (Camera(0.5f) - Camera(0.4f)) / 0.1f;
        var last = start == null ? 0 : MathF.Max(speed, 1.2f * (length - Camera(Leaves)) / (Hit - Leaves));
        var shot = start == null ? ShotSeenByVictim : 0;
        float Way(float t) =>
            start == null ? Barrel + (length - Barrel) * (t - shot) / (Hit - shot)
            : t < Followed ? Curve(start.Value, speed, Camera(Followed), speed, Followed, t / Followed)
            : t < Leaves ? Camera(t)
            : Curve(Camera(Leaves), speed, length, last, Hit - Leaves, (t - Leaves) / (Hit - Leaves));

        var path = new Vec3?[steps];
        for (var i = (int)MathF.Ceiling(shot * (steps - 1)); i <= HitStep(steps); i++)
            path[i] = from + ahead * Math.Clamp(Way(i / (float)(steps - 1)), 0, length);
        return path;
    }

    /// <summary>From a to b in the time <paramref name="time"/>, with these speeds at the ends; x goes from 0 to 1.</summary>
    private static float Curve(float a, float speedA, float b, float speedB, float time, float x)
    {
        float x2 = x * x, x3 = x2 * x;
        return a * (2 * x3 - 3 * x2 + 1) + speedA * time * (x3 - 2 * x2 + x) + b * (3 * x2 - 2 * x3) + speedB * time * (x3 - x2);
    }

    /// <summary>0–1 with a soft start and stop (the first and last 20 % of the time).</summary>
    private static float Ease(float t)
    {
        const float r = 0.2f;
        const float top = 1 / (1 - r);
        if (t < r) return top * t * t / (2 * r);
        if (t > 1 - r) return 1 - top * (1 - t) * (1 - t) / (2 * r);
        return top * (t - r / 2);
    }

    /// <summary>Everything around the kill at the tick before it.</summary>
    private sealed class Scene
    {
        private readonly DemoData _data;
        private readonly Sight _sight;
        private readonly int _tick;
        private readonly List<SmokeCloud> _smokes;
        private readonly List<Vec3> _players;

        public Pose Shooter { get; }
        public Pose Victim { get; }
        public Vec3 From { get; }
        public Vec3 To { get; }
        public float Length { get; }
        /// <summary>The bullet's direction, and level to the right of it.</summary>
        public Vec3 Ahead { get; }
        public Vec3 Right { get; }

        public Scene(DemoData data, KillRecord kill, Pose shooter, Pose victim, Vec3 from, Vec3 to)
        {
            (_data, _sight, _tick, Shooter, Victim, From, To) = (data, new Sight(data), kill.Tick, shooter, victim, from, to);
            Length = (to - from).Length;
            Ahead = (to - from) * (1 / Length);
            var flat = MathF.Max(Ahead.Length2D, 0.01f);
            Right = new Vec3(Ahead.Y / flat, -Ahead.X / flat, 0);
            _smokes = _sight.SmokesDuring(_tick, _tick);
            _players = data.Tracks.Players.Select(p => data.Tracks.At(p, _tick - 1)).OfType<Pose>().Where(p => p.Alive).Select(p => p.Feet).ToList();
        }

        /// <summary>
        /// Away from walls and players (a standing player is a vertical line of 72 units). The margin to walls is the
        /// geometry's own; the extra room a fixed camera gets would close most doors and windows.
        /// </summary>
        public bool Free(Vec3 p)
        {
            // The bullet came through here, and in front of the shooter his own body is not in the picture
            var way = Vec3.Dot(p - From, Ahead);
            var onPath = way >= Barrel && way < Length && (p - (From + Ahead * way)).Length < 6;
            return (onPath || !_data.Space.Geometry!.IsSolid(p)) &&
                   _players.All(f => (way >= Barrel && f == Shooter.Feet) || (p - (f with { Z = Math.Clamp(p.Z, f.Z, f.Z + 72) })).Length >= PlayerRoom);
        }

        public bool Clear(Vec3 a, Vec3 b) => _data.Space.CanSee(a, b) && !Sight.ThroughSmoke(a, b, _tick, _smokes);

        /// <summary>The victim's head or half his body is in the picture.</summary>
        public bool SeesHit(CameraPose c) => !Sight.ThroughSmoke(c.Pos, To, _tick, _smokes) &&
            _sight.Visible(c.Pos, Victim, lens: new Lens(c.Pos, c.Pitch, c.Yaw)) is var (count, head) && (head || count >= 4);

        /// <summary>At least <paramref name="points"/> of the nine body points are in the picture and free of walls and smoke.</summary>
        public bool Sees(CameraPose c, Pose body, int points) =>
            !Sight.ThroughSmoke(c.Pos, Body.EyeOf(body), _tick, _smokes) &&
            _sight.Visible(c.Pos, body, points, new Lens(c.Pos, c.Pitch, c.Yaw)).Count >= points;
    }
}
