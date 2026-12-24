using DemoFile;
using DemoFile.Game.Cs;

namespace CS2highlight;

/// <summary>Reads a CS2 .dem once and collects kills, rounds and players.</summary>
public static class DemoAnalyzer
{
    public const int TickRate = 64;

    private static readonly string[] GrenadeWeapons =
        ["hegrenade", "molotov", "incgrenade", "flashbang", "smokegrenade", "decoy"];

    public static async Task<DemoData> AnalyzeAsync(string path, CancellationToken ct = default)
    {
        var data = new DemoData { FilePath = path };
        var demo = new CsDemoParser();

        RoundInfo? current = null;
        var alive = new Dictionary<string, Team>();

        demo.PacketEvents.SvcServerInfo += e => data.MapName = e.MapName;

        // Open space for automatic cameras (floors, walls, free lines)
        var space = SpaceCollector.Attach(demo, data.Space);

        // Positions and aim, smokes and shots, for checking cameras through a whole clip and for placing cuts
        TrackCollector.Attach(demo, data);

        // round_start = freeze time begins (players are in spawn)
        var freezeStartTick = 0;
        demo.Source1GameEvents.RoundStart += _ => freezeStartTick = demo.CurrentDemoTick.Value;

        // The round "starts" when freeze time ends
        demo.Source1GameEvents.RoundFreezeEnd += _ =>
        {
            if (IsWarmup(demo))
            {
                current = null;
                return;
            }

            current = new RoundInfo
            {
                Number = SafeRoundNumber(demo),
                StartTick = demo.CurrentDemoTick.Value,
                RoundTimeSeconds = SafeRoundTime(demo),
                FreezeStartTick = freezeStartTick
            };

            alive.Clear();
            var spawnT = new List<Vec3>();
            var spawnCT = new List<Vec3>();
            foreach (var p in demo.Players)
            {
                var team = ToTeam(p.CSTeamNum);
                if (team == Team.None) continue;

                var key = Register(data, p);
                current.Roster[key] = team;
                current.EntityIndex[key] = (int)p.EntityIndex.Value;
                if (p.PawnIsAlive) alive[key] = team;

                if (p.PlayerPawn is { } pawn)
                {
                    var o = pawn.Origin;
                    (team == Team.T ? spawnT : spawnCT).Add(new Vec3(o.X, o.Y, o.Z));
                }
            }

            current.SpawnCenterT = Center(spawnT);
            current.SpawnCenterCT = Center(spawnCT);
            data.Rounds.Add(current);
        };

        demo.Source1GameEvents.PlayerDeath += e =>
        {
            if (current == null || e.Player == null) return;

            var victimKey = Register(data, e.Player);
            var victimTeam = ToTeam(e.Player.CSTeamNum);

            string? attackerKey = null;
            var attackerTeam = Team.None;
            var attackerHealth = -1;
            Vec3? attackerPos = null;
            Vec3? victimPos = null;
            if ((e.PlayerPawn ?? e.Player.PlayerPawn) is { } victimPawn)
            {
                var vo = victimPawn.Origin;
                victimPos = new Vec3(vo.X, vo.Y, vo.Z);
            }
            if (e.Attacker != null && !ReferenceEquals(e.Attacker, e.Player))
            {
                attackerKey = Register(data, e.Attacker);
                attackerTeam = ToTeam(e.Attacker.CSTeamNum);
                attackerHealth = e.AttackerPawn?.Health ?? -1;
                if (e.AttackerPawn is { } pawn)
                {
                    var o = pawn.Origin;
                    attackerPos = new Vec3(o.X, o.Y, o.Z);
                }
            }

            alive.Remove(victimKey);

            // Killed while planting/defusing (the abort event may come just before or just after the death)
            var deathTick = demo.CurrentDemoTick.Value;
            var attempt = data.BombAttempts.LastOrDefault(a =>
                a.PlayerKey == victimKey && a.RoundIndex == data.Rounds.Count - 1 && !a.Completed && !a.Denied &&
                (a.EndTick == 0 || deathTick - a.EndTick <= TickRate / 4) &&
                deathTick - a.Tick <= (a.IsDefuse ? 10.5 : 3.5) * TickRate);
            if (attempt != null && attackerKey != null && attackerTeam != Team.None && attackerTeam != victimTeam)
            {
                attempt.Denied = true;
                attempt.DeniedTick = deathTick;
                attempt.DeniedByKey = attackerKey;
                attempt.DenierPos = attackerPos;
                attempt.Weapon = e.Weapon;
                if (attempt.EndTick == 0) attempt.EndTick = deathTick;
            }


            var kill = new KillRecord
            {
                Tick = demo.CurrentDemoTick.Value,
                RoundIndex = data.Rounds.Count - 1,
                AttackerKey = attackerKey,
                AttackerTeam = attackerTeam,
                VictimKey = victimKey,
                VictimTeam = victimTeam,
                Weapon = e.Weapon,
                Headshot = e.Headshot,
                Noscope = e.Noscope,
                ThroughSmoke = e.Thrusmoke,
                AttackerBlind = e.Attackerblind,
                AttackerInAir = e.Attackerinair,
                Penetrated = e.Penetrated,
                AttackerHealth = attackerHealth,
                AttackerPos = attackerPos,
                VictimPos = victimPos,
                AliveT = alive.Count(kv => kv.Value == Team.T),
                AliveCT = alive.Count(kv => kv.Value == Team.CT)
            };
            data.Kills.Add(kill);

            data.Players[victimKey].Deaths++;
            if (e.Assister != null && !ReferenceEquals(e.Assister, e.Player) &&
                ToTeam(e.Assister.CSTeamNum) != victimTeam)
                data.Players[Register(data, e.Assister)].Assists++;
            if (attackerKey != null && !kill.IsTeamKill)
            {
                data.Players[attackerKey].Kills++;
                if (kill.Headshot) data.Players[attackerKey].Headshots++;
            }
        };

        // Damage to teammates (grenades, fire, knife, shots) – for the optional "team damage" highlight –
        // and all HE/fire hits (enemies and teammates) for the "grenade damage" highlight
        demo.Source1GameEvents.PlayerHurt += e =>
        {
            if (current != null && e.Player != null && e.DmgHealth > 0)
            {
                var own = e.Attacker == null || ReferenceEquals(e.Attacker, e.Player);
                data.Hits.Add(new HitRecord(demo.CurrentDemoTick.Value, data.Rounds.Count - 1,
                    own ? null : Register(data, e.Attacker!), Register(data, e.Player), e.Weapon, e.DmgHealth, e.Health,
                    !own && ToTeam(e.Attacker!.CSTeamNum) == ToTeam(e.Player.CSTeamNum)));
            }
            if (current == null || e.Player == null || e.Attacker == null) return;
            if (ReferenceEquals(e.Attacker, e.Player) || e.DmgHealth <= 0) return;
            var team = ToTeam(e.Player.CSTeamNum);
            if (team == Team.None) return;
            var friendly = team == ToTeam(e.Attacker.CSTeamNum);
            var grenadeHit = e.Weapon.ToLowerInvariant() is "hegrenade" or "inferno" or "molotov" or "incgrenade";
            if (!friendly && !grenadeHit) return;

            var record = new TeamDamageRecord
            {
                Tick = demo.CurrentDemoTick.Value,
                RoundIndex = data.Rounds.Count - 1,
                AttackerKey = Register(data, e.Attacker),
                VictimKey = Register(data, e.Player),
                Team = team,
                Weapon = e.Weapon,
                Damage = e.DmgHealth,
                HealthAfter = e.Health,
                AttackerPos = PosOf(e.Attacker),
                VictimPos = PosOf(e.Player),
                Friendly = friendly
            };
            if (friendly) data.TeamDamage.Add(record);
            if (grenadeHit) data.GrenadeDamage.Add(record);
            if (grenadeHit && !friendly) data.Players[record.AttackerKey].UtilityDamage += e.DmgHealth;
        };

        // Enemies flashed (scoreboard): an enemy blinded by the player's flashbang
        demo.Source1GameEvents.PlayerBlind += e =>
        {
            if (current == null || e.Player == null || e.Attacker == null) return;
            if (e.BlindDuration > 0 && ToTeam(e.Player.CSTeamNum) != Team.None)
                data.Blinds.Add(new BlindRecord(demo.CurrentDemoTick.Value, data.Rounds.Count - 1,
                    Register(data, e.Attacker), Register(data, e.Player),
                    ToTeam(e.Player.CSTeamNum) == ToTeam(e.Attacker.CSTeamNum), e.BlindDuration));
            if (ReferenceEquals(e.Attacker, e.Player) || e.BlindDuration <= 0) return;
            var victimTeam = ToTeam(e.Player.CSTeamNum);
            var attackerTeam = ToTeam(e.Attacker.CSTeamNum);
            if (victimTeam == Team.None || attackerTeam == Team.None || victimTeam == attackerTeam) return;
            data.Players[Register(data, e.Attacker)].EnemiesFlashed++;
        };

        // Grenade throws (weapon_fire is reliable in CS2; grenade_thrown is used too if present) and detonations,
        // for dual grenade clips (thrower until just before impact, then the victim)
        void Thrown(CCSPlayerController? p, CCSPlayerPawn? pawn, string weapon)
        {
            if (current == null || p == null) return;
            var w = weapon.StartsWith("weapon_") ? weapon[7..] : weapon;
            if (!GrenadeWeapons.Contains(w)) return;
            var key = Register(data, p);
            var tick = demo.CurrentDemoTick.Value;
            if (data.GrenadeThrows.Any(g => g.ThrowerKey == key && g.Weapon == w && tick - g.Tick < 16)) return; // same throw
            var o = (pawn ?? p.PlayerPawn)?.Origin;
            data.GrenadeThrows.Add(new GrenadeThrow
            {
                Tick = tick,
                RoundIndex = data.Rounds.Count - 1,
                ThrowerKey = key,
                Weapon = w,
                ThrowerPos = o is { } v ? new Vec3(v.X, v.Y, v.Z) : null
            });
        }
        demo.Source1GameEvents.WeaponFire += e => Thrown(e.Player, e.PlayerPawn, e.Weapon);
        demo.Source1GameEvents.GrenadeThrown += e => Thrown(e.Player, e.PlayerPawn, e.Weapon);

        void Detonated(CCSPlayerController? p, string[] weapons, float x, float y, float z)
        {
            if (current == null || p == null) return;
            var key = Register(data, p);
            var tick = demo.CurrentDemoTick.Value;
            var g = data.GrenadeThrows.LastOrDefault(t => t.ThrowerKey == key && weapons.Contains(t.Weapon) &&
                                                         t.DetonateTick == 0 && tick - t.Tick <= 10 * TickRate);
            if (g == null) return;
            g.DetonateTick = tick;
            g.DetonatePos = new Vec3(x, y, z);
        }
        demo.Source1GameEvents.HegrenadeDetonate += e => Detonated(e.Player, ["hegrenade"], e.X, e.Y, e.Z);
        demo.Source1GameEvents.MolotovDetonate += e => Detonated(e.Player, ["molotov", "incgrenade"], e.X, e.Y, e.Z);

        // Plant / defuse attempts, for "plant denied" / "defuse denied" (the player is killed while doing it)
        void BeginAttempt(CCSPlayerController? p, bool defuse, bool kit)
        {
            if (current == null || p == null) return;
            data.BombAttempts.Add(new BombAttempt
            {
                Tick = demo.CurrentDemoTick.Value,
                RoundIndex = data.Rounds.Count - 1,
                IsDefuse = defuse,
                PlayerKey = Register(data, p),
                PlayerTeam = ToTeam(p.CSTeamNum),
                HasKit = kit,
                Pos = PosOf(p)
            });
        }

        void EndAttempt(CCSPlayerController? p, bool defuse, bool completed)
        {
            if (current == null || p == null) return;
            var key = Register(data, p);
            var a = data.BombAttempts.LastOrDefault(x => x.PlayerKey == key && x.IsDefuse == defuse &&
                                                        x.RoundIndex == data.Rounds.Count - 1 && x.EndTick == 0);
            if (a == null) return;
            a.EndTick = demo.CurrentDemoTick.Value;
            a.Completed = completed;
        }

        demo.Source1GameEvents.BombBeginplant += e =>
        {
            if (current != null) current.PlantStartTick = demo.CurrentDemoTick.Value;
            BeginAttempt(e.Player, defuse: false, kit: false);
        };
        demo.Source1GameEvents.BombAbortplant += e => EndAttempt(e.Player, defuse: false, completed: false);
        demo.Source1GameEvents.BombAbortdefuse += e => EndAttempt(e.Player, defuse: true, completed: false);

        demo.Source1GameEvents.BombPlanted += e =>
        {
            if (current == null) return;
            EndAttempt(e.Player, defuse: false, completed: true);
            if (current.BombPlantTick != 0) return;
            current.BombPlantTick = demo.CurrentDemoTick.Value;
            if (e.Player != null) current.PlanterKey = Register(data, e.Player);
            if ((e.PlayerPawn ?? e.Player?.PlayerPawn) is { } pawn)
            {
                var o = pawn.Origin;
                current.BombPos = new Vec3(o.X, o.Y, o.Z);
            }
            UpdateBombFromC4(demo, current, e.C4);
        };

        demo.Source1GameEvents.BombExploded += e =>
        {
            if (current == null) return;
            current.ExplodeTick = demo.CurrentDemoTick.Value;
            UpdateBombFromC4(demo, current, e.C4);
        };

        demo.Source1GameEvents.BombBegindefuse += e =>
        {
            if (current != null) current.DefuseStartTick = demo.CurrentDemoTick.Value;
            BeginAttempt(e.Player, defuse: true, kit: e.Haskit);
        };

        demo.Source1GameEvents.BombDefused += e =>
        {
            if (current == null) return;
            current.DefusedTick = demo.CurrentDemoTick.Value;
            EndAttempt(e.Player, defuse: true, completed: true);
            if (e.Player != null) current.DefuserKey = Register(data, e.Player);
            UpdateBombFromC4(demo, current, e.C4);
        };

        demo.Source1GameEvents.RoundEnd += e =>
        {
            if (current == null) return;
            current.EndTick = demo.CurrentDemoTick.Value;
            current.Winner = ToTeam((CSTeamNumber)e.Winner);
            try
            {
                if (demo.TeamTerrorist?.ClanTeamname is { Length: > 0 } tn) data.TeamNameT = tn;
                if (demo.TeamCounterTerrorist?.ClanTeamname is { Length: > 0 } ctn) data.TeamNameCT = ctn;
            }
            catch
            {
                // team entities may be missing in some demos
            }
            current = null;
        };

        await using var stream = File.OpenRead(path);
        var reader = DemoFileReader.Create(demo, stream);
        await reader.ReadAllAsync(ct);
        space.Finish();

        data.LastTick = demo.CurrentDemoTick.Value;
        foreach (var r in data.Rounds.Where(r => r.EndTick == 0))
            r.EndTick = data.LastTick;

        return data;
    }

