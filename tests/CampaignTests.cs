using GmStudio.Campaigns;
using GmStudio.Chat;
using Xunit;

namespace GmStudio.Tests;

public class CampaignTests
{
    private static (Campaign, Session) Setup(params DebriefItem[] items)
    {
        var c = new Campaign { Slug = "t", Name = "Test" };
        c.Threads.Add(new CampaignThread
        {
            Key = "threads/a", Title = "A",
            Facts =
            [
                new() { Id = "f1", Text = "Base", State = FactState.Prepped },
                new() { Id = "f2", Text = "Built on base", State = FactState.Prepped, DependsOn = ["f1"] },
                new() { Id = "f3", Text = "SECRET IDEA" },
                new() { Id = "f4", Text = "OLD PLAN", State = FactState.Retired },
            ],
        });
        c.Threads.Add(new CampaignThread
        {
            Key = "threads/b", Title = "B",
            Facts = [new() { Id = "f1", Text = "Elsewhere", State = FactState.Canon, DependsOn = ["threads/a#f1"] }],
        });
        var s = new Session { Id = "s1", Title = "One", Items = [.. items] };
        c.Sessions.Add(s);
        return (c, s);
    }

    private static DebriefItem Item(string outcome, string? fact = "f1", string? actual = null, bool secret = false) =>
        new() { Id = "i1", Text = "Text", Thread = "threads/a", Fact = fact, Outcome = outcome, Actual = actual, Secret = secret };

    [Fact]
    public void Happened_makes_canon_with_its_session()
    {
        var (c, s) = Setup(Item(Outcome.Happened));
        Codifier.Apply(c, s);
        var f = c.Threads[0].Facts[0];
        Assert.Equal((FactState.Canon, "s1"), (f.State, f.Session));
        Assert.Contains("party", f.KnownBy);
        Assert.Equal("s1", c.Threads[0].LastTouched);
    }

    [Fact]
    public void Secret_canon_is_not_known_by_the_party()
    {
        var (c, s) = Setup(Item(Outcome.Happened, secret: true));
        Codifier.Apply(c, s);
        Assert.DoesNotContain("party", c.Threads[0].Facts[0].KnownBy);
    }

    [Fact]
    public void Changed_retires_the_old_fact_and_flags_dependents_in_every_thread()
    {
        var (c, s) = Setup(Item(Outcome.Changed, actual: "What really happened"));
        var result = Codifier.Apply(c, s);
        var facts = c.Threads[0].Facts;
        Assert.Equal(FactState.Retired, facts[0].State);
        var added = facts.Single(f => f.Replaces == "f1");
        Assert.Equal(("f5", FactState.Canon, "What really happened"), (added.Id, added.State, added.Text));
        Assert.True(facts[1].Review);
        Assert.Equal(["f5"], facts[1].DependsOn);
        Assert.True(c.Threads[1].Facts[0].Review);
        Assert.Equal(["threads/a#f5"], c.Threads[1].Facts[0].DependsOn);
        Assert.Equal(2, result.Flagged.Count);
        Assert.Equal(2, result.Threads.Count);
    }

    [Fact]
    public void Not_yet_shelves_without_making_canon_or_touching_the_thread()
    {
        var (c, s) = Setup(Item(Outcome.NotYet));
        Codifier.Apply(c, s);
        var f = c.Threads[0].Facts[0];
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
        Assert.Equal(5, c.Threads[0].Facts.Count);
    }

    [Fact]
    public void Brief_leaves_out_ideas_and_retired_facts()
    {
        var (c, s) = Setup();
        var brief = Brief.Build(c, s);
        Assert.Contains("Built on base", brief);
        Assert.DoesNotContain("SECRET IDEA", brief);
        Assert.DoesNotContain("OLD PLAN", brief);
    }

    [Fact]
    public void Files_round_trip_and_unknown_keys_in_a_fact_are_reported_not_lost()
    {
        var root = Directory.CreateTempSubdirectory("gmstudio").FullName;
        try
        {
            var threads = Directory.CreateDirectory(Path.Combine(root, "c", "threads")).FullName;
            File.WriteAllText(Path.Combine(threads, "ok.md"),
                "---\r\ntype: thread\r\ntitle: \"Yes: no\"\r\nfacts:\r\n- {id: f1, text: Hi, state: idea}\r\n---\r\nNotes\r\n---\r\nmore\r\n");
            var odd = Path.Combine(threads, "odd.md");
            File.WriteAllText(odd, "---\ntitle: Odd\nfacts:\n- {id: f1, text: Hi, mood: grim}\n---\n");
            using var store = new CampaignStore(root);
            var c = store.Load("c")!;
            Assert.Contains("odd.md", Assert.Single(c.Errors));
            store.Save(c, Assert.Single(c.Threads));
            var again = store.Load("c")!.Threads[0];
            Assert.Equal(("Yes: no", "Notes\n---\nmore\n"), (again.Title, again.Body));
            Assert.Equal(FactState.Idea, again.Facts[0].State);
            Assert.Contains("mood: grim", File.ReadAllText(odd));
            Assert.Null(store.Load(".."));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Proposals_are_split_from_the_reply()
    {
        var (text, items) = Proposals.Split("Noted.\n```propose\n[{\"text\":\"It rained.\",\"thread\":null}]\n```\n");
        Assert.Equal("Noted.", text);
        Assert.Equal("It rained.", Assert.Single(items).Text);
        Assert.Empty(Proposals.Split("Hm.\n```propose\nnot json\n```").Items);
    }
}
