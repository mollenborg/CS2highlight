namespace CS2highlight;

/// <summary>
/// What we know about open space on the map, learned from demos:
/// - "stand" levels: places where players have been (feet), per height level in each 32x32 cell.
///   "Ground" counts samples where the player stood on the ground; a level with many ground samples
///   is a real floor, so the space just below it is solid (cameras must not look through it).
/// - "air" cells: points along shots that hit without going through a wall → proven line of sight.
/// - "wall" cells: points along wallbang kills. The part of the line that is not proven free (nobody stood
///   there, no shot or grenade passed exactly there) is the wall the bullet went through → solid.
/// - "solid" cells: grenade bounce points and bullet impacts (POV demos) → a surface is there.
/// - walk edges: a cell right next to a much-used floor where nobody has ever stood at that height
///   is a wall or obstacle.
/// Walls get a safety margin of two cells (64 units) around surface hits and wallbangs and one extra cell
/// around walk edges; floors are 80 units thick. Cameras only stand in "interior" cells (people stood in all
/// four neighbour cells too), so a camera is never placed against a wall.
/// If the space file contains the map's real collision geometry, that is used instead of the guesses above for
/// walls, floors and camera heights: exact, with a safety margin.
/// </summary>
public sealed class SpaceMap
{
    private const float Cell = 32f;
    private const float EyeHeight = 64f;
    private const float HitHeight = 40f;

    /// <summary>On-ground samples needed before a level counts as a solid floor.</summary>
    private const int FloorGround = 3;

    /// <summary>Room a standing player needs above the feet.</summary>
    private const float BodyHeight = 72f;

    /// <summary>Below a floor surface, this band is treated as solid (floor slab / ceiling of the room below).</summary>
    private const float SlabTop = 12f, SlabBottom = 80f;

    /// <summary>On-ground samples before a floor is trusted to outline walls (cells next to it that nobody used).</summary>
    private const int EdgeGround = 8;

    /// <summary>Safety margin around surface hits and wallbang walls, in cells.</summary>
    private const int WallMargin = 2;

    /// <summary>Points this close to the camera or the target are not checked for walls (they stand there).</summary>
    private const float EndClearance = 24f;

    private record struct Level(float ZMin, float ZMax, int Count, int Ground);

    private readonly Dictionary<(int, int, int), Level> _stand = new();
    private readonly Dictionary<(int, int, int), int> _air = new();
    private readonly HashSet<(int, int, int)> _wall = new();
    private readonly Dictionary<(int, int, int), int> _solid = new();
    private MapGeometry? _geometry;

    /// <summary>Points this close to the camera or the target are not checked against the map geometry.</summary>
    private const float GeometryClearance = 16f;

    /// <summary>The map's real collision geometry, if the space file had it.</summary>
    public MapGeometry? Geometry => _geometry;

    private static (int, int) CellOf(float x, float y) => ((int)MathF.Floor(x / Cell), (int)MathF.Floor(y / Cell));
    private static int ZBin(float z) => (int)MathF.Round(z / Cell);

    /// <summary>A player was here (feet position). onGround = standing on a floor (not jumping/falling).</summary>
    public void AddStand(Vec3 feet, bool onGround = false)
    {
        var (cx, cy) = CellOf(feet.X, feet.Y);
        var k = (cx, cy, ZBin(feet.Z));
        var g = onGround ? 1 : 0;
        _stand[k] = _stand.TryGetValue(k, out var v)
            ? new Level(MathF.Min(v.ZMin, feet.Z), MathF.Max(v.ZMax, feet.Z), v.Count + 1, v.Ground + g)
            : new Level(feet.Z, feet.Z, 1, g);
    }

    /// <summary>A shot from attacker (feet) hit victim (feet) without passing through a wall.</summary>
    public void AddShot(Vec3 attackerFeet, Vec3 victimFeet, int weight)
    {
        foreach (var k in RayCells(attackerFeet with { Z = attackerFeet.Z + EyeHeight }, victimFeet with { Z = victimFeet.Z + HitHeight }))
            _air[k] = _air.TryGetValue(k, out var w) ? w + weight : weight;
    }

    /// <summary>A kill that went through a wall: somewhere on this line there is a wall.</summary>
    public void AddWallbang(Vec3 attackerFeet, Vec3 victimFeet)
    {
        foreach (var k in RayCells(attackerFeet with { Z = attackerFeet.Z + EyeHeight }, victimFeet with { Z = victimFeet.Z + HitHeight }))
            _wall.Add(k);
    }

