namespace CS2highlight;

// Translated from Demo Dojo (klip/kamera/skudplan.py, klip/kamera/__init__.py, klip/kamera/kvajer.py and
// konfig/standard.json), MIT License, Copyright (c) 2026 Demo Dojo. See THIRD-PARTY-NOTICES.txt.

public static class AutoPlayTiming
{
    /// <summary>Auto-play resumes the recording this many seconds into each clip (the auto-play window's default).</summary>
    public const double ResumeAfter = 1.7;
}

/// <summary>When a clip may change view. Seconds.</summary>
public static class CutRules
{
    /// <summary>A view stays at least this long.</summary>
    public const double Hold = 2.0;
    /// <summary>The first view may be a little shorter: it only shows where the player is.</summary>
    public const double IntroHold = 1.5;
    /// <summary>Kills closer together than this are shown in one view.</summary>
    public const double Burst = 2.5;
    /// <summary>The cut comes this long before the kill, and never less than <see cref="LeastBefore"/>.</summary>
    public const double RunUp = 1.5, LeastBefore = 1.0;
    public const double AfterKill = 0.6;
    /// <summary>Never inside a spray: before it starts or after it ends, but at most <see cref="MostBefore"/> before the kill.</summary>
    public const double SprayGap = 1.0, BeforeSpray = 0.4, AfterSpray = 0.2, MostBefore = 4.0;
    public const int MostViews = 5;
    public const double SecondsPerView = 3;
    /// <summary>In a clutch the clip opens with an overview, for at most this long.</summary>
    public const double ClutchOverview = 2.5;
}

/// <summary>Which views a clip gets, and when it changes between them.</summary>
public sealed class CutPlanner(DemoData data, ClipCameras cameras)
{
    private const int Rate = DemoAnalyzer.TickRate;

    private enum Act { Shot, Unseen, Noscope, Knife, Grenade, OwnDeath }

    private sealed record Event(int Tick, string Subject, string? Other, Act Act)
    {
        public KeyMoment Moment => new(Tick, Subject, Other);
        public bool Gun => Act is Act.Shot or Act.Unseen or Act.Noscope;
    }

    private static int Ticks(double seconds) => (int)Math.Round(seconds * Rate);

    /// <summary>The kills of the clip's player in the clip (or his own death, for a fail).</summary>
    private List<Event> EventsIn(Highlight h)
    {
        if (h.OwnDeath is { } d) return [new Event(d.Tick, d.Subject, d.Other, Act.OwnDeath)];
        return data.Kills
            .Where(k => k.AttackerKey == h.PlayerKey && k.Tick >= h.StartTick && k.Tick <= h.EndTick)
            .Select(k => new Event(k.Tick, h.PlayerKey, k.VictimKey, ActOf(k)))
            .OrderBy(e => e.Tick).ToList();
    }

    private static Act ActOf(KillRecord k)
    {
        var w = k.Weapon.ToLowerInvariant();
        if (w.Contains("knife") || w.Contains("bayonet")) return Act.Knife;
        if (w is "hegrenade" or "inferno" or "molotov" or "incgrenade" or "flashbang" or "smokegrenade" or "decoy") return Act.Grenade;
        if (k.Penetrated > 0 || k.ThroughSmoke) return Act.Unseen;
        return k.Noscope ? Act.Noscope : Act.Shot;
    }

    /// <summary>The key moments a single camera for the whole clip must show (a kill through a wall cannot be seen from outside).</summary>
    public IReadOnlyList<KeyMoment> KeyMoments(Highlight h)
    {
        var all = EventsIn(h).Where(e => e.Act != Act.Grenade).ToList();
        var seen = all.Where(e => e.Act != Act.Unseen).ToList();
        return (seen.Count > 0 ? seen : all).Select(e => e.Moment).ToList();
    }

    // ---------------- One camera for the whole clip (the dropdown) ----------------

