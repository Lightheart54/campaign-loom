using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.Debriefing;
using Xunit;

namespace CampaignLoom.Tests.Modules.Sessions;

public class DebriefTests
{
    private static (Campaign, Session) Setup(params DebriefItem[] items)
    {
        var c = new Campaign { Slug = "t", Name = "Test" };
        c.Threads.Add(new CampaignThread
        {
            Key = "threads/a", Title = "A",
            Entries =
            [
                new() { Id = "f1", Text = "Base", State = FactState.Prepped },
                new() { Id = "f2", Text = "Built on base", State = FactState.Prepped, DependsOn = ["f1"] },
                new() { Id = "f3", Text = "SECRET IDEA", State = FactState.Idea },
                new() { Id = "f4", Text = "OLD PLAN", State = FactState.Retired },
            ],
        });
        c.Threads.Add(new CampaignThread
        {
            Key = "threads/b", Title = "B",
            Entries = [new() { Id = "b1", Text = "Elsewhere", State = FactState.Canon, DependsOn = ["f1"] }],
        });
        var s = new Session { Id = "s1", Title = "One", Items = [.. items] };
        c.Sessions.Add(s);
        return (c, s);
    }

    private static DebriefItem Item(string outcome, string? fact = "f1", string? actual = null, bool secret = false) =>
        new() { Id = "i1", Text = "Text", Thread = "threads/a", Entry = fact, Outcome = outcome, Actual = actual, Secret = secret };

    [Fact]
    public void Happened_makes_canon_with_its_session()
    {
        var (c, s) = Setup(Item(Outcome.Happened));
        Codifier.Apply(c, s);
        var f = c.Threads[0].Entries[0];
        Assert.Equal((FactState.Canon, "s1"), (f.State, f.Session));
        Assert.Contains("party", f.KnownBy);
        Assert.Equal("s1", c.Threads[0].LastTouched);
    }

    [Fact]
    public void Secret_canon_is_not_known_by_the_party()
    {
        var (c, s) = Setup(Item(Outcome.Happened, secret: true));
        Codifier.Apply(c, s);
        Assert.DoesNotContain("party", c.Threads[0].Entries[0].KnownBy);
    }

    [Fact]
    public void Changed_retires_the_old_fact_and_flags_dependents_in_every_thread()
    {
        var (c, s) = Setup(Item(Outcome.Changed, actual: "What really happened"));
        var result = Codifier.Apply(c, s);
        var facts = c.Threads[0].Entries;
        Assert.Equal(FactState.Retired, facts[0].State);
        var added = facts.Single(f => f.Replaces == "f1");
        Assert.Equal((FactState.Canon, "What really happened"), (added.State, added.Text));
        Assert.True(facts[1].Review);
        Assert.Equal([added.Id], facts[1].DependsOn);
        Assert.True(c.Threads[1].Entries[0].Review);
        Assert.Equal([added.Id], c.Threads[1].Entries[0].DependsOn);
        Assert.Equal(2, result.Flagged.Count);
        Assert.Equal(2, result.Threads.Count);
    }

    [Fact]
    public void Not_yet_shelves_without_making_canon_or_touching_the_thread()
    {
        var (c, s) = Setup(Item(Outcome.NotYet));
        Codifier.Apply(c, s);
        var f = c.Threads[0].Entries[0];
        Assert.Equal(FactState.Prepped, f.State);
        Assert.True(f.Shelved);
        Assert.Null(c.Threads[0].LastTouched);
    }

    [Fact]
    public void Undecided_unfinished_or_homeless_items_are_left_alone()
    {
        var homeless = Item(Outcome.Happened);
        homeless.Thread = null;
        var (c, s) = Setup(Item(Outcome.Pending), Item(Outcome.Changed), homeless);
        Assert.Equal(0, Codifier.Apply(c, s).Applied);
        Assert.All(s.Items, i => Assert.False(i.Codified));
    }

    [Fact]
    public void Codifying_twice_changes_nothing_the_second_time()
    {
        var (c, s) = Setup(Item(Outcome.Happened, fact: null));
        Assert.Equal(1, Codifier.Apply(c, s).Applied);
        Assert.Equal(0, Codifier.Apply(c, s).Applied);
        Assert.Equal(5, c.Threads[0].Entries.Count);
    }

    [Fact]
    public void Brief_leaves_out_ideas_and_retired_facts()
    {
        var (c, s) = Setup();
        var brief = SessionBrief.Debrief(c, s);
        Assert.Contains("Built on base", brief);
        Assert.DoesNotContain("SECRET IDEA", brief);
        Assert.DoesNotContain("OLD PLAN", brief);
    }
}