    /// <summary>Something travelled freely from a to b (bullet to its first impact, grenade path).</summary>
    public void AddAirRay(Vec3 a, Vec3 b, int weight)
    {
        var n = Math.Max(1, (int)(MathF.Sqrt(Sq(b.X - a.X) + Sq(b.Y - a.Y) + Sq(b.Z - a.Z)) / 16f));
        (int, int, int)? last = null;
        for (var i = 0; i <= n; i++)
        {
            var t = (float)i / n;
            var (cx, cy) = CellOf(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            var k = (cx, cy, ZBin(a.Z + (b.Z - a.Z) * t));
            if (k == last) continue;
            last = k;
            _air[k] = _air.TryGetValue(k, out var w) ? w + weight : weight;
        }
    }

    /// <summary>A point that is free air (e.g. a flying grenade).</summary>
    public void AddAirPoint(Vec3 p, int weight)
    {
        var (cx, cy) = CellOf(p.X, p.Y);
        var k = (cx, cy, ZBin(p.Z));
        _air[k] = _air.TryGetValue(k, out var w) ? w + weight : weight;
    }

    /// <summary>A surface was hit here (grenade bounce, bullet impact).</summary>
    public void AddSolid(Vec3 p)
    {
        var (cx, cy) = CellOf(p.X, p.Y);
        var k = (cx, cy, ZBin(p.Z));
        _solid[k] = _solid.TryGetValue(k, out var c) ? c + 1 : 1;
    }

    private static IEnumerable<(int, int, int)> RayCells(Vec3 a, Vec3 b)
    {
        var n = Math.Max(2, (int)(MathF.Sqrt(Sq(b.X - a.X) + Sq(b.Y - a.Y)) / 16f));
        for (var i = 0; i <= n; i++)
        {
            var t = 0.05f + 0.9f * i / n;
            var p = Lerp(a, b, t);
            var (cx, cy) = CellOf(p.X, p.Y);
            yield return (cx, cy, ZBin(p.Z));
        }
    }

    /// <summary>Levels in one cell whose feet z can lie in [zLow, zHigh].</summary>
    private IEnumerable<Level> LevelsIn(int cx, int cy, float zLow, float zHigh)
    {
        for (var zb = ZBin(zLow) - 1; zb <= ZBin(zHigh) + 1; zb++)
            if (_stand.TryGetValue((cx, cy, zb), out var l) && l.ZMax >= zLow && l.ZMin <= zHigh)
                yield return l;
    }

    /// <summary>Proven free by shots (in this cell or a neighbour, ±1 height step).</summary>
    public bool IsAir(Vec3 p)
    {
        var (cx, cy) = CellOf(p.X, p.Y);
        var zb = ZBin(p.Z);
        for (var dx = -1; dx <= 1; dx++)
        for (var dy = -1; dy <= 1; dy++)
        for (var dz = -1; dz <= 1; dz++)
            if (_air.TryGetValue((cx + dx, cy + dy, zb + dz), out var w) && w >= 3) return true;
        return false;
    }

    /// <summary>Body space above a place where players have stood.</summary>
    public bool IsStandSpace(Vec3 p)
    {
        var (cx, cy) = CellOf(p.X, p.Y);
        for (var dx = -1; dx <= 1; dx++)
        for (var dy = -1; dy <= 1; dy++)
            if (LevelsIn(cx + dx, cy + dy, p.Z - 100, p.Z + 40).Any())
                return true;
        return false;
    }

    /// <summary>
    /// True if p is just below a known floor (a level with many on-ground samples 12–64 units above it)
    /// and nobody has stood right below p. That space is the floor slab / ceiling: no free view through it.
    /// </summary>
    public bool IsUnderFloor(Vec3 p)
    {
        var (cx, cy) = CellOf(p.X, p.Y);
        if (_air.TryGetValue((cx, cy, ZBin(p.Z)), out var w) && w >= 3) return false;   // a shot went exactly here
        if (!LevelsIn(cx, cy, p.Z + SlabTop, p.Z + SlabBottom).Any(l => l.Ground >= FloorGround)) return false;
        // Someone stood less than a body height below p (box, ramp, stairs) → p is their body room
        return !LevelsIn(cx, cy, p.Z - BodyHeight, p.Z + 4).Any();
    }

    /// <summary>
    /// True if a camera raised from feet up to top would go through (or end up on) another floor:
    /// a floor in the same cell, or a floor in a neighbour cell that has open space below it (stacked floors).
    /// </summary>
    public bool FloorAbove(Vec3 feet, float top)
    {
        var (cx, cy) = CellOf(feet.X, feet.Y);
        var low = feet.Z + 40;
        for (var dx = -1; dx <= 1; dx++)
        for (var dy = -1; dy <= 1; dy++)
            foreach (var f in LevelsIn(cx + dx, cy + dy, low, top))
            {
                if (f.Ground < FloorGround || f.ZMin <= low || f.ZMin > top) continue;
                if (dx == 0 && dy == 0) return true;
                if (LevelsIn(cx + dx, cy + dy, f.ZMin - 400, f.ZMin - BodyHeight).Any()) return true;
            }
        return false;
    }

    /// <summary>
    /// A stand place with people in all four neighbour cells at about the same height: it is at least one
    /// cell away from any wall, so a camera there is not inside or against a wall.
    /// </summary>
    public bool IsInterior(Vec3 feet)
    {
        if (_geometry != null) return _geometry.IsCameraSpot(feet with { Z = feet.Z + EyeHeight });
        var (cx, cy) = CellOf(feet.X, feet.Y);
        bool Has(int x, int y) => LevelsIn(x, y, feet.Z - 40, feet.Z + 40).Any();
        return Has(cx + 1, cy) && Has(cx - 1, cy) && Has(cx, cy + 1) && Has(cx, cy - 1);
    }

    /// <summary>
    /// Highest camera height above feet that shots prove free and that does not go through a floor;
    /// otherwise eye height (a player stood there).
    /// </summary>
    public (float Raise, bool Verified) CameraHeight(Vec3 feet, float maxRaise)
    {
        if (_geometry != null)
        {
            // Real geometry: as high as the room allows (keeping the margin to the ceiling), never through a floor
            for (var r = _geometry.MaxRaise(feet, maxRaise); r >= EyeHeight; r -= 8)
                if (_geometry.IsCameraSpot(feet with { Z = feet.Z + r }))
                    return (r, r >= 100);
            return (EyeHeight, false);
        }
        for (var r = maxRaise; r >= 100; r -= 40)
        {
            var cam = feet with { Z = feet.Z + r };
            if (IsAir(cam) && !IsUnderFloor(cam) && !IsNearWall(cam) && !FloorAbove(feet, cam.Z + 16)) return (r, true);
        }
        return (EyeHeight, false);
    }

    /// <summary>A surface hit in this cell that is not just someone's floor.</summary>
    private bool SolidAt(int cx, int cy, int zb)
    {
        if (!_solid.ContainsKey((cx, cy, zb))) return false;
        var z = zb * Cell;
        return !LevelsIn(cx, cy, z - 24, z + 24).Any(l => l.Ground > 0);
    }

    /// <summary>
    /// A wallbang kill went through this cell and nothing proves the cell free → this is the wall
    /// (sheds, crates, doors you can shoot through but not see through).
    /// </summary>
    private bool WallbangAt(int cx, int cy, int zb)
    {
        if (!_wall.Contains((cx, cy, zb))) return false;
        if (_air.TryGetValue((cx, cy, zb), out var w) && w >= 3) return false;
        var z = zb * Cell;
        return !LevelsIn(cx, cy, z - 80, z + 8).Any();
    }

    /// <summary>
    /// True if p is probably inside or right next to a wall/obstacle (with a safety margin):
    /// - a surface was hit or a wallbang went through p's cell, or (margin) a neighbouring cell,
    ///   and nothing proves p free;
    /// - p is at body height next to a much-used floor, but nobody has ever stood in p's cell → wall.
    /// </summary>
    public bool IsNearWall(Vec3 p)
    {
        var (cx, cy) = CellOf(p.X, p.Y);
        var zb = ZBin(p.Z);
        _air.TryGetValue((cx, cy, zb), out var airHere);
        if (airHere >= 9) return false;                 // many things passed exactly here
        if (SolidAt(cx, cy, zb)) return true;
        if (airHere >= 3) return false;
        if (LevelsIn(cx, cy, p.Z - 80, p.Z + 8).Any()) return false;   // someone stood right below p
        if (_wall.Contains((cx, cy, zb))) return true;                  // the unproven part of a wallbang line

        // Safety margin: a surface hit or wallbang wall within WallMargin cells
        for (var dx = -WallMargin; dx <= WallMargin; dx++)
        for (var dy = -WallMargin; dy <= WallMargin; dy++)
        for (var dz = -1; dz <= 1; dz++)
            if ((dx | dy | dz) != 0 && (SolidAt(cx + dx, cy + dy, zb + dz) || WallbangAt(cx + dx, cy + dy, zb + dz)))
                return true;

        // Walk edge in this cell or (margin) a neighbouring cell
        if (IsWalkEdge(cx, cy, p.Z)) return true;
        return IsWalkEdge(cx + 1, cy, p.Z) || IsWalkEdge(cx - 1, cy, p.Z)
            || IsWalkEdge(cx, cy + 1, p.Z) || IsWalkEdge(cx, cy - 1, p.Z);
    }

    /// <summary>
    /// A cell nobody has ever stood in (at or below height z), right next to a much-used floor with z at
    /// body height above it, and with no floor on the far side either → a wall or obstacle.
    /// </summary>
    private bool IsWalkEdge(int cx, int cy, float z)
    {
        // Nobody has stood anywhere below z in this cell...
        if (LevelsIn(cx, cy, z - 400, z + 8).Any()) return false;
        // ...but right next to it is a much-used floor, and p is at body height above it.
        // A wall has the floor on one side only: if people stood on the opposite side too,
        // or on most sides, this is just a spot nobody happened to use.
        bool Used(int x, int y) => LevelsIn(x, y, z - 100, z - 8).Any();
        var used = 0;
        var edge = false;
        for (var dx = -1; dx <= 1; dx++)
        for (var dy = -1; dy <= 1; dy++)
        {
            if ((dx | dy) == 0 || !Used(cx + dx, cy + dy)) continue;
            used++;
            if (!edge && LevelsIn(cx + dx, cy + dy, z - 100, z - 8).Any(l => l.Ground >= EdgeGround)
                && !Used(cx - dx, cy - dy) && !Used(cx - 2 * dx, cy - 2 * dy))
                edge = true;
        }
        return edge && used <= 4;
    }

    /// <summary>
    /// Fraction of the line a→b that is known free, and how many points look blocked
    /// (under a known floor, or at/next to a wall – surfaces, walk edges and wallbang walls).
    /// </summary>
    public (float Free, int Suspicious) CheckLine(Vec3 a, Vec3 b)
    {
        if (_geometry != null)
            return _geometry.Blocks(a, b, GeometryClearance) ? (0f, 1) : (1f, 0);

        var len = MathF.Sqrt(Sq(b.X - a.X) + Sq(b.Y - a.Y) + Sq(b.Z - a.Z));
        var n = Math.Max(4, (int)(MathF.Sqrt(Sq(b.X - a.X) + Sq(b.Y - a.Y)) / 24f));
        int ok = 0, sus = 0;
        for (var i = 0; i <= n; i++)
        {
            var t = (float)i / n;
            var p = Lerp(a, b, t);
            if (IsUnderFloor(p)) { sus++; continue; }
            if (MathF.Min(t, 1 - t) * len > EndClearance && IsNearWall(p)) { sus++; continue; }
            if (IsAir(p) || IsStandSpace(p)) ok++;
        }
        return (ok / (float)(n + 1), sus);
    }

    /// <summary>
    /// Free view from a to b. With the map's geometry: nothing solid on the line. Without it: the whole line is known
    /// to be free and nothing on it looks like a wall.
    /// </summary>
    public bool CanSee(Vec3 a, Vec3 b)
    {
        if (_geometry != null) return !_geometry.Blocks(a, b, GeometryClearance);
        var (free, suspicious) = CheckLine(a, b);
        return free >= 0.9f && suspicious == 0;
    }

    // ---------------- File format (Maps/space_<map>.bin) ----------------
    // Little-endian. The files that come with the app are read here and merged with the current demo's data.
    //   char[8]  "CS2SPACE"
    //   int32    version = 4   (versions 1–3 are still read, with less information)
    //   float32  cell size (must be 32)
    //   int32    nStand, then nStand x { int32 cx, int32 cy, int32 zBin, float32 zMin, float32 zMax, int32 count, int32 ground }
    //   int32    nAir,   then nAir   x { int32 cx, int32 cy, int32 zBin, int32 weight }
    //   int32    nWall,  then nWall  x { int32 cx, int32 cy, int32 zBin }
    //   int32    nSolid, then nSolid x { int32 cx, int32 cy, int32 zBin, int32 count }     (version 3)
    //   int32    hasGeometry (0/1), then if 1 the map's voxel grid, see MapGeometry           (version 4)
    // cx = floor(x / 32), cy = floor(y / 32), zBin = round(z / 32).
    // Stand = feet positions per level; ground = samples standing on the ground (floor if >= 3).
    // Air = points on shots from eye (feet + 64) to hit point (feet + 40), weight 3 per non-wallbang kill, 1 per hit;
    // bullets from the eye to their first impact and flying grenades, weight 3 (a cell counts as free at weight >= 3).
    // Wall = wallbang kill lines (the part not proven free is treated as solid wall). Solid = grenade bounce points and bullet impacts (surface hits).
    // Version 1: stand = { int32 cx, int32 cy, float32 zMin, float32 zMax, int32 count } (one range per cell).
    private const string Magic = "CS2SPACE";
    private const int FileVersion = 4;

    /// <summary>File name for a map, e.g. "de_inferno" → "space_inferno.bin".</summary>
    public static string FileNameFor(string mapName) => $"space_{Cameras.ShortMapName(mapName)}.bin";

    /// <summary>Merges a space file into this map. Returns false if the file is missing or invalid.</summary>
    public bool TryMergeFile(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var r = new BinaryReader(File.OpenRead(path));
            if (new string(r.ReadChars(8)) != Magic) return false;
            var version = r.ReadInt32();
            if (version is < 1 or > FileVersion || r.ReadSingle() != Cell) return false;

            for (int i = 0, n = r.ReadInt32(); i < n; i++)
            {
                (int, int, int) k;
                Level l;
                if (version == 1)
                {
                    var (cx, cy) = (r.ReadInt32(), r.ReadInt32());
                    l = new Level(r.ReadSingle(), r.ReadSingle(), r.ReadInt32(), 0);
                    k = (cx, cy, ZBin(l.ZMin));
                }
                else
                {
                    k = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    l = new Level(r.ReadSingle(), r.ReadSingle(), r.ReadInt32(), r.ReadInt32());
                }
                _stand[k] = _stand.TryGetValue(k, out var v)
                    ? new Level(MathF.Min(v.ZMin, l.ZMin), MathF.Max(v.ZMax, l.ZMax), v.Count + l.Count, v.Ground + l.Ground)
                    : l;
            }
            for (int i = 0, n = r.ReadInt32(); i < n; i++)
            {
                var k = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                var w = r.ReadInt32();
                _air[k] = _air.TryGetValue(k, out var old) ? old + w : w;
            }
            for (int i = 0, n = r.ReadInt32(); i < n; i++)
                _wall.Add((r.ReadInt32(), r.ReadInt32(), r.ReadInt32()));
            if (version >= 3)
                for (int i = 0, n = r.ReadInt32(); i < n; i++)
                {
                    var k = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    var c = r.ReadInt32();
                    _solid[k] = _solid.TryGetValue(k, out var old) ? old + c : c;
                }
            if (version >= 4 && r.ReadInt32() == 1)
                _geometry = MapGeometry.Read(r);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Places where players have been: cell centre (feet z of each level) and how often.</summary>
    public IEnumerable<(Vec3 Feet, int Count)> StandPlaces() =>
        _stand.Select(kv => (new Vec3((kv.Key.Item1 + 0.5f) * Cell, (kv.Key.Item2 + 0.5f) * Cell, kv.Value.ZMin), kv.Value.Count));

    private static Vec3 Lerp(Vec3 a, Vec3 b, float t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

    private static float Sq(float v) => v * v;
}

public static class BombCamera
{
    /// <summary>Returns null if no position with a proven free view of the bomb was found.</summary>
    public static CameraShot? Build(SpaceMap space, Vec3 bomb, CameraKind kind, char site)
    {
        var explode = kind == CameraKind.BombSite;
        // Close enough that unknown space (possible walls) on the line is short
        var (minD, maxD, ideal, maxRaise) = explode ? (300f, 800f, 500f, 260f) : (160f, 480f, 280f, 180f);
        var target = bomb with { Z = bomb.Z + 16 };

        Vec3? best = null;
        var bestScore = float.MinValue;

        foreach (var (feet, count) in space.StandPlaces())
        {
            if (count < 2 || !space.IsInterior(feet)) continue;
            var d = MathF.Sqrt(Sq(feet.X - bomb.X) + Sq(feet.Y - bomb.Y));
            if (d < minD || d > maxD || MathF.Abs(feet.Z - bomb.Z) > 200) continue;

            var (raise, verified) = space.CameraHeight(feet, maxRaise);

            var cam = feet with { Z = feet.Z + raise };
            var (free, sus) = space.CheckLine(cam, target);
            if (free < 0.9f || sus > 0) continue;

            var score = free * 0.5f
                        + (verified ? 0.3f + 0.4f * raise / maxRaise : 0f)
                        - MathF.Abs(d - ideal) / 1500f
                        + Math.Min(count, 50) / 200f;
            if (score > bestScore) { bestScore = score; best = cam; }
        }

        if (best is not { } p) return null;
        var siteText = site != '\0' ? $" {site}" : "";
        var spot = new CameraSpot(explode ? $"auto bomb{siteText}" : $"auto defuse{siteText}", p.X, p.Y, p.Z);
        var shot = Cameras.AimAt(spot, target);
        return shot with { Distance = MathF.Sqrt(Sq(p.X - bomb.X) + Sq(p.Y - bomb.Y) + Sq(p.Z - bomb.Z)) };
    }

    private static float Sq(float v) => v * v;
}

/// <summary>
/// Builds cameras for a kill on the fly: one from the side (killer and victim both in frame) and one
/// over the killer's shoulder. Only positions with a known free view of both players are used.
/// If no position sees both (long-range kills, tight corners), a camera that sees the killer from the side or
/// behind, looking in the direction of the shot, is used instead ("auto killer").
/// </summary>
public static class KillCamera
{
    private const float KillerAim = 56f;   // aim at chest/head height
    private const float VictimAim = 40f;

    /// <param name="shift">0 = aim at the killer, 0.5 = halfway to the victim.</param>
    public static List<CameraShot> Build(SpaceMap space, Vec3 killer, Vec3? victim, float shift)
    {
        var result = new List<CameraShot>();
        var center = victim is { } v0 ? Mid(killer, v0) : killer;
        var (minD, maxD, ideal) = victim != null ? (200f, 580f, 360f) : (160f, 480f, 300f);
        var killerEye = killer with { Z = killer.Z + KillerAim };
        Vec3? victimHit = victim is { } v1 ? v1 with { Z = v1.Z + VictimAim } : null;

        var axis = victim is { } v2 ? Norm2(v2.X - killer.X, v2.Y - killer.Y) : (0f, 0f);

        var side = new List<(Vec3 Cam, float Score)>();
        var shoulder = new List<(Vec3 Cam, float Score)>();

        foreach (var (feet, count) in space.StandPlaces())
        {
            if (count < 2 || !space.IsInterior(feet)) continue;
            var d = Dist2(feet, center);
            if (d < minD || d > maxD || MathF.Abs(feet.Z - killer.Z) > 200) continue;
            if (Dist2(feet, killer) < 120 || (victim is { } vv && Dist2(feet, vv) < 120)) continue;

            var (raise, verified) = space.CameraHeight(feet, 220f);
            var cam = feet with { Z = feet.Z + raise };

            var baseScore = (verified ? 0.2f + 0.3f * raise / 220f : 0f)
                            - MathF.Abs(d - ideal) / 1500f
                            + Math.Min(count, 50) / 250f;

            if (victim is { } v)
            {
                // Both players must fit in the picture (about 70° apart at most)
                var toK = Norm2(killer.X - cam.X, killer.Y - cam.Y);
                var toV = Norm2(v.X - cam.X, v.Y - cam.Y);
                if (toK.Item1 * toV.Item1 + toK.Item2 * toV.Item2 < MathF.Cos(70f * MathF.PI / 180f)) continue;

                var look = Norm2(center.X - cam.X, center.Y - cam.Y);
                var cos = look.Item1 * axis.Item1 + look.Item2 * axis.Item2;   // 1 = looking from killer toward victim
                var sin = MathF.Sqrt(MathF.Max(0, 1 - cos * cos));
                side.Add((cam, baseScore + sin * 0.6f));
                if (cos > 0.6f && Dist2(feet, killer) < Dist2(feet, v))
                    shoulder.Add((cam, baseScore + cos * 0.6f));
            }
            else
            {
                side.Add((cam, baseScore));
            }
        }

        var aim = victimHit is { } vh ? Lerp(killerEye, vh, Math.Clamp(shift, 0f, 0.5f)) : killerEye;

        bool Visible(Vec3 cam)
        {
            var (f1, s1) = space.CheckLine(cam, killerEye);
            if (f1 < 0.9f || s1 > 0) return false;
            if (victimHit is not { } vh2) return true;
            var (f2, s2) = space.CheckLine(cam, vh2);
            return f2 >= 0.9f && s2 == 0;
        }

        Vec3? First(List<(Vec3 Cam, float Score)> list, Vec3? avoid)
        {
            // Line checks are the expensive part: test the best-scoring candidates first
            foreach (var (cam, _) in list.OrderByDescending(c => c.Score).Take(space.Geometry != null ? 3000 : 250))
            {
                if (avoid is { } a && Dist2(cam, a) < 150) continue;
                if (Visible(cam)) return cam;
            }
            return null;
        }

        var sideCam = First(side, null);
        if (sideCam is { } sc) result.Add(Shot("auto side", sc, aim, killer));
        var shoulderCam = First(shoulder, sideCam);
        if (shoulderCam is { } oc) result.Add(Shot("auto shoulder", oc, aim, killer));

        if (result.Count == 0 && victimHit is { } target && KillerOnly(space, killer, killerEye, target, axis) is { } kc)
        {
            // Aim at the killer, a little toward the victim so the direction of the shot shows
            var toVictim = MathF.Sqrt(Sq(target.X - killerEye.X) + Sq(target.Y - killerEye.Y));
            var killerAim = Lerp(killerEye, target, Math.Min(Math.Clamp(shift, 0f, 0.5f), 120f / Math.Max(toVictim, 1f)));
            result.Add(Shot("auto killer", kc, killerAim, killer));
        }
        return result;
    }

    /// <summary>A camera with a free view of the killer, preferably from the side/behind in the shot direction.</summary>
    private static Vec3? KillerOnly(SpaceMap space, Vec3 killer, Vec3 killerEye, Vec3 target, (float, float) axis)
    {
        const float minD = 140f, maxD = 420f, ideal = 260f;
        var list = new List<(Vec3 Cam, float Score)>();
        foreach (var (feet, count) in space.StandPlaces())
        {
            if (count < 2) continue;
            var d = Dist2(feet, killer);
            if (d < minD || d > maxD || MathF.Abs(feet.Z - killer.Z) > 160) continue;
            if (!space.IsInterior(feet)) continue;
            var (raise, verified) = space.CameraHeight(feet, 200f);
            var cam = feet with { Z = feet.Z + raise };
            var look = Norm2(killer.X - cam.X, killer.Y - cam.Y);
            var cos = look.Item1 * axis.Item1 + look.Item2 * axis.Item2;   // 1 = from behind, toward the victim
            if (cos < -0.2f) continue;                                       // not in the victim's face
            var score = (verified ? 0.2f + 0.3f * raise / 200f : 0f)
                        - MathF.Abs(d - ideal) / 1000f
                        + (1 - MathF.Abs(cos - 0.6f)) * 0.5f
                        + Math.Min(count, 50) / 250f;
            list.Add((cam, score));
        }
        foreach (var (cam, _) in list.OrderByDescending(c => c.Score).Take(space.Geometry != null ? 3000 : 250))
        {
            var (f, sus) = space.CheckLine(cam, killerEye);
            if (f >= 0.9f && sus == 0) return cam;
        }
        return null;
    }

    private static CameraShot Shot(string name, Vec3 cam, Vec3 aim, Vec3 killer)
    {
        var shot = Cameras.AimAt(new CameraSpot(name, cam.X, cam.Y, cam.Z), aim);
        return shot with { Distance = MathF.Sqrt(Sq(cam.X - killer.X) + Sq(cam.Y - killer.Y) + Sq(cam.Z - killer.Z)) };
    }

    private static Vec3 Mid(Vec3 a, Vec3 b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2, (a.Z + b.Z) / 2);
    private static Vec3 Lerp(Vec3 a, Vec3 b, float t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
    private static float Dist2(Vec3 a, Vec3 b) => MathF.Sqrt(Sq(a.X - b.X) + Sq(a.Y - b.Y));
    private static (float, float) Norm2(float x, float y)
    {
        var l = MathF.Sqrt(x * x + y * y);
        return l < 1e-3f ? (0f, 0f) : (x / l, y / l);
    }
    private static float Sq(float v) => v * v;
}
