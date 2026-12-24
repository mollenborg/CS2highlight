using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CS2highlight;

public enum Team { None, T, CT }

/// <summary>A player seen in the demo. Key = SteamID64, or "BOT:name" for bots.</summary>
public sealed class PlayerStats
{
    public required string Key { get; init; }
    public string Name { get; set; } = "";
    public ulong SteamId { get; init; }
    public Team Team { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Headshots { get; set; }
    public int Assists { get; set; }
    /// <summary>Enemies blinded by this player's flashbangs (one per blinded enemy per flash).</summary>
    public int EnemiesFlashed { get; set; }
    public int UtilityDamage { get; set; }
}

public sealed class KillRecord
{
    public int Tick { get; init; }
    public int RoundIndex { get; init; }
    public string? AttackerKey { get; init; }
    public Team AttackerTeam { get; init; }
    public required string VictimKey { get; init; }
    public Team VictimTeam { get; init; }
    public string Weapon { get; init; } = "";
    public bool Headshot { get; init; }
    public bool Noscope { get; init; }
    public bool ThroughSmoke { get; init; }
    public bool AttackerBlind { get; init; }
    public bool AttackerInAir { get; init; }
    public int Penetrated { get; init; }

    /// <summary>Attacker's position at the moment of the kill (used to pick a camera).</summary>
    public Vec3? AttackerPos { get; init; }

    /// <summary>Victim's position (used as camera focus for grenade kills).</summary>
    public Vec3? VictimPos { get; init; }

    /// <summary>Attacker's HP at the moment of the kill (-1 = unknown).</summary>
    public int AttackerHealth { get; init; } = -1;

    /// <summary>Number of alive players per team right AFTER this kill.</summary>
    public int AliveT { get; init; }
    public int AliveCT { get; init; }

    public bool IsTeamKill => AttackerTeam != Team.None && AttackerTeam == VictimTeam;
}

/// <summary>A grenade thrown by a player, with the tick it went off (0 = unknown / not tracked).</summary>
public sealed class GrenadeThrow
{
    public int Tick { get; init; }
    public int RoundIndex { get; init; }
    public required string ThrowerKey { get; init; }
    /// <summary>hegrenade, molotov, incgrenade, flashbang, smokegrenade or decoy.</summary>
    public required string Weapon { get; init; }
    public Vec3? ThrowerPos { get; init; }
    public int DetonateTick { get; set; }
    public Vec3? DetonatePos { get; set; }
}

/// <summary>
/// One plant or defuse attempt (bomb_beginplant / bomb_begindefuse until planted, defused, aborted or the player died).
/// Denied = the player was killed by an enemy while doing it.
/// </summary>
public sealed class BombAttempt
{
    public int Tick { get; init; }
    public int RoundIndex { get; init; }
    public bool IsDefuse { get; init; }
    public required string PlayerKey { get; init; }
    public Team PlayerTeam { get; init; }
    public bool HasKit { get; init; }
    public Vec3? Pos { get; init; }
    /// <summary>Planted/defused, aborted or died (0 = still going).</summary>
    public int EndTick { get; set; }
    public bool Completed { get; set; }
    public bool Denied { get; set; }
    public int DeniedTick { get; set; }
    public string? DeniedByKey { get; set; }
    public Vec3? DenierPos { get; set; }
    public string Weapon { get; set; } = "";
}

/// <summary>HP one player took from another (one player_hurt event); used for team damage and grenade damage.</summary>
public sealed class TeamDamageRecord
{
    public int Tick { get; init; }
    public int RoundIndex { get; init; }
    public required string AttackerKey { get; init; }
    public required string VictimKey { get; init; }
    public Team Team { get; init; }
    public string Weapon { get; init; } = "";
    /// <summary>HP taken from the victim by this hit.</summary>
    public int Damage { get; init; }
    /// <summary>Victim's HP after the hit (0 = died).</summary>
    public int HealthAfter { get; init; }
    public Vec3? AttackerPos { get; init; }
    public Vec3? VictimPos { get; init; }
    public bool Friendly { get; init; }
}

/// <summary>A smoke cloud: when it is thick enough to hide someone, and its middle.</summary>
public sealed record SmokeCloud(int StartTick, int EndTick, Vec3 Center)
{
    /// <summary>A line closer to the middle than this is hidden by the smoke.</summary>
    public const float Radius = 144f;
    /// <summary>The middle of the cloud above the spot where the grenade lies.</summary>
    public const float CenterHeight = 60f;
}

/// <summary>A shot, a grenade throw or a knife swing (weapon_fire). Weapon without the "weapon_" prefix.</summary>
public sealed record ShotRecord(int Tick, string PlayerKey, string Weapon);

/// <summary>A player blinded by a flashbang.</summary>
public sealed record BlindRecord(int Tick, int RoundIndex, string AttackerKey, string VictimKey, bool Teammate, float Seconds);

/// <summary>Any loss of HP. AttackerKey is null for falls, the bomb and own weapons.</summary>
public sealed record HitRecord(int Tick, int RoundIndex, string? AttackerKey, string VictimKey, string Weapon, int Damage,
    int HealthAfter, bool Teammate);

public sealed class RoundInfo
{
    public int Number { get; init; }
    public int StartTick { get; init; }
    public int EndTick { get; set; }
    public Team Winner { get; set; }

