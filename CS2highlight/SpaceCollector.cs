using DemoFile;
using DemoFile.Game.Cs;

namespace CS2highlight;

/// <summary>
/// Collects open-space data while a demo is read, for the automatic cameras.
///
/// - Stand: every living player's feet, sampled every few ticks, plus footsteps, shots, hurts, kills and
///   spawn positions; marked on-ground from the pawn's FL_ONGROUND flag (floors).
/// - Air: kills (weight 3) and hits (weight 1) from eye to target; every bullet from the eye to its first
///   impact (weight 3); every position of a flying grenade (weight 3).
/// - Wall: wallbang kill lines.
/// - Solid: bullet impact points and grenade bounce points (where something hit a wall or floor).
/// Grenade, fire, bomb and knife damage does not count as a line of sight.
/// </summary>
public sealed class SpaceCollector
{
    private const int SampleTicks = 8;      // player feet: 8 per second at 64 tick
    private const uint FlOnGround = 1;
    private const float StandingEye = 64f;

    private readonly CsDemoParser _demo;
    private readonly SpaceMap _space;
    private readonly List<Impact> _impacts = new();
    private readonly Dictionary<uint, (Vec3 Pos, int Bounces)> _nades = new();
    private readonly HashSet<uint> _seenNades = new();
    private int _lastSample = -SampleTicks;
    private int _lastNadeTick = -1;

    private readonly record struct Impact(int Tick, int Player, Vec3 Eye, Vec3 Hit, bool OnPlayer);

    private SpaceCollector(CsDemoParser demo, SpaceMap space)
    {
        _demo = demo;
        _space = space;
    }

    /// <summary>Subscribes to the parser's events. Call <see cref="Finish"/> after the demo is read.</summary>
    public static SpaceCollector Attach(CsDemoParser demo, SpaceMap space)
    {
        var c = new SpaceCollector(demo, space);
        c.Subscribe();
        return c;
    }

    private void Subscribe()
    {
        var demo = _demo;

        demo.OnCommandFinishPersistent += OnTick;

        // Everyone stands in spawn when freeze time ends
        demo.Source1GameEvents.RoundFreezeEnd += _ =>
        {
            foreach (var p in demo.Players)
                if (p.PawnIsAlive) Stand(p.PlayerPawn);
        };

        demo.Source1GameEvents.PlayerFootstep += e =>
        {
            if (PosOf(e.PlayerPawn ?? e.Player?.PlayerPawn) is { } p) _space.AddStand(p, true);
        };

        demo.Source1GameEvents.WeaponFire += e => Stand(e.PlayerPawn ?? e.Player?.PlayerPawn);

        demo.Source1GameEvents.BulletImpact += e =>
        {
            var pawn = e.PlayerPawn ?? e.Player?.PlayerPawn;
            if (PosOf(pawn) is not { } feet) return;
            var eyeZ = pawn!.ViewOffset.Z is > 20 and < 80 ? pawn.ViewOffset.Z : StandingEye;
            var hit = new Vec3(e.X, e.Y, e.Z);
            _impacts.Add(new Impact(demo.CurrentDemoTick.Value, (int)e.PlayerIndex.Value,
                feet with { Z = feet.Z + eyeZ }, hit, IsOnPlayer(hit, pawn)));
        };

        demo.Source1GameEvents.PlayerHurt += e =>
        {
            var victimPawn = e.PlayerPawn ?? e.Player?.PlayerPawn;
            var attackerPawn = e.AttackerPawn ?? e.Attacker?.PlayerPawn;
            Stand(victimPawn);
            Stand(attackerPawn);
            // No wallbang flag on hurt events: weight 1, so a spot needs several hits to count as proven free
            if (PosOf(victimPawn) is { } v && PosOf(attackerPawn) is { } a && e.Attacker != null
                && !ReferenceEquals(e.Player, e.Attacker) && !IsNoLineOfSight(e.Weapon))
                _space.AddShot(a, v, 1);
        };

        demo.Source1GameEvents.PlayerDeath += e =>
        {
            if (e.Player == null) return;
            var victimPawn = e.PlayerPawn ?? e.Player.PlayerPawn;
            var attackerPawn = e.Attacker != null && !ReferenceEquals(e.Attacker, e.Player)
                ? e.AttackerPawn ?? e.Attacker.PlayerPawn
                : null;
            Stand(victimPawn);
            Stand(attackerPawn);
            if (PosOf(victimPawn) is not { } v || PosOf(attackerPawn) is not { } a || IsNoLineOfSight(e.Weapon)) return;

            if (e.Penetrated == 0)
                _space.AddShot(a, v, 3);
            else
                _space.AddWallbang(a, v);
        };
    }

