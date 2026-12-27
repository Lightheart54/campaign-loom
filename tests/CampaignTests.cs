using FractalStories.Campaigns;
using FractalStories.Chat;
using Xunit;

namespace FractalStories.Tests;

public class CampaignTests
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
        var brief = Brief.Build(c, s);
        Assert.Contains("Built on base", brief);
        Assert.DoesNotContain("SECRET IDEA", brief);
        Assert.DoesNotContain("OLD PLAN", brief);
    }

    [Fact]
    public void Files_round_trip_and_facts_in_the_old_format_are_reported_not_hidden()
    {
        var root = Directory.CreateTempSubdirectory("fractal-stories").FullName;
        try
        {
            var threads = Directory.CreateDirectory(Path.Combine(root, "c", "threads")).FullName;
            File.WriteAllText(Path.Combine(threads, "ok.md"),
                "---\r\ntype: thread\r\ntitle: \"Yes: no\"\r\n---\r\nNotes\r\n---\r\nmore\r\n");
            var odd = Path.Combine(threads, "odd.md");
            File.WriteAllText(odd, "---\ntitle: Odd\nfacts:\n- {id: f1, text: Hi, state: canon}\n---\n");
            using var store = new CampaignStore(root);
            var c = store.Load("c")!;
            Assert.Contains("odd.md", Assert.Single(c.Errors));
            store.Save(c, Assert.Single(c.Threads));
            var again = store.Load("c")!.Threads[0];
            Assert.Equal(("Yes: no", "Notes\n---\nmore\n"), (again.Title, again.Body));
            Assert.Contains("text: Hi", File.ReadAllText(odd));
            Assert.Null(store.Load(".."));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Entries_have_their_own_files_and_only_changed_ones_are_written()
    {
        var root = Directory.CreateTempSubdirectory("fractal-stories").FullName;
        try
        {
            string PathOf(string key) => Path.Combine(root, "c", key + ".md");
            foreach (var kind in new[] { "threads", "entries" }) Directory.CreateDirectory(Path.Combine(root, "c", kind));
            File.WriteAllText(PathOf("threads/a"), "---\ntitle: A\n---\n");
            const string secret = "---\ntype: entry\non: [threads/a, sessions/s1]\nstate: canon\nsession: s1\nmood: grim   # mine\n---\nOne.\n\n- Two\n";
            File.WriteAllText(PathOf("entries/secret"), secret);
            File.WriteAllText(PathOf("entries/note"), "---\ntype: entry\non: [threads/a]\n---\nJUST A NOTE\n");
            File.WriteAllText(PathOf("entries/lost"), "---\ntype: entry\non: [threads/gone]\nstate: canon\n---\nLost\n");
            var today = $"entries/{DateTime.Now:yyyy-MM-dd}-new-idea";
            File.WriteAllText(PathOf(today), "---\nbroken\n");

            using var store = new CampaignStore(root);
            var c = store.Load("c")!;
            Assert.Equal(2, c.Errors.Count);
            Assert.Contains(c.Errors, e => e.StartsWith("entries/lost.md") && e.Contains("threads/gone"));
            var a = Assert.Single(c.Threads);
            Assert.True(ThreadEditor.AddIdea(c, a, "New idea!", "gm"));
            store.Save(c, a);

            // Not even the spacing changes in a file whose entry didn't. The broken one is not replaced.
            Assert.Equal(secret, File.ReadAllText(PathOf("entries/secret")));
            Assert.Equal("---\nbroken\n", File.ReadAllText(PathOf(today)));
            var made = store.Load("c")!.Entries.Single(e => e.Text == "New idea!");
            Assert.Equal((today + "-2", FactState.Idea, "gm", "threads/a"), (made.Id, made.State, made.Source, made.On.Single()));

            var known = a.Entries.Single(e => e.Id == "entries/secret");
            Assert.Equal((FactState.Canon, "s1", "One.\n\n- Two"), (known.State, known.Session, known.Text));
            Assert.Empty(known.KnownBy);
            known.Review = true;
            store.Save(c, a);
            var saved = File.ReadAllText(PathOf("entries/secret"));
            Assert.Contains("mood: grim   # mine\n", saved);
            Assert.Contains("sessions/s1", saved);
            Assert.EndsWith("---\nOne.\n\n- Two\n", saved);

            // A note has no certainty, so no session step hears it.
            c.Sessions.Add(new() { Id = "s1", Key = "sessions/s1" });
            Assert.DoesNotContain("JUST A NOTE", Brief.Build(c, c.Sessions[0]));
            Assert.True(File.Exists(Path.Combine(store.Backup(c), "entries", "secret.md")));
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