    /// <summary>
    /// Auto cameras for the dropdown: from the side, over the shoulder and from behind. A camera that shows the player
    /// through the whole clip comes first; otherwise one that shows the first key moment.
    /// </summary>
    /// <returns>The cameras, and whether the first one passed the check for the whole clip.</returns>
    public (List<CameraShot> Shots, bool WholeClip) Dropdown(Highlight h, float shift)
    {
        var keys = KeyMoments(h);
        if (keys.Count == 0) return ([], false);
        // From when the clip is recorded, or a second before the first kill if that is earlier
        var from = Math.Max(h.StartTick, Math.Min(VisibleFrom(h), keys[0].Tick - Ticks(CutRules.LeastBefore)));
        var to = h.EndTick;
        var whole = new List<CameraShot>();
        var partly = new List<CameraShot>();
        foreach (var angle in new[] { CameraAngle.Side, CameraAngle.Shoulder, CameraAngle.Behind })
        {
            if (cameras.Find(angle, from, to, keys, shift) is { } c)
            {
                whole.Add(Shot(c, keys[0]));
                continue;
            }
            var k = keys[0];
            var near = cameras.Find(angle, Math.Max(from, k.Tick - Ticks(CutRules.LeastBefore)),
                Math.Min(to, k.Tick + Ticks(CutRules.AfterKill)), [k], shift, wholeClip: false);
            if (near != null) partly.Add(Shot(near with { Share = 0 }, k));
        }
        if (whole.Count + partly.Count == 0)
        {
            var k = keys[0];
            if (cameras.Find(CameraAngle.PlayerOnly, Math.Max(from, k.Tick - Ticks(CutRules.LeastBefore)),
                    Math.Min(to, k.Tick + Ticks(CutRules.AfterKill)), [k], shift, wholeClip: false) is { } c)
                partly.Add(Shot(c with { Share = 0 }, k));
        }
        return ([..whole, ..partly], whole.Count > 0);
    }

    private CameraShot Shot(PlacedCamera c, KeyMoment key)
    {
        var name = c.Angle switch
        {
            CameraAngle.Side => "auto side",
            CameraAngle.Shoulder => "auto shoulder",
            CameraAngle.Overview => "auto overview",
            CameraAngle.Behind => "auto behind",
            _ => "auto killer"
        };
        var feet = data.Tracks.At(key.Subject, key.Tick)?.Feet ?? c.Position;
        return new CameraShot(new CameraSpot(name, c.Position.X, c.Position.Y, c.Position.Z), c.Pitch, c.Yaw,
            (feet - c.Position).Length, c.Share > 0 ? c.Share : null);
    }

    /// <summary>Auto-play resumes the recording this long into a clip; views must not be used up before that.</summary>
    private static int VisibleFrom(Highlight h) =>
        h.StartTick + Math.Min(Ticks(AutoPlayTiming.ResumeAfter), (h.EndTick - h.StartTick) / 2);

    // ---------------- Several views ----------------

    /// <summary>
    /// The views for a clip with cuts, or null when it is best shown in one view. Clips with only grenade kills keep their
    /// victim view, and clips with only knife kills their chase cam.
    /// </summary>
    public ViewOption? Plan(Highlight h, float shift)
    {
        var events = EventsIn(h);
        if (events.Count == 0 || events.All(e => e.Act is Act.Grenade or Act.Knife) || h.EntityIndex <= 0) return null;
        var cuts = h.OwnDeath != null ? PlanFail(h, events[0], shift) : PlanKills(h, events, shift);
        if (cuts.Count < 2) return null;
        return new ViewOption(ViewKind.Cuts, "Auto cuts: " + string.Join(" → ", cuts.Select(c => Short(c.View))), Cuts: cuts);
    }

    private static string Short(ViewOption v) => v switch
    {
        { Kind: ViewKind.Camera, Shot: { } s } => s.Spot.Name.Replace("auto ", ""),
        { Kind: ViewKind.FirstPerson, EntityIndex: 0 } => "first-person",
        _ => v.Label.ToLowerInvariant()
    };

    private sealed record Part(int From, int To, List<Event> Events)
    {
        public bool Intro => Events.Count == 0;
    }

    private List<ViewCut> PlanKills(Highlight h, List<Event> events, float shift)
    {
        var clutch = h.Tags.Any(t => t.Contains("clutch"));
        var parts = Split(h, events, clutch);

        // From the last view to the first: what follows decides whether the player's own eyes are the change of view
        var cuts = new List<ViewCut>();
        PlacedCamera? next = null;
        var outsideNext = false;
        for (var i = parts.Count - 1; i >= 0; i--)
        {
            var part = parts[i];
            var (view, camera) = part.Intro
                ? IntroView(part, events[0], outsideNext, clutch, next, shift)
                : KillView(part, outsideNext, next, shift);
            cuts.Insert(0, new ViewCut(i == 0 ? h.StartTick : part.From, view));
            next = camera;
            outsideNext = camera != null;
        }
        return Join(cuts);
    }