    /// <summary>Round time in seconds (mp_roundtime), typically 115.</summary>
    public int RoundTimeSeconds { get; set; } = 115;

    /// <summary>Tick when the bomb was planted, 0 = not planted.</summary>
    public int BombPlantTick { get; set; }

    // ---- Bomb (0 / null = did not happen) ----
    public int PlantStartTick { get; set; }
    public string? PlanterKey { get; set; }
    public Vec3? BombPos { get; set; }
    /// <summary>'A', 'B' or '\0' if unknown.</summary>
    public char BombSite { get; set; }
    public int ExplodeTick { get; set; }
    public int DefuseStartTick { get; set; }
    public int DefusedTick { get; set; }
    public string? DefuserKey { get; set; }

    /// <summary>Tick when freeze time started (round_start), 0 = unknown.</summary>
    public int FreezeStartTick { get; set; }

    /// <summary>Center of each team's players at round start (spawn), for the spawn camera.</summary>
    public Vec3? SpawnCenterT { get; set; }
    public Vec3? SpawnCenterCT { get; set; }
    public Dictionary<string, Team> Roster { get; } = new();

    /// <summary>Player's controller entity index in this round (used by spec_player).</summary>
    public Dictionary<string, int> EntityIndex { get; } = new();
}

public sealed class DemoData
{
    public required string FilePath { get; init; }
    public string MapName { get; set; } = "";
    public int LastTick { get; set; }
    public List<RoundInfo> Rounds { get; } = new();
    public List<KillRecord> Kills { get; } = new();
    public List<TeamDamageRecord> TeamDamage { get; } = new();
    /// <summary>All HE/fire hits from a player, on enemies and teammates (kill or not).</summary>
    public List<TeamDamageRecord> GrenadeDamage { get; } = new();
    public List<GrenadeThrow> GrenadeThrows { get; } = new();
    public List<BombAttempt> BombAttempts { get; } = new();
    public Dictionary<string, PlayerStats> Players { get; } = new();

    /// <summary>Where every player was and looked, through the whole demo.</summary>
    public Tracks Tracks { get; } = new();
    public List<SmokeCloud> Smokes { get; } = new();
    public List<ShotRecord> Shots { get; } = new();
    public List<BlindRecord> Blinds { get; } = new();
    public List<HitRecord> Hits { get; } = new();
    /// <summary>When a player left the match; his "death" then is not a real one.</summary>
    public List<(int Tick, string PlayerKey)> Disconnects { get; } = new();

    /// <summary>Clan/team names at the end of the match (empty if the server had none).</summary>
    public string TeamNameT { get; set; } = "";
    public string TeamNameCT { get; set; } = "";

    /// <summary>Open space learned from the demo (+ Maps/space_&lt;map&gt;.bin if present), used for automatic cameras.</summary>
    public SpaceMap Space { get; } = new();

    /// <summary>The space file that was merged in, or "" if none.</summary>
    public string SpaceFile { get; set; } = "";
}

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public sealed class SelectablePlayer : Observable
{
    private bool _isSelected;
    public required PlayerStats Player { get; init; }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public string Display => $"[{Player.Team}] {Player.Name}  ({Player.Kills}/{Player.Deaths})";
}

public enum ViewKind { FirstPerson, Chase, Victim, Camera, Cuts, Bullet }

/// <param name="EntityIndex">Whose eyes / chase camera; 0 = the clip's player (or victim).</param>
/// <param name="Cuts">For <see cref="ViewKind.Cuts"/>: the views inside the clip, in order. The first starts with the clip.</param>
/// <param name="Bullet">For <see cref="ViewKind.Bullet"/>: the flight that is shown instead of the clip.</param>
public sealed record ViewOption(ViewKind Kind, string Label, CameraShot? Shot = null, int EntityIndex = 0,
    IReadOnlyList<ViewCut>? Cuts = null, BulletView? Bullet = null)
{
    public override string ToString() => Label;
}

/// <summary>From this tick the clip is shown with this view.</summary>
public sealed record ViewCut(int Tick, ViewOption View);

public sealed class Highlight : Observable
{
    private bool _isSelected = true;

