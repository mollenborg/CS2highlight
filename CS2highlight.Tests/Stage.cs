using System.IO.Compression;

namespace CS2highlight.Tests;

/// <summary>
/// A flat, made-up map with two players: "s" (T) stands at 0,0 and looks along +x, "v" (CT) stands at 400,0.
/// The same set-up as Demo Dojo's test_kamera.py, whose results the camera tests are compared with.
/// </summary>
public sealed class Stage
{
    public const int T = 1320;                 // the tick of the kill
    public const int From = 600, To = 3000;

    public DemoData Data { get; } = new() { FilePath = "stage.dem", MapName = "de_stage", LastTick = To };
    public RoundInfo Round { get; } = new() { Number = 1, StartTick = 650, EndTick = To - 100, Winner = Team.T };

    /// <param name="walls">Solid boxes: min and max corner. The floor is always there.</param>
    public Stage(params (Vec3 Min, Vec3 Max)[] walls)
    {
        Data.Rounds.Add(Round);
        LoadGeometry(Data.Space, walls);
        Player("s", Team.T, _ => default, 0, 1);
        Player("v", Team.CT, _ => new Vec3(400, 0, 0), 180, 2);
    }

    public Stage Player(string key, Team team, Func<int, Vec3> place, float yaw, int entity, int diesAt = int.MaxValue)
    {
        Data.Players[key] = new PlayerStats { Key = key, Name = key.ToUpperInvariant(), Team = team };
        Round.Roster[key] = team;
        Round.EntityIndex[key] = entity;
        for (var t = From; t <= To && t <= diesAt; t += Tracks.Step)
        {
            var p = place(t);
            Data.Tracks.Add(key, t, p, 0, yaw, 0);
        }
        return this;
    }

    public Stage Kill(int tick, string? attacker, string victim, string weapon = "ak47", int penetrated = 0, bool smoke = false)
    {
        Data.Kills.Add(new KillRecord
        {
            Tick = tick, RoundIndex = 0, AttackerKey = attacker, VictimKey = victim, Weapon = weapon,
            AttackerTeam = attacker != null ? Round.Roster[attacker] : Team.None, VictimTeam = Round.Roster[victim],
            Penetrated = penetrated, ThroughSmoke = smoke,
            AttackerPos = attacker != null ? Data.Tracks.At(attacker, tick)?.Feet : null,
            VictimPos = Data.Tracks.At(victim, tick)?.Feet
        });
        return this;
    }

    public Stage Shots(string player, string weapon, params int[] ticks)
    {
        Data.Shots.AddRange(ticks.Select(t => new ShotRecord(t, player, weapon)));
        return this;
    }

    public Stage Smoke(float x, float y, float z)
    {
        Data.Smokes.Add(new SmokeCloud(From, To, new Vec3(x, y, z)));
        return this;
    }

    public PlacedCamera? Find(CameraAngle angle, int from = 1224, int to = 1448) =>
        new ClipCameras(Data).Find(angle, from, to, [new KeyMoment(T, "s", "v")]);

    /// <summary>A clip of s, and its cuts as seconds and names, e.g. "0.0 first-person, 9.5 side".</summary>
    public string Cuts(int from, int to, params string[] tags)
    {
        var h = new Highlight
        {
            PlayerKey = "s", PlayerName = "S", RoundNumber = 1, Round = Round, EntityIndex = 1, StartTick = from, EndTick = to
        };
        h.Tags.AddRange(tags);
        var plan = new CutPlanner(Data, new ClipCameras(Data)).Plan(h, 0.3f);
        return plan == null ? "one view" : Describe(plan, 0);
    }

    /// <summary>The cuts as "tick name", with the ticks counted from <paramref name="zero"/>.</summary>
    public static string Describe(ViewOption plan, int zero) =>
        string.Join(", ", plan.Cuts!.Select(c => $"{c.Tick - zero} " + (c.View.Kind switch
        {
            ViewKind.Camera => c.View.Shot!.Spot.Name["auto ".Length..],
            ViewKind.Chase => "chase",
            _ => c.View.EntityIndex > 0 ? c.View.Label : "eyes"
        })));

    /// <summary>Writes a space file with 8-unit voxels and reads it back, so the file format is tested too.</summary>
    private static void LoadGeometry(SpaceMap space, (Vec3 Min, Vec3 Max)[] walls)
    {
        const int nx = 512, ny = 256, nz = 72;
        const float size = 8;
        var origin = new Vec3(-1024, -1024, -64);
        var bits = new byte[nx * ny * nz / 8];
        for (var z = 0; z < nz; z++)
        for (var y = 0; y < ny; y++)
        for (var x = 0; x < nx; x++)
        {
            var p = origin + new Vec3(x + 0.5f, y + 0.5f, z + 0.5f) * size;
            if (p.Z > 0 && !walls.Any(w => p.X > w.Min.X && p.X < w.Max.X && p.Y > w.Min.Y && p.Y < w.Max.Y &&
                                           p.Z > w.Min.Z && p.Z < w.Max.Z)) continue;
            var i = (z * ny + y) * nx + x;
            bits[i >> 3] |= (byte)(1 << (i & 7));
        }

        var path = Path.GetTempFileName();
        try
        {
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write("CS2SPACE"u8);
                w.Write(4);
                w.Write(32f);
                for (var i = 0; i < 4; i++) w.Write(0);     // no stand, air, wall and solid data
                w.Write(1);
                foreach (var f in new[] { origin.X, origin.Y, origin.Z, size }) w.Write(f);
                w.Write(nx);
                w.Write(ny);
                w.Write(nz);
                var packed = new MemoryStream();
                using (var d = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true)) d.Write(bits);
                w.Write((int)packed.Length);
                w.Write(packed.ToArray());
            }
            Test.True(space.TryMergeFile(path) && space.Geometry != null, "the space file could not be read");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A wall across the map at this y (or x).</summary>
    public static (Vec3, Vec3) WallY(float y, float thick = 16) =>
        (new Vec3(-2000, MathF.Min(y, y + thick), 0), new Vec3(4000, MathF.Max(y, y + thick), 1000));
}
