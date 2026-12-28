using CampaignLoom.Campaigns;
using CampaignLoom.Chat;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.Debriefing;
using CampaignLoom.Modules.Sessions.Planning;
using Xunit;

namespace CampaignLoom.Tests;

public class ThreadTests
{
    private static (Campaign C, CampaignThread Pc, CampaignThread Npc, CampaignThread Story) Setup()
    {
        var c = new Campaign { Slug = "t", Name = "Test" };
        var pc = new CampaignThread
        {
            Key = "threads/bran", Type = ThreadType.Pc, Title = "Bran", Player = "Sam", Summary = "A quiet smith",
            Entries = [new() { Id = "bran-f1", Text = "PC CANON", State = FactState.Canon }, new() { Id = "bran-f2", Text = "PC PREP", State = FactState.Prepped }, new() { Id = "bran-f3", Text = "PC IDEA", State = FactState.Idea }],
        };
        var npc = new CampaignThread
        {
            Key = "threads/tovin", Type = ThreadType.Npc, Title = "Elder Tovin", Role = "village elder", Aliases = ["Gran"], Links = ["threads/story"],
            Entries =
            [
                new() { Id = "f1", Text = "NPC CANON", State = FactState.Canon }, new() { Id = "f2", Text = "NPC PREP", State = FactState.Prepped },
                new() { Id = "f3", Text = "NPC IDEA", State = FactState.Idea }, new() { Id = "f4", Text = "NPC RETIRED", State = FactState.Retired },
            ],
        };
        var story = new CampaignThread
        {
            Key = "threads/story", Title = "Story",
            Entries = [new() { Id = "story-f1", Text = "STORY CANON", State = FactState.Canon }, new() { Id = "story-f2", Text = "STORY IDEA", State = FactState.Idea }],
        };
        var far = new CampaignThread
        {
            Key = "threads/far", Title = "Far",
            Entries =
            [
                new() { Id = "far-f1", Text = "UNRELATED CANON", State = FactState.Canon },
                new() { Id = "far-f2", Text = "Gran left the village.", State = FactState.Canon },
                new() { Id = "far-f3", Text = "Grand plans are afoot.", State = FactState.Canon },
            ],
        };
        c.Threads.AddRange([pc, npc, story, far]);
        c.Sessions.Add(new() { Id = "s1", Key = "sessions/s1", Direction = new() { Tone = "Tense", Undecided = ["Who sent the ravens?"], Confirmed = true } });
        return (c, pc, npc, story);
    }

    [Fact]
    public void The_idea_chat_gets_this_thread_its_links_and_related_canon_but_nothing_retired()
    {
        var (c, _, npc, story) = Setup();
        var brief = Brief.Ideation(c, npc);
        foreach (var part in new[] { "village elder", "also called Gran", "NPC CANON", "NPC PREP", "may change", "NPC IDEA", "STORY CANON", "Gran left", "Who sent the ravens?", "Do not answer them" })
            Assert.Contains(part, brief);
        foreach (var part in new[] { "NPC RETIRED", "STORY IDEA", "UNRELATED", "Grand plans", "- PC PREP" })
            Assert.DoesNotContain(part, brief);
        Assert.Contains("NPC CANON", Brief.Ideation(c, story));
        Assert.DoesNotContain("NPC IDEA", Brief.Ideation(c, story));
    }

    [Fact]
    public void Every_session_step_is_told_who_the_player_characters_are()
    {
        var (c, pc, _, _) = Setup();
        var s = c.Sessions[0];
        Planner.Choose(s, "threads/story", PickState.Picked);
        foreach (var brief in new[] { SessionBrief.Interview(c, s), SessionBrief.Threads(c, s), SessionBrief.Concept(c, s), SessionBrief.Debrief(c, s) })
        {
            Assert.Contains("Bran [player character; played by Sam]. GM's description: A quiet smith", brief);
            Assert.Contains("- PC CANON", brief);
            Assert.DoesNotContain("PC IDEA", brief);
        }
        // Plans for a character are only used when the GM picks that character's thread.
        Assert.DoesNotContain("PC PREP", SessionBrief.Concept(c, s));
        pc.Status = "resolved";
        Assert.DoesNotContain("A quiet smith", SessionBrief.Concept(c, s));
    }