    public required string PlayerKey { get; init; }
    public required string PlayerName { get; init; }
    public ulong SteamId { get; init; }
    public int EntityIndex { get; init; }
    public int RoundNumber { get; init; }
    public required RoundInfo Round { get; init; }
    public int StartTick { get; set; }
    public int EndTick { get; set; }
    public List<string> Tags { get; } = new();

    /// <summary>Where the player stands at the clip's key moment (first kill).</summary>
    public Vec3? FocusPos { get; set; }

    /// <summary>The other party at that moment (the victim, or the thrower for grenade kills). The camera is shifted toward it.</summary>
    public Vec3? OtherPos { get; set; }

    /// <summary>For bomb explosions/defuses: show from a bomb-site/defuse-site camera of this site.</summary>
    public CameraKind SiteCameraKind { get; set; } = CameraKind.Normal;
    public char Site { get; set; }
    public Vec3? SiteTarget { get; set; }

    /// <summary>HE kills start on "Victim view".</summary>
    public bool PreferVictimView { get; set; }

    /// <summary>Knife kills start on "Chase cam" (third person behind the player).</summary>
    public bool PreferChase { get; set; }

    /// <summary>Clips where the player's own end is the point (fails): when he dies, and by whom (null = own doing).</summary>
    public KeyMoment? OwnDeath { get; set; }

    /// <summary>Whose eyes to see from, and from when, before the key moment (a team flash: the thrower, then the mate).</summary>
    public List<(int Tick, string PlayerKey)> Eyes { get; } = new();

    /// <summary>Dual grenade clip: both parts share a group number (0 = not a dual clip); part 1 = thrower, 2 = victim.</summary>
    public int DualGroup { get; set; }
    public int DualPart { get; set; }
    /// <summary>Part 2 is sorted right after part 1 (its start tick).</summary>
    public int DualSortTick { get; set; }

    /// <summary>Victim of the clip's key kill (used for "Victim view").</summary>
    public int VictimEntityIndex { get; set; }
    public string VictimName { get; set; } = "";

    /// <summary>Positions in the key kill: the victim, and the attacker (used for the "(victim)" camera).</summary>
    public Vec3? VictimPos { get; set; }
    public Vec3? KillerPos { get; set; }

    private ViewOption _selectedView;

    public List<ViewOption> ViewOptions { get; } = new();

    // The ComboBox may push null while it is being recycled; keep the current choice then.
    public ViewOption SelectedView { get => _selectedView; set => Set(ref _selectedView, value ?? _selectedView); }

    public Highlight()
    {
        _selectedView = new ViewOption(ViewKind.FirstPerson, "First-person");
        ViewOptions.Add(_selectedView);
    }