    /// <summary>Reads site (0 = A, 1 = B) and position from the planted C4 entity, if it exists yet.</summary>
    private static void UpdateBombFromC4(CsDemoParser demo, RoundInfo round, int c4Index)
    {
        try
        {
            var c4 = demo.GetEntityByIndex<CPlantedC4>(new CEntityIndex((uint)c4Index));
            if (c4 == null) return;
            if (round.BombSite == '\0') round.BombSite = c4.BombSite == 1 ? 'B' : 'A';
            var o = c4.Origin;
            if (o.X != 0 || o.Y != 0 || o.Z != 0) round.BombPos = new Vec3(o.X, o.Y, o.Z);
        }
        catch
        {
            // the entity may not exist yet; the planter's position is used instead
        }
    }

    /// <summary>SteamID64, or "BOT:name" for bots.</summary>
    internal static string KeyOf(CCSPlayerController p) =>
        p.SteamID != 0 ? p.SteamID.ToString() : "BOT:" + p.PlayerName;

    private static string Register(DemoData data, CCSPlayerController p)
    {
        var steamId = p.SteamID;
        var key = KeyOf(p);

        if (!data.Players.TryGetValue(key, out var stats))
        {
            stats = new PlayerStats { Key = key, SteamId = steamId };
            data.Players[key] = stats;
        }

        stats.Name = p.PlayerName;
        var team = ToTeam(p.CSTeamNum);
        if (team != Team.None) stats.Team = team;
        return key;
    }

    private static Team ToTeam(CSTeamNumber t) => t switch
    {
        CSTeamNumber.Terrorist => Team.T,
        CSTeamNumber.CounterTerrorist => Team.CT,
        _ => Team.None
    };

    private static bool IsWarmup(CsDemoParser demo)
    {
        try { return demo.GameRules.WarmupPeriod; }
        catch { return false; }
    }

    private static Vec3? PosOf(CCSPlayerController p)
    {
        if (p.PlayerPawn is not { } pawn) return null;
        var o = pawn.Origin;
        return new Vec3(o.X, o.Y, o.Z);
    }

    private static Vec3? Center(List<Vec3> points)
    {
        if (points.Count == 0) return null;
        return new Vec3(points.Average(v => v.X), points.Average(v => v.Y), points.Average(v => v.Z));
    }

    private static int SafeRoundTime(CsDemoParser demo)
    {
        try
        {
            var t = demo.GameRules.RoundTime;
            return t > 0 ? t : 115;
        }
        catch { return 115; }
    }

    private static int SafeRoundNumber(CsDemoParser demo)
    {
        try { return demo.GameRules.TotalRoundsPlayed + 1; }
        catch { return 0; }
    }
}
