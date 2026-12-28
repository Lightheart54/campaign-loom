using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.AtTheTable;
using CampaignLoom.Modules.Sessions.Debriefing;
using Xunit;

namespace CampaignLoom.Tests;

/// <summary>One entry that shows on several pages, and is changed in one place.</summary>
public sealed class EntryPagesTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private readonly CampaignStore store;

    public EntryPagesTests()
    {
        foreach (var kind in new[] { "threads", "entries", "sessions" }) Directory.CreateDirectory(Path.Combine(root, "c", kind));
        foreach (var (name, title) in new[] { ("cass", "Cass Reed"), ("edda", "Edda Pike"), ("ferry", "The ferry") })
            Put($"threads/{name}", $"---\ntype: {(name == "ferry" ? "thread" : "npc")}\ntitle: {title}\n---\n");
        Put("threads/taste", "---\ntype: taste\ntitle: The table\n---\n");
        Put("sessions/s1", "---\nid: s1\ntitle: Session 1\n---\n");
        Put("entries/debt", "---\ntype: entry\non: [threads/cass, threads/edda, threads/gone]\nstate: prepped\n---\nCass owes Edda for keeping quiet about [[The ferry]].\n");
        store = new(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    private string PathOf(string key) => Path.Combine(root, "c", key + ".md");
    private void Put(string key, string text) => File.WriteAllText(PathOf(key), text);
    private Campaign Load() => store.Load("c")!;
    private static CampaignThread T(Campaign c, string name) => c.Threads.Single(t => t.Name == name);
    private static Entry Debt(Campaign c) => c.Entries.Single(e => e.Id == "entries/debt");

    [Fact]
    public void It_shows_on_every_page_and_is_kept_once()
    {
        var c = Load();
        Assert.Empty(c.Errors);
        Assert.Same(Debt(c), Assert.Single(EntryPages.On(c, T(c, "cass"))));
        Assert.Same(Debt(c), Assert.Single(EntryPages.On(c, T(c, "edda"))));
        Assert.Empty(EntryPages.On(c, T(c, "ferry")));
        Assert.Equal(["threads/cass", "threads/edda"], EntryPages.Of(c, Debt(c)).Select(p => p.Key));
        Assert.Single(c.Entries);
    }

    [Fact]
    public void Changing_it_from_another_page_saves_the_one_file()
    {
        var c = Load();
        var change = ThreadEditor.Reword(c, T(c, "edda"), Debt(c), "Cass owes Edda.");
        Assert.Equal([T(c, "cass")], change.Threads);
        foreach (var t in change.Threads) store.Save(c, t);
        Assert.Equal("Cass owes Edda.", EntryPages.On(Load(), T(Load(), "edda")).Count == 1 ? Debt(Load()).Text : null);
        // A page that isn't there anymore isn't dropped from the file.
        Assert.Contains("threads/gone", File.ReadAllText(PathOf("entries/debt")));
        Assert.Single(Directory.GetFiles(Path.Combine(root, "c", "entries")));
    }

    [Fact]
    public void It_can_be_put_on_more_pages_but_not_with_notes_about_the_table()
    {
        var c = Load();
        var e = Debt(c);
        Assert.Equal([T(c, "ferry")], EntryPages.Named(c, e));
        Assert.Null(EntryPages.Put(c, e, T(c, "taste")));
        Assert.Null(EntryPages.Put(c, e, T(c, "edda")));
        store.Save(c, EntryPages.Put(c, e, T(c, "ferry"))!);
        Assert.Contains(Debt(c = Load()), EntryPages.On(c, T(c, "ferry")));
        Assert.Empty(EntryPages.Named(c, Debt(c)));

        var note = Journal.Write(c, T(c, "taste"), "They like Cass Reed.")!;
        Assert.Empty(EntryPages.Named(c, note));
        Assert.Null(EntryPages.Put(c, note, T(c, "cass")));
    }

    [Fact]
    public void Taking_it_off_its_home_gives_it_another_one_and_the_last_page_stays()
    {
        var c = Load();
        store.Save(c, EntryPages.TakeOff(c, Debt(c), T(c, "cass"))!);
        c = Load();
        Assert.Empty(c.Errors);
        Assert.Empty(EntryPages.On(c, T(c, "cass")));
        Assert.Same(T(c, "edda"), EntryPages.Home(c, Debt(c)));
        Assert.Null(EntryPages.TakeOff(c, Debt(c), T(c, "edda")));
        Assert.Null(EntryPages.TakeOff(c, Debt(c), T(c, "ferry")));
    }

    [Fact]
    public void It_connects_its_pages_and_says_why()
    {
        var c = Load();
        foreach (var (page, other) in new[] { ("cass", "edda"), ("edda", "cass") })
        {
            var all = Connections.Mentioned(c, T(c, page), DateTime.Now);
            var found = Assert.Single(all, x => x.Page == T(c, other));
            Assert.True(found.Shared);
            Assert.Contains("keeping quiet", found.Why);
            // Its links count on each page too.
            Assert.Contains(all, x => x.Page == T(c, "ferry") && x.Out);
            Assert.Contains(T(c, other), ThreadEditor.Related(c, T(c, page)));
        }
        Debt(c).State = FactState.Retired;
        Assert.Empty(Connections.Mentioned(c, T(c, "edda"), DateTime.Now));
    }

    [Fact]
    public void Claude_is_told_once_with_every_page()
    {
        var c = Load();
        Debt(c).State = FactState.Idea;
        foreach (var page in new[] { "cass", "edda" })
        {
            var picks = new ChatPicks { Focus = "entries/debt", Added = ["threads/cass", "threads/edda"] };
            Assert.Single(ChatContext.For(c, T(c, page), picks), p => p.Entry == Debt(c));
            var brief = Brief.Ideation(c, T(c, page));
            Assert.Equal(2, brief.Split("keeping quiet").Length);
            Assert.Contains("(threads/cass and threads/edda", brief);
        }
        Assert.DoesNotContain(ChatContext.For(c, T(c, "ferry")), p => p.Entry == Debt(c));
    }

    [Fact]
    public void A_session_that_uses_any_of_its_pages_has_it()
    {
        var c = Load();
        var s = c.Sessions[0];
        s.Direction = new() { Tone = "Tense", Confirmed = true };
        s.Picks.Add(new() { Thread = "threads/edda", State = PickState.Picked });
        Assert.Equal([Debt(c)], Table.Secrets(c, s));
        Assert.Contains("keeping quiet", SessionBrief.Concept(c, s));
    }

    [Fact]
    public void The_debrief_finds_it_after_it_moved_and_touches_every_page()
    {
        var c = Load();
        var s = c.Sessions[0];
        s.Items.Add(new() { Id = "i1", Text = "Text", Thread = "threads/cass", Entry = "entries/debt", Outcome = Outcome.Changed, Actual = "Edda let Cass off." });
        EntryPages.Put(c, Debt(c), T(c, "ferry"));
        EntryPages.TakeOff(c, Debt(c), T(c, "cass"));
        var result = Codifier.Apply(c, s);
        Assert.Equal(2, c.Entries.Count());
        var actual = c.Entries.Single(e => e.Replaces == "entries/debt");
        Assert.Equal((FactState.Canon, FactState.Retired), (actual.State, Debt(c).State));
        Assert.Equal(["threads/edda", "threads/ferry"], EntryPages.Of(c, actual).Select(p => p.Key));
        Assert.All(new[] { "cass", "edda", "ferry" }, n => Assert.Contains(T(c, n), result.Threads));
        Assert.All(new[] { "edda", "ferry" }, n => Assert.Equal("s1", T(c, n).LastTouched));
        foreach (var t in result.Threads) store.Save(c, t);
        Assert.Empty(Load().Errors);
    }

    [Fact]
    public void A_note_from_a_session_can_show_on_a_thread_and_move_there()
    {
        var c = Load();
        var s = c.Sessions[0];
        var note = Journal.Write(c, s, "They trust Edda Pike now.")!;
        store.Save(c, EntryPages.Put(c, note, EntryPages.Named(c, note).Single())!);
        c = Load();
        (s, note) = (c.Sessions[0], c.Entries.Single(e => e.State is null));
        Assert.Contains(note, Journal.Notes(c, T(c, "edda")));
        Assert.Contains(ChatContext.For(c, T(c, "edda")), p => p.Entry == note);
        store.Save(c, EntryPages.TakeOff(c, note, s)!);
        c = Load();
        Assert.Empty(c.Errors);
        Assert.Empty(c.Sessions[0].Entries);
        Assert.Contains(T(c, "edda").Entries, e => e.State is null);
    }
}