    /// <summary>Rebuilds the dropdown. Call before the clip is shown in the list.</summary>
    /// <param name="cameras">Cameras nearest the player, best first.</param>
    /// <param name="victimCamera">Camera nearest the victim, aimed at the victim; shown as "(victim)".</param>
    /// <param name="autoCameras">Cameras built on the fly for this clip; listed first among the cameras.</param>
    /// <param name="cuts">Several views inside the clip; listed right after first-person.</param>
    /// <param name="selectCuts">Start on <paramref name="cuts"/>.</param>
    /// <param name="selectFirstCamera">Start on the first camera. Callers only ask for this when a camera with a
    /// verified free view exists; otherwise the clip starts on first-person (or chase cam for knife kills).</param>
    public void BuildViewOptions(IReadOnlyList<CameraShot> cameras, CameraShot? victimCamera, bool selectFirstCamera,
        bool selectRandomCamera = false, IReadOnlyList<CameraShot>? autoCameras = null, ViewOption? cuts = null,
        bool selectCuts = false)
    {
        ViewOptions.Clear();
        var firstPerson = new ViewOption(ViewKind.FirstPerson, "First-person");
        ViewOptions.Add(firstPerson);
        if (cuts != null) ViewOptions.Add(cuts);
        var chase = new ViewOption(ViewKind.Chase, "Chase cam");
        ViewOptions.Add(chase);
        if (VictimEntityIndex > 0)
            ViewOptions.Add(new ViewOption(ViewKind.Victim, $"Victim view ({VictimName})"));
        foreach (var a in autoCameras ?? Array.Empty<CameraShot>())
            ViewOptions.Add(new ViewOption(ViewKind.Camera, $"Camera {a.Spot.Name} · {a.Meters:0} m" +
                (a.Share is { } share ? $" · {share * 100:0} % in view" : ""), a));

        // Three cameras: best for the player, the one nearest the victim, then the next for the player
        var playerCams = cameras.Where(c => victimCamera == null || c.Spot != victimCamera.Spot).ToList();
        var maxPlayerCams = victimCamera != null ? 2 : 3;
        for (var i = 0; i < Math.Min(maxPlayerCams, playerCams.Count); i++)
        {
            var c = playerCams[i];
            ViewOptions.Add(new ViewOption(ViewKind.Camera, $"Camera {c.Spot.Name} · {c.Meters:0} m", c));
            if (i == 0 && victimCamera != null) AddVictimCamera(victimCamera);
        }
        if (victimCamera != null && playerCams.Count == 0) AddVictimCamera(victimCamera);

        var cameraOptions = ViewOptions.Where(v => v.Kind == ViewKind.Camera).ToList();
        var victimOption = ViewOptions.FirstOrDefault(v => v.Kind == ViewKind.Victim);

        if (selectCuts && cuts != null)
            SelectedView = cuts;
        else if (selectRandomCamera && cameraOptions.Count > 0)
            SelectedView = cameraOptions[Random.Shared.Next(cameraOptions.Count)];
        else if (PreferVictimView && victimOption != null)
            SelectedView = victimOption;
        else if (PreferChase)
            SelectedView = chase;
        else if (selectFirstCamera && cameraOptions.Count > 0)
            SelectedView = cameraOptions[0];
        else
            SelectedView = firstPerson;
    }

    private void AddVictimCamera(CameraShot c) =>
        ViewOptions.Add(new ViewOption(ViewKind.Camera, $"Camera {c.Spot.Name} · {c.Meters:0} m (victim)", c));

    public List<string> Details { get; } = new();

    /// <summary>Set when the clip overlaps other clips (same footage may appear twice), otherwise empty.</summary>
    public string OverlapNote { get; set; } = "";
    public bool HasOverlap => OverlapNote.Length > 0;

    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    /// <summary>Why the clip's sniper kill has no bullet camera in the dropdown; "" if it has, or if there is no such kill.</summary>
    public string NoBulletWhy { get; set; } = "";
    public bool HasNoBullet => NoBulletWhy.Length > 0;
    public string NoBulletText => $"no bullet camera: {NoBulletWhy}";

    /// <summary>The clip's length in the film with the chosen view. Auto-play starts to record a little into a normal clip.</summary>
    public double FilmSeconds => SelectedView.Bullet is { } b ? b.FilmSeconds : Seconds - Math.Min(AutoPlayTiming.ResumeAfter, Seconds * 0.5);

    public double Seconds => (EndTick - StartTick) / (double)DemoAnalyzer.TickRate;
    public string Title => $"R{RoundNumber}  {PlayerName}  —  {string.Join(" + ", Tags)}";
    public string ClockRange => $"{Clock(StartTick)} → {Clock(EndTick)}";
    public string Subtitle => $"{ClockRange}  ·  {Seconds:0}s  ·  {string.Join(", ", Details)}";

    public const int BombTimerSeconds = 40;

    /// <summary>Round clock as shown in the HUD: countdown, "C4 0:28" after plant, "freeze" before start.</summary>
    public string Clock(int tick)
    {
        if (tick < Round.StartTick) return "freeze";

        if (Round.BombPlantTick > 0 && tick >= Round.BombPlantTick)
        {
            var c4 = BombTimerSeconds - (tick - Round.BombPlantTick) / (double)DemoAnalyzer.TickRate;
            return "C4 " + Format(Math.Max(0, c4));
        }

        var left = Round.RoundTimeSeconds - (tick - Round.StartTick) / (double)DemoAnalyzer.TickRate;
        return Format(Math.Max(0, left));
    }

    private static string Format(double seconds)
    {
        var s = (int)Math.Ceiling(seconds);
        return $"{s / 60}:{s % 60:00}";
    }
}
