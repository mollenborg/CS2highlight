namespace CS2highlight.Tests;

public static class FailTests
{
    private const int T = Stage.T;

    private static List<Highlight> Find(Stage stage, HighlightOptions? o = null) =>
        HighlightFinder.Find(stage.Data, ["s"], o ?? new HighlightOptions()).Where(h => h.OwnDeath != null || h.Tags.Any(t => t.StartsWith("falls"))).ToList();

    private static string Tags(Stage stage) => string.Join(" | ", Find(stage).SelectMany(h => h.Tags));

    private static BlindRecord Blind(int tick, string by, string who, bool mate, float seconds) => new(tick, 0, by, who, mate, seconds);

    public static void HisOwnMolotov()
    {
        Test.Equal("killed by his own molotov 😂", Tags(new Stage().Kill(T, null, "s", "inferno")));
        Test.Equal("killed by the bomb 💀", Tags(new Stage().Kill(T, null, "s", "planted_c4")));
        var left = new Stage().Kill(T, null, "s", "world");
        Test.Equal("falls to his death 😂", Tags(left));
        left.Data.Disconnects.Add((T + 3, "s"));
        Test.Equal("", Tags(left), "leaving the match is not a fail");
    }

    public static void AnOrdinaryDeathIsNotAFail() => Test.Equal("", Tags(new Stage().Kill(T, "v", "s")));

    public static void Knifed() => Test.Equal("KNIFED by V 😬", Tags(new Stage().Kill(T, "v", "s", "knife")));

    public static void FailedKnife()
    {
        // v stands 400 units away: too far. w stands close.
        Test.Equal("", Tags(new Stage().Shots("s", "knife", T - 100).Kill(T, "v", "s")));
        Stage Close() => new Stage().Player("w", Team.CT, _ => new Vec3(100, 0, 0), 180, 3);
        Test.Equal("failed knife on W 😂", Tags(Close().Shots("s", "knife", T - 100).Kill(T, "v", "s")));
        Test.Equal("", Tags(Close().Shots("s", "knife", T - 400).Kill(T, "v", "s")), "more than five seconds before");
        Test.Equal("", Tags(Close().Shots("s", "knife", T - 100).Kill(T - 90, "s", "w", "knife").Kill(T, "v", "s")), "he got the kill");
    }

    public static void FlashesHimself()
    {
        var s = new Stage().Kill(T, "v", "s");
        s.Data.Blinds.Add(Blind(T - 100, "s", "s", true, 2));
        Test.Equal("flashes himself and dies 😂", Tags(s));
        var late = new Stage().Kill(T, "v", "s");
        late.Data.Blinds.Add(Blind(T - 300, "s", "s", true, 2));
        Test.Equal("", Tags(late), "he could see again");
    }

    private static Stage TeamFlash(int damage = 0)
    {
        var s = new Stage().Player("m", Team.T, _ => new Vec3(0, 40, 0), 0, 3);
        s.Data.Blinds.Add(Blind(T - 200, "s", "m", true, 2.5f));
        if (damage == 0) s.Kill(T, "v", "m");
        else s.Data.Hits.Add(new HitRecord(T, 0, "v", "m", "ak47", damage, 100 - damage, false));
        return s;
    }

    public static void FlashesATeammate()
    {
        Test.Equal("TEAM FLASH on M 💀 😬", Tags(TeamFlash()));
        Test.Equal("TEAM FLASH on M 😬", Tags(TeamFlash(20)));
        Test.Equal("", Tags(TeamFlash(19)), "less than 20 HP");
    }

    public static void ATeamFlashIsToldInThreeViews()
    {
        var s = TeamFlash();
        var h = Find(s).Single();
        var plan = new CutPlanner(s.Data, new ClipCameras(s.Data)).Plan(h, 0.3f)!;
        Test.Equal($"{h.StartTick} eyes, {T - 232} M's eyes, {T - 64} side", Stage.Describe(plan, 0));
        Test.Equal(3, plan.Cuts![1].View.EntityIndex, "the mate's entity");
    }

    public static void EachKindCanBeTurnedOff()
    {
        var off = new HighlightOptions
        {
            FailOwnDeath = false, FailTeamFlash = false, FailSelfFlash = false, FailKnife = false, FailKnifed = false
        };
        Test.Equal(0, Find(TeamFlash(), off).Count);
        Test.Equal(0, Find(new Stage().Kill(T, "v", "s", "knife"), off).Count);
    }

    public static void AFallCountsOnlyWhenAsked()
    {
        var s = new Stage();
        s.Data.Hits.Add(new HitRecord(T, 0, null, "s", "", 25, 75, false));
        Test.Equal(0, Find(s).Count);
        Test.Equal("falls and loses 25 HP", Find(s, new HighlightOptions { FailFall = true }).Single().Tags[0]);
    }
}
