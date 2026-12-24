using DemoFile;
using DemoFile.Game.Cs;

namespace CS2highlight;

/// <summary>Where a player is at one moment: feet, aim, how far down he crouches (0–1), and whether he is alive.</summary>
public readonly record struct Pose(Vec3 Feet, float Pitch, float Yaw, float Duck, bool Alive);

/// <summary>
/// Position and aim of every player through the demo, sampled <see cref="Step"/> ticks apart. Lookups in between
/// are interpolated. A dead player stays where he died.
/// </summary>
public sealed class Tracks
{
    /// <summary>Ticks between two samples (16 per second).</summary>
    public const int Step = 4;

    /// <summary>Samples further apart than this are not joined (the demo has a hole, or the player was dead).</summary>
    private const int LongestGap = 16;

    private readonly Dictionary<string, (List<int> Ticks, List<Pose> Poses)> _players = new();

    public IEnumerable<string> Players => _players.Keys;

    /// <summary>Adds a living player's position. Ticks must come in order.</summary>
    public void Add(string player, int tick, Vec3 feet, float pitch, float yaw, float duck)
    {
        if (!_players.TryGetValue(player, out var t)) _players[player] = t = ([], []);
        if (t.Ticks.Count > 0 && t.Ticks[^1] >= tick) return;
        t.Ticks.Add(tick);
        t.Poses.Add(new Pose(feet, pitch, yaw, duck, true));
    }

    /// <summary>The player at a tick, or null if he has not been seen yet.</summary>
    public Pose? At(string player, int tick)
    {
        if (!_players.TryGetValue(player, out var t)) return null;
        var i = t.Ticks.BinarySearch(tick);
        if (i >= 0) return t.Poses[i];
        i = ~i - 1; // the last sample before the tick
        if (i < 0) return null;

        var a = t.Poses[i];
        if (i + 1 < t.Ticks.Count && t.Ticks[i + 1] - t.Ticks[i] <= LongestGap)
        {
            var b = t.Poses[i + 1];
            var f = (tick - t.Ticks[i]) / (float)(t.Ticks[i + 1] - t.Ticks[i]);
            return new Pose(a.Feet + (b.Feet - a.Feet) * f, a.Pitch + (b.Pitch - a.Pitch) * f,
                a.Yaw + Angles.Wrap(b.Yaw - a.Yaw) * f, a.Duck + (b.Duck - a.Duck) * f, true);
        }
        // No more samples right after: dead (or the demo ended)
        return a with { Alive = tick - t.Ticks[i] <= Step };
    }

    /// <summary>The longest distance from the player's place at <paramref name="around"/> during from–to.</summary>
    public float Movement(string player, int from, int to, int around)
    {
        if (At(player, around) is not { } mid) return float.MaxValue;
        var longest = 0f;
        for (var t = from; t <= to; t += 8)
            if (At(player, t) is { } p) longest = MathF.Max(longest, (p.Feet - mid.Feet).Length);
        return longest;
    }
}

/// <summary>Fills the demo's <see cref="Tracks"/>, smokes and shots while it is read.</summary>
internal static class TrackCollector
{
    /// <summary>A smoke without an end event lasts this long.</summary>
    private const int SmokeTicks = 22 * DemoAnalyzer.TickRate;

    public static void Attach(CsDemoParser demo, DemoData data)
    {
        var last = -Tracks.Step;
        demo.OnCommandFinishPersistent += () =>
        {
            var tick = demo.CurrentDemoTick.Value;
            if (tick - last < Tracks.Step) return;
            last = tick;
            foreach (var p in demo.Players)
            {
                if (!p.PawnIsAlive || p.PlayerPawn is not { } pawn) continue;
                var o = pawn.Origin;
                if (o.X == 0 && o.Y == 0 && o.Z == 0) continue;
                var aim = pawn.EyeAngles;
                data.Tracks.Add(DemoAnalyzer.KeyOf(p), tick, new Vec3(o.X, o.Y, o.Z), aim.Pitch, aim.Yaw,
                    pawn.MovementServices?.DuckAmount ?? 0);
            }
        };

        demo.Source1GameEvents.WeaponFire += e =>
        {
            if (e.Player == null) return;
            var w = e.Weapon.StartsWith("weapon_") ? e.Weapon[7..] : e.Weapon;
            data.Shots.Add(new ShotRecord(demo.CurrentDemoTick.Value, DemoAnalyzer.KeyOf(e.Player), w));
        };

        // The cloud needs about half a second to grow
        var open = new Dictionary<int, int>(); // grenade entity → index in data.Smokes
        demo.Source1GameEvents.SmokegrenadeDetonate += e =>
        {
            var start = demo.CurrentDemoTick.Value + DemoAnalyzer.TickRate / 2;
            open[e.Entityid] = data.Smokes.Count;
            data.Smokes.Add(new SmokeCloud(start, start + SmokeTicks,
                new Vec3(e.X, e.Y, e.Z + SmokeCloud.CenterHeight)));
        };
        demo.Source1GameEvents.SmokegrenadeExpired += e =>
        {
            if (open.Remove(e.Entityid, out var i))
                data.Smokes[i] = data.Smokes[i] with { EndTick = demo.CurrentDemoTick.Value };
        };

        demo.Source1GameEvents.PlayerDisconnect += e =>
        {
            if (e.Player != null)
                data.Disconnects.Add((demo.CurrentDemoTick.Value, DemoAnalyzer.KeyOf(e.Player)));
        };
    }
}