    [Fact]
    public void An_npc_or_new_thread_can_be_suggested_picked_and_built_on()
    {
        var (c, _, _, _) = Setup();
        var s = c.Sessions[0];
        var made = ThreadEditor.New(c, ThreadType.Npc, "Orla");
        c.Threads.Add(made);
        Assert.True(Planner.Suggest(c, s, made.Key, "New face"));
        Planner.Choose(s, made.Key, PickState.Picked);
        Assert.True(Planner.AddPiece(c, s, "Orla arrives", made.Key, "claude"));
        s.Concept!.Pieces[0].Decision = Decision.Accepted;
        s.Concept.Summary = "S";
        Planner.Approve(c, s);
        Assert.Equal(FactState.Prepped, Assert.Single(made.Entries).State);
    }

    [Fact]
    public void Canon_marked_before_play_is_flagged_can_be_undone_and_never_reads_as_having_happened()
    {
        var (c, _, npc, _) = Setup();
        var f = npc.Entries[1];
        ThreadEditor.SetState(c, npc, f, FactState.Canon);
        Assert.True(f is { State: FactState.Canon, Early: true, Settled: false, Session: null });
        var brief = Brief.Ideation(c, npc);
        Assert.True(brief.IndexOf("MARKED CANON EARLY") is > 0 and var at && brief.IndexOf("NPC PREP") > at);
        ThreadEditor.SetState(c, npc, f, FactState.Working);
        Assert.False(f.Early);
        Assert.Contains("WORKING CANON", Brief.Ideation(c, npc));
        ThreadEditor.SetState(c, npc, f, FactState.Canon);

        var s = c.Sessions[0];
        s.Items.Add(new() { Id = "i1", Text = f.Text, Thread = npc.Key, Entry = f.Id, Outcome = Outcome.Happened });
        Codifier.Apply(c, s);
        Assert.True(f is { Early: false, Settled: true, Session: "s1" });
    }

    [Fact]
    public void Learning_something_already_established_changes_who_knows_it_and_not_where_it_came_from()
    {
        var (c, _, npc, _) = Setup();
        npc.Entries[0].Session = "s0";
        c.Sessions[0].Items.Add(new() { Id = "i1", Thread = npc.Key, Entry = "f1", Outcome = Outcome.Happened });
        Codifier.Apply(c, c.Sessions[0]);
        Assert.Equal("s0", npc.Entries[0].Session);
        Assert.Contains("party", npc.Entries[0].KnownBy);
    }

    [Fact]
    public void What_play_established_cannot_be_changed_here()
    {
        var (c, _, npc, _) = Setup();
        var canon = npc.Entries[0];
        foreach (var state in FactState.All) ThreadEditor.SetState(c, npc, canon, state);
        ThreadEditor.Reword(c, npc, canon, "Changed");
        Assert.Equal((FactState.Canon, "NPC CANON"), (canon.State, canon.Text));
        Assert.Single(npc.Entries, f => f.State == FactState.Canon);
        Assert.Null(npc.LastTouched);
    }

    [Fact]
    public void Kept_suggestions_are_ideas_and_the_gm_can_promote_drop_and_bring_them_back()
    {
        var (c, _, npc, _) = Setup();
        Assert.True(ThreadEditor.AddIdea(c, npc, " New one ", "claude"));
        Assert.False(ThreadEditor.AddIdea(c, npc, "new one", "claude"));
        var f = npc.Entries[^1];
        Assert.Equal(("New one", FactState.Idea, "claude"), (f.Text, f.State, f.Source));
        foreach (var state in new[] { FactState.Prepped, FactState.Idea, FactState.Retired, FactState.Idea })
        {
            ThreadEditor.SetState(c, npc, f, state);
            Assert.Equal(state, f.State);
        }
        ThreadEditor.SetState(c, npc, f, FactState.Retired);
        npc.Entries.Add(new() { Id = "f9", Text = "Newer", State = FactState.Idea, Replaces = f.Id });
        Assert.False(ThreadEditor.CanSetState(c, f, FactState.Idea));
    }