    private void OnTick()
    {
        var tick = _demo.CurrentDemoTick.Value;

        // Player feet a few times per second: maps out where the floors are
        if (tick - _lastSample >= SampleTicks)
        {
            _lastSample = tick;
            foreach (var p in _demo.Players)
                if (p.PawnIsAlive) Stand(p.PlayerPawn);
        }

        // Flying grenades every tick: the path is free air, a bounce is a surface
        if (tick == _lastNadeTick) return;
        _lastNadeTick = tick;
        _seenNades.Clear();
        foreach (var ent in _demo.Entities)
        {
            if (ent is not CBaseCSGrenadeProjectile nade) continue;
            var o = nade.Origin;
            if (o.X == 0 && o.Y == 0 && o.Z == 0) continue;
            var idx = nade.EntityIndex.Value;
            var pos = new Vec3(o.X, o.Y, o.Z);
            _seenNades.Add(idx);

            if (_nades.TryGetValue(idx, out var prev) && nade.Bounces >= prev.Bounces && Dist(prev.Pos, pos) < 300)
            {
                if (Dist(prev.Pos, pos) > 2) _space.AddAirRay(prev.Pos, pos, 3);
                if (nade.Bounces > prev.Bounces) _space.AddSolid(pos);
            }
            else
            {
                _space.AddAirPoint(pos, 3);
            }
            _nades[idx] = (pos, nade.Bounces);
        }
        if (_nades.Count > _seenNades.Count)
            foreach (var idx in _nades.Keys.Where(k => !_seenNades.Contains(k)).ToList())
                _nades.Remove(idx);
    }

    /// <summary>
    /// Processes the bullet impacts. Impacts from one player in one tick are one shot (or shotgun pellets):
    /// the nearest impact in each direction is where the bullet first hit something, so the line from the
    /// eye up to it is free. Farther impacts in the same direction are penetrations (the line goes through a wall).
    /// </summary>
    public void Finish()
    {
        foreach (var group in _impacts.GroupBy(i => (i.Tick, i.Player)))
        {
            var shots = group.OrderBy(i => Dist(i.Eye, i.Hit)).ToList();
            var firstDirs = new List<Vec3>();
            foreach (var s in shots)
            {
                var len = Dist(s.Eye, s.Hit);
                if (len < 1) continue;
                var dir = new Vec3((s.Hit.X - s.Eye.X) / len, (s.Hit.Y - s.Eye.Y) / len, (s.Hit.Z - s.Eye.Z) / len);
                var behindOther = firstDirs.Any(d => d.X * dir.X + d.Y * dir.Y + d.Z * dir.Z > 0.9995f);
                if (!behindOther)
                {
                    firstDirs.Add(dir);
                    // Free from the eye to just before the impact
                    if (len > 48)
                        _space.AddAirRay(s.Eye, new Vec3(s.Hit.X - dir.X * 20, s.Hit.Y - dir.Y * 20, s.Hit.Z - dir.Z * 20), 3);
                }
                if (!s.OnPlayer) _space.AddSolid(s.Hit);
            }
        }
        _impacts.Clear();
    }

    private void Stand(CCSPlayerPawn? pawn)
    {
        if (PosOf(pawn) is { } p) _space.AddStand(p, (pawn!.Flags & FlOnGround) != 0);
    }

    /// <summary>The bullet hit a player (not a wall): someone other than the shooter is standing at that point.</summary>
    private bool IsOnPlayer(Vec3 hit, CCSPlayerPawn shooter)
    {
        foreach (var p in _demo.Players)
        {
            if (!p.PawnIsAlive || p.PlayerPawn is not { } pawn || ReferenceEquals(pawn, shooter)) continue;
            var o = pawn.Origin;
            if (MathF.Abs(o.X - hit.X) <= 24 && MathF.Abs(o.Y - hit.Y) <= 24 && hit.Z >= o.Z - 4 && hit.Z <= o.Z + 80)
                return true;
        }
        return false;
    }

    private static Vec3? PosOf(CCSPlayerPawn? pawn)
    {
        if (pawn == null) return null;
        var o = pawn.Origin;
        return o.X == 0 && o.Y == 0 && o.Z == 0 ? null : new Vec3(o.X, o.Y, o.Z);
    }

    private static float Dist(Vec3 a, Vec3 b) =>
        MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));

    /// <summary>Damage that does not prove a free line of sight (grenades, fire, bomb, fall damage, knife).</summary>
    private static bool IsNoLineOfSight(string? weapon) => (weapon ?? "") switch
    {
        "" or "world" or "worldspawn" or "hegrenade" or "inferno" or "molotov" or "incgrenade"
            or "flashbang" or "smokegrenade" or "decoy" or "planted_c4" or "knife" => true,
        _ => weapon!.StartsWith("knife") || weapon.StartsWith("bayonet")
    };
}