    /// <summary>One part per burst of kills, and one before the first if there is time.</summary>
    private List<Part> Split(Highlight h, List<Event> events, bool clutch)
    {
        var (start, end) = (h.StartTick, h.EndTick);
        var visible = VisibleFrom(h);
        var most = Math.Clamp(1 + (int)((end - visible) / (CutRules.SecondsPerView * Rate)), 1, CutRules.MostViews);
        var sprays = Sprays(h.PlayerKey, events);

        var groups = new List<List<Event>>();
        foreach (var e in events)
        {
            if (groups.Count > 0 && e.Tick - groups[^1][^1].Tick <= Ticks(CutRules.Burst)) groups[^1].Add(e);
            else groups.Add([e]);
        }
        while (groups.Count > most)
        {
            // Too many: the two that lie closest are shown together
            var i = Enumerable.Range(0, groups.Count - 1).MinBy(n => groups[n + 1][0].Tick - groups[n][^1].Tick);
            groups[i].AddRange(groups[i + 1]);
            groups.RemoveAt(i + 1);
        }

        var parts = new List<Part>();
        var from = start;
        var current = new List<Event>();
        for (var i = 0; i < groups.Count; i++)
        {
            current.AddRange(groups[i]);
            if (i + 1 == groups.Count) break;
            var kill = groups[i + 1][0];
            if (CutBefore(kill, kill.Tick - Ticks(CutRules.RunUp), sprays) is { } cut &&
                cut - Math.Max(from, visible) >= Ticks(CutRules.Hold) && cut - current[^1].Tick >= Ticks(CutRules.AfterKill))
            {
                parts.Add(new Part(from, cut, current));
                (from, current) = (cut, []);
            }
        }
        parts.Add(new Part(from, end, current));

        var first = parts[0];
        if (parts.Count < most)
        {
            var wanted = first.Events[0].Tick - Ticks(CutRules.RunUp);
            if (clutch) wanted = Math.Min(wanted, visible + Ticks(CutRules.ClutchOverview));
            if (CutBefore(first.Events[0], wanted, sprays) is { } cut && cut - visible >= Ticks(CutRules.IntroHold))
            {
                parts[0] = first with { From = cut };
                parts.Insert(0, new Part(start, cut, []));
            }
        }
        return parts;
    }

    /// <summary>The player's shots, those less than a second apart as one spray (first and last tick).</summary>
    private List<(int From, int To)> Sprays(string player, List<Event> events)
    {
        var ticks = data.Shots
            .Where(s => s.PlayerKey == player && !IsGrenade(s.Weapon) && !IsKnife(s.Weapon) && s.Weapon != "c4")
            .Select(s => s.Tick).Concat(events.Where(e => e.Gun).Select(e => e.Tick)).Order();
        var sprays = new List<(int From, int To)>();
        foreach (var t in ticks)
        {
            if (sprays.Count > 0 && t - sprays[^1].To <= Ticks(CutRules.SprayGap)) sprays[^1] = (sprays[^1].From, t);
            else sprays.Add((t, t));
        }
        return sprays;
    }

    /// <summary>
    /// When to cut to the view that shows a kill: not inside a spray or just before it (then nobody sees what is shot
    /// at), and never less than a second before the kill. Null = do not cut.
    /// </summary>
    private static int? CutBefore(Event kill, int wanted, List<(int From, int To)> sprays)
    {
        if (!kill.Gun) return wanted;
        var latest = Math.Max(wanted, kill.Tick - Ticks(CutRules.LeastBefore));
        var earliest = Math.Min(wanted, kill.Tick - Ticks(CutRules.MostBefore));
        return Move(wanted, latest, earliest, sprays, Ticks(CutRules.BeforeSpray), Ticks(CutRules.AfterSpray));
    }

    /// <summary>Moves a cut out of a spray: to just after it if that is early enough, else to just before it.</summary>
    public static int? Move(int wanted, int latest, int earliest, IEnumerable<(int From, int To)> sprays, int before, int after)
    {
        foreach (var (a, b) in sprays)
            if (a - before < wanted && wanted < b + after)
            {
                var moved = b + after <= latest ? b + after : a - before;
                return moved >= earliest ? moved : null;
            }
        return wanted;
    }

    // ---------------- Which view? ----------------

    private static readonly ViewOption OwnEyes = new(ViewKind.FirstPerson, "First-person");
    private static readonly ViewOption ChaseCam = new(ViewKind.Chase, "Chase cam");