    [Fact]
    public void Dropping_a_planned_fact_reaches_the_session_plan_and_flags_what_depends_on_it()
    {
        var (c, _, npc, story) = Setup();
        var s = c.Sessions[0];
        Planner.Choose(s, npc.Key, PickState.Picked);
        Planner.AddPiece(c, s, "PLANNED", npc.Key, "claude");
        Planner.AddPiece(c, s, "OTHER", npc.Key, "claude");
        s.Concept!.Pieces.ForEach(p => p.Decision = Decision.Accepted);
        s.Concept.Summary = "S";
        Planner.Approve(c, s);
        var fact = npc.Entries.Single(f => f.Text == "PLANNED");
        story.Entries.Add(new() { Id = "f9", Text = "Built on it", State = FactState.Prepped, DependsOn = [fact.Id] });

        var change = ThreadEditor.SetState(c, npc, fact, FactState.Retired);
        Assert.Contains(story, change.Threads);
        Assert.Contains(s, change.Sessions);
        Assert.True(story.Entries[^1].Review);
        Assert.DoesNotContain("PLANNED", SessionBrief.Concept(c, s));
        Planner.Approve(c, s);
        Assert.Equal(FactState.Retired, fact.State);
    }

    [Fact]
    public void Links_work_from_both_sides()
    {
        var (c, pc, npc, story) = Setup();
        Assert.Equal([npc], ThreadEditor.Linked(c, story));
        ThreadEditor.Link(story, story.Key);
        ThreadEditor.Link(story, pc.Key);
        ThreadEditor.Link(story, pc.Key);
        Assert.Equal([pc.Key], story.Links);
        Assert.Equal([npc], ThreadEditor.Unlink(story, npc));
        Assert.Equal([pc], ThreadEditor.Linked(c, story));
    }

    [Theory]
    [InlineData("Élan's Way: Out!", "threads/elans-way-out")]
    [InlineData("../../evil", "threads/evil")]
    [InlineData("CON", "threads/con-1")]
    [InlineData("龍", "threads/thread")]
    [InlineData("Story", "threads/story-2")]
    public void New_threads_get_a_safe_unused_file_name(string title, string key) =>
        Assert.Equal(key, ThreadEditor.New(Setup().C, ThreadType.Npc, title).Key);

    [Fact]
    public void Old_files_stay_story_threads_and_new_fields_survive_a_reload()
    {
        var root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "c", "threads")).FullName;
            var old = "---\ntitle: Old\n---\nNotes\n";
            File.WriteAllText(Path.Combine(folder, "old.md"), old);
            File.WriteAllText(Path.Combine(folder, "typed.md"), old.Replace("title: Old", "type: thread\ntitle: Typed"));
            File.WriteAllText(Path.Combine(folder, "odd.md"), "---\ntype: dragon\ntitle: Odd\n---\n");
            using var store = new CampaignStore(root);
            var c = store.Load("c")!;
            Assert.Equal([ThreadType.Story, ThreadType.Story], c.Threads.Select(t => t.Type));
            Assert.Contains("dragon", Assert.Single(c.Errors));
            Assert.Equal(old, File.ReadAllText(Path.Combine(folder, "old.md")));

            var t = ThreadEditor.New(c, ThreadType.Pc, "Bran");
            (t.Player, t.Aliases, t.Summary, t.Links) = ("Sam", ["B: \"the\" smith"], "One\ntwo", ["threads/old"]);
            Assert.True(store.Create(c, t));
            Assert.False(store.Create(c, t));
            var again = store.Load("c")!.Threads.Single(x => x.Name == "bran");
            Assert.Equal((ThreadType.Pc, "Sam", "One\ntwo"), (again.Type, again.Player, again.Summary));
            Assert.Equal(["B: \"the\" smith"], again.Aliases);
            Assert.Equal(["threads/old"], again.Links);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Unanswered_suggestions_are_kept_with_the_chat_not_the_campaign()
    {
        var root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
        try
        {
            new ChatLog { Draft = "half a thought", Suggestions = [new("Maybe", null)] }.Save(root, "thread-tovin");
            var again = ChatLog.Load(root, "thread-tovin");
            Assert.Equal(("half a thought", "Maybe"), (again.Draft, Assert.Single(again.Suggestions).Text));
            Assert.Empty(ChatLog.Load(root, "thread-other").Suggestions);
            Assert.Equal([".studio"], Directory.GetFileSystemEntries(root).Select(Path.GetFileName));
        }
        finally { Directory.Delete(root, true); }
    }
}
