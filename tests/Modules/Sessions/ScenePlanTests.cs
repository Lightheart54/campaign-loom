using Xunit;
using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.AtTheTable;

namespace CampaignLoom.Tests.Modules.Sessions;

public class ScenePlanTests
{
    private static Session With(params string[] titles) => new() { Step = "prep", Scenes = titles.Select(t => new Scene { Title = t }).ToList() };

    private static string Shown(Session s)
    {
        var plan = ScenePlan.Of(s);
        return string.Join(" > ", plan.Steps.Select(x => string.Join(x.Together ? "&" : "|", x.Scenes.Select(y => y.Title)))) + (plan.AnyTime.Count > 0 ? $" ~ {string.Join(",", plan.AnyTime.Select(x => x.Title))}" : "");
    }

    private static string Do(Session s, string scene, Action<ScenePlan, Scene> change)
    {
        var plan = ScenePlan.Of(s);
        change(plan, ScenePlan.Find(s, scene)!);
        plan.SaveTo(s);
        return Shown(s);
    }

    [Fact]
    public void Scenes_from_before_are_one_after_another_and_write_nothing_new()
    {
        var s = With("A", "B", "C");
        Assert.Equal("A > B > C", Shown(s));
        Assert.Equal("C > A > B", Do(s, "C", (p, x) => p.PutBetween(x, 0)));
        Assert.Empty(s.SceneGroups);
        Assert.Empty(s.AnyTime);
    }

    [Theory]
    [InlineData("A", 0, "A > B > C"), InlineData("A", 1, "A > B > C"), InlineData("A", 2, "B > A > C"), InlineData("A", 3, "B > C > A"), InlineData("C", 1, "A > C > B")]
    public void A_scene_lands_where_it_was_dropped(string scene, int at, string expected) => Assert.Equal(expected, Do(With("A", "B", "C"), scene, (p, x) => p.PutBetween(x, at)));

    [Fact]
    public void Scenes_can_share_a_step_and_leave_it()
    {
        var s = With("A", "B", "C");
        Assert.Equal("B|A > C", Do(s, "A", (p, x) => p.PutWith(x, 1)));
        Assert.Equal("B&A > C", Do(s, "A", (p, x) => p.Steps[0].Together = true));
        Assert.Equal("B&A > C", Do(s, "C", (p, x) => p.Shift(x, 1)));
        Assert.Equal("C > B&A", Do(s, "C", (p, x) => p.Shift(x, -1)));
        Assert.Equal("C > B > A", Do(s, "A", (p, x) => p.Shift(x, 1)));
        Assert.Empty(s.SceneGroups);
        Assert.Equal("B > A ~ C", Do(s, "C", (p, x) => p.PutAnyTime(x)));
        Assert.Equal("C > B > A", Do(s, "C", (p, x) => p.Shift(x, -1)));
        Assert.Equal("C > B > A", Do(s, "C", (p, x) => p.PutWith(x, 0)));
        Assert.Equal("B > A", Do(s, "C", (p, x) => p.Remove(x)));
    }

    [Fact]
    public void Two_scenes_with_the_same_title_keep_their_own_places()
    {
        var s = With("Camp", "Road", "Camp");
        s.Scenes[2].ReadAloud = "second";
        Assert.Equal("Camp > Road|Camp", Do(s, "Camp (2)", (p, x) => p.PutWith(x, 1)));
        Assert.Equal("second", ScenePlan.Of(s).Steps[1].Scenes[1].ReadAloud);
    }

    [Fact]
    public void The_plan_survives_an_older_app_changing_the_list()
    {
        var s = With("A", "B", "C");
        Do(s, "B", (p, x) => p.PutWith(x, 0));
        s.Scenes.Reverse();
        s.Scenes.Add(new() { Title = "D" });
        Assert.Equal("C > B|A > D", Shown(s));
    }

    [Fact]
    public void The_scene_being_played_stays_the_same_when_the_plan_changes()
    {
        var s = With("A", "B", "C");
        (s.Step, s.SceneAt) = ("run", 1);
        Do(s, "C", (p, x) => p.PutBetween(x, 0));
        Assert.Equal("B", Table.Current(s)!.Title);

        var fresh = With("A", "B");
        Do(fresh, "B", (p, x) => p.PutBetween(x, 0));
        Assert.Equal("B", Table.Current(fresh)!.Title);
    }

    [Fact]
    public void The_table_goes_from_step_to_step_and_back_from_a_scene_without_a_place()
    {
        var s = With("A", "B", "C", "Bell");
        Do(s, "B", (p, x) => p.PutWith(x, 0));
        Do(s, "Bell", (p, x) => p.PutAnyTime(x));
        Assert.Equal("C", Table.Next(s, 1)!.Title);
        Assert.Null(Table.Next(s, -1));
        s.SceneAt = 3;
        Assert.Equal("A", Table.Next(s, -1, 0)!.Title);
        Assert.Equal("C", Table.Next(s, 1, 0)!.Title);
        Assert.Equal("A", Table.Next(s, -1)!.Title);
        Assert.Equal("A", Table.Next(s, 1)!.Title);
    }
}