    private (ViewOption, PlacedCamera?) KillView(Part part, bool outsideNext, PlacedCamera? next, float shift)
    {
        var acts = part.Events.Select(e => e.Act).Distinct().ToList();
        if (acts is [Act.Knife]) return (ChaseCam, null);
        if (acts.All(a => a is Act.Unseen or Act.Noscope)) return (OwnEyes, null);

        var player = part.Events[0].Subject;
        var ownWorks = !cameras.Sight.InSmoke(player, part.From, part.To, 0.4f);
        if (outsideNext && ownWorks) return (OwnEyes, null);      // the player's own eyes between two outside views

        var keys = part.Events.Where(e => e.Act is not (Act.Unseen or Act.Grenade)).Select(e => e.Moment).ToList();
        return Outside([CameraAngle.Side, CameraAngle.Shoulder, CameraAngle.Behind], part, keys, next, shift) ?? (OwnEyes, null);
    }

    private (ViewOption, PlacedCamera?) IntroView(Part part, Event first, bool outsideNext, bool clutch, PlacedCamera? next,
        float shift)
    {
        var from = Math.Min(part.From + Ticks(AutoPlayTiming.ResumeAfter), part.To - 1);
        var keys = new[] { new KeyMoment(from, first.Subject, null), new KeyMoment(part.To, first.Subject, null) };
        var shown = part with { From = from };
        if (clutch && Outside([CameraAngle.Overview], shown, keys, next, shift) is { } overview) return overview;
        if (outsideNext) return (OwnEyes, null);
        return Outside([CameraAngle.PlayerOnly], shown, keys, next, shift) ?? (ChaseCam, null);
    }

    private (ViewOption, PlacedCamera?)? Outside(CameraAngle[] angles, Part part, IReadOnlyList<KeyMoment> keys, PlacedCamera? next,
        float shift)
    {
        if (keys.Count == 0) return null;
        foreach (var angle in angles)
            if (cameras.Find(angle, part.From, part.To, keys, shift, next) is { } c)
                return (new ViewOption(ViewKind.Camera, $"Camera {Shot(c, keys[0]).Spot.Name}", Shot(c, keys[0])), c);
        return null;
    }

    // ---------------- Fails: the player's own end ----------------

    /// <summary>
    /// The eyes given by the clip (default: the player's own) up to a second before he dies, then from outside, because
    /// CS2 moves the camera away from a dead player. If no camera sees it, the enemy's eyes; else the view stays.
    /// </summary>
    private List<ViewCut> PlanFail(Highlight h, Event death, float shift)
    {
        var cuts = h.Eyes.Count > 0
            ? h.Eyes.Select(e => new ViewCut(e.Tick, EyesOf(h, e.PlayerKey))).ToList()
            : [new ViewCut(h.StartTick, OwnEyes)];

        var sprays = death.Other is { } enemy ? Sprays(enemy, []) : [];
        var wanted = death.Tick - Ticks(CutRules.LeastBefore);
        var cut = Move(wanted, wanted, death.Tick - Ticks(CutRules.MostBefore), sprays, Ticks(CutRules.BeforeSpray), 0) ?? wanted;
        if (cut - Math.Max(cuts[^1].Tick, VisibleFrom(h)) < Ticks(1)) return Join(cuts);

        var part = new Part(cut, h.EndTick, [death]);
        var angles = death.Other != null
            ? new[] { CameraAngle.Side, CameraAngle.Behind, CameraAngle.PlayerOnly }
            : [CameraAngle.PlayerOnly];
        if (Outside(angles, part, [death.Moment], null, shift) is { } outside) cuts.Add(new ViewCut(cut, outside.Item1));
        else if (death.Other is { } other && h.Round.EntityIndex.GetValueOrDefault(other) > 0)
            cuts.Add(new ViewCut(cut, EyesOf(h, other)));
        return Join(cuts);
    }

    private ViewOption EyesOf(Highlight h, string player)
    {
        if (player == h.PlayerKey) return OwnEyes;
        var name = data.Players.TryGetValue(player, out var p) ? p.Name : "?";
        return new ViewOption(ViewKind.FirstPerson, $"{name}'s eyes", EntityIndex: h.Round.EntityIndex.GetValueOrDefault(player));
    }

    /// <summary>Two equal views in a row are one.</summary>
    private static List<ViewCut> Join(List<ViewCut> cuts)
    {
        var result = new List<ViewCut>();
        foreach (var c in cuts)
            if (result.Count == 0 || result[^1].View != c.View) result.Add(c);
        return result;
    }

    internal static bool IsGrenade(string weapon) =>
        weapon is "hegrenade" or "molotov" or "incgrenade" or "flashbang" or "smokegrenade" or "decoy";

    internal static bool IsKnife(string weapon) => weapon.Contains("knife") || weapon.Contains("bayonet");
}
