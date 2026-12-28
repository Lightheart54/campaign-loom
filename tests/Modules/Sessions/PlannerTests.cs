using CampaignLoom.Campaigns;
using CampaignLoom.Chat;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.Debriefing;
using CampaignLoom.Modules.Sessions.Planning;
using Xunit;

namespace CampaignLoom.Tests.Modules.Sessions;

public class PlannerTests
{
    /// <summary>A debriefed session 1, and session 2 with a confirmed direction and thread a picked.</summary>
    private static (Campaign C, Session S) Setup()
    {
        var c = new Campaign { Slug = "t", Name = "Test" };
        c.Threads.Add(new CampaignThread
        {
            Key = "threads/a", Title = "A", LastTouched = "s1",
            Entries =
            [
                new() { Id = "f1", Text = "CANON A", State = FactState.Canon, Session = "s1" },
                new() { Id = "f2", Text = "PREP A", State = FactState.Prepped },
                new() { Id = "f3", Text = "IDEA A", State = FactState.Idea },
                new() { Id = "f4", Text = "RETIRED A", State = FactState.Retired },
            ],
        });
        c.Threads.Add(new CampaignThread
        {
            Key = "threads/b", Title = "B", Entries = [new() { Id = "b1", Text = "CANON B", State = FactState.Canon }],
        });
        c.Threads.Add(new CampaignThread
        {
            Key = "threads/z", Title = "Z", Status = "dropped", Entries = [new() { Id = "z1", Text = "PREP Z", State = FactState.Prepped }],
        });
        c.Sessions.Add(new Session
        {
            Id = "s1", Key = "sessions/s1", Step = "debrief", Direction = new() { Undecided = ["Is Aldo safe?"] },
            Items = [new() { Id = "i1", Text = "CANON A", Thread = "threads/a", Entry = "f1", Outcome = Outcome.Happened, Codified = true }],
        });
        var s = Planner.Next(c)!;
        s.Direction!.Tone = "Tense";
        s.Direction.Confirmed = true;
        Planner.Choose(s, "threads/a", PickState.Picked);
        c.Sessions.Add(s);
        return (c, s);
    }

    private static ConceptPiece Piece(Campaign c, Session s, string text, string decision, string source = "claude")
    {
        Assert.True(Planner.AddPiece(c, s, text, "threads/a", source));
        var p = s.Concept!.Pieces[^1];
        p.Decision = decision;
        s.Concept.Summary ??= "Summary";
        return p;
    }

    private static Entry? FactFor(Campaign c, ConceptPiece p) =>
        c.Threads.First(t => t.Key == p.Thread).Entries.FirstOrDefault(f => f.Id == p.Entry);

    [Fact]
    public void Next_session_waits_for_the_debrief_and_carries_open_questions()
    {
        var (c, s) = Setup();
        Assert.Equal(("s2", "sessions/s2", "interview"), (s.Id, s.Key, s.Step));
        Assert.Equal(["Is Aldo safe?"], s.Direction!.Undecided);
        Assert.Null(Planner.Next(c));
        Assert.Equal("s1", Planner.Next(new Campaign())!.Id);
    }

    [Fact]
    public void Next_session_follows_the_highest_number_not_the_last_file_name()
    {
        var c = new Campaign();
        foreach (var id in new[] { "s10", "s9" })
            c.Sessions.Add(new Session { Id = id, Items = [new() { Codified = true }] });
        Assert.Equal("s11", Planner.Next(c)!.Id);
    }

    [Fact]
    public void Claudes_direction_waits_for_the_gm_and_never_drops_an_open_question()
    {
        var (c, s) = Setup();
        s.SuggestedDirection = new() { Tone = "SUGGESTED TONE", Undecided = ["Who sent the ravens?"] };
        Assert.DoesNotContain("SUGGESTED", SessionBrief.Threads(c, s) + SessionBrief.Concept(c, s) + SessionBrief.Interview(c, s));
        Planner.UseSuggestedDirection(s);
        Assert.False(s.Direction!.Confirmed);
        Assert.Equal(["Is Aldo safe?", "Who sent the ravens?"], s.Direction.Undecided);
        Assert.Null(s.SuggestedDirection);
    }

    [Fact]
    public void Later_steps_get_nothing_until_the_direction_is_confirmed()
    {
        var (c, s) = Setup();
        s.Direction!.Confirmed = false;
        Assert.DoesNotContain("Tense", SessionBrief.Threads(c, s) + SessionBrief.Concept(c, s));
        Assert.False(Planner.CanDraftConcept(s));
    }

    [Fact]
    public void No_step_is_told_ideas_or_retired_facts_and_all_are_told_what_is_undecided()
    {
        var (c, s) = Setup();
        foreach (var brief in new[] { SessionBrief.Interview(c, s), SessionBrief.Threads(c, s), SessionBrief.Concept(c, s), SessionBrief.Debrief(c, s) })
        {
            Assert.Contains("CANON A", brief);
            Assert.Contains("PREP A", brief);
            Assert.Contains("Do not answer them", brief);
            Assert.Contains("Is Aldo safe?", brief);
            Assert.DoesNotContain("IDEA A", brief);
            Assert.DoesNotContain("RETIRED A", brief);
        }
        Assert.DoesNotContain("PREP Z", SessionBrief.Interview(c, s) + SessionBrief.Threads(c, s));
    }

    [Fact]
    public void Suggestions_must_be_live_threads_and_cannot_undo_the_gms_answer()
    {
        var (c, s) = Setup();
        Assert.False(Planner.Suggest(c, s, "threads/nope", "Why"));
        Assert.False(Planner.Suggest(c, s, "threads/z", "Why"));
        Assert.True(Planner.Suggest(c, s, "threads/b", "Why"));
        Planner.Choose(s, "threads/b", PickState.Passed);
        Assert.False(Planner.Suggest(c, s, "threads/b", "Please"));
        Assert.Equal((PickState.Passed, "Why"), (s.Picks[1].State, s.Picks[1].Reason));
    }

    [Fact]
    public void Concept_is_told_only_about_picked_threads()
    {
        var (c, s) = Setup();
        Planner.Suggest(c, s, "threads/b", "REASON B");
        Assert.DoesNotContain("CANON B", SessionBrief.Concept(c, s));
        Planner.Choose(s, "threads/b", PickState.Passed);
        Assert.DoesNotContain("REASON B", SessionBrief.Concept(c, s) + SessionBrief.Threads(c, s));
        Planner.Choose(s, "threads/b", PickState.Picked);
        Assert.Contains("CANON B", SessionBrief.Concept(c, s));
        Assert.Contains("REASON B", SessionBrief.Concept(c, s));
    }

    [Fact]
    public void Unpicking_a_thread_takes_its_pieces_out_of_the_concept()
    {
        var (c, s) = Setup();
        Planner.Choose(s, "threads/b", PickState.Picked);
        Piece(c, s, "PIECE A", Decision.Accepted);
        Planner.Choose(s, "threads/a", PickState.Passed);
        Assert.DoesNotContain("PIECE A", SessionBrief.Concept(c, s));
        Assert.NotNull(Planner.Blocker(s));
    }

    [Fact]
    public void What_another_ai_suggested_is_saved_with_its_name_and_reads_as_an_ais_in_an_older_app()
    {
        var root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
        try
        {
            using var store = new CampaignStore(root);
            var (c, s) = Setup();
            var folder = Directory.CreateDirectory(Path.Combine(root, "t")).FullName;
            File.WriteAllText(Path.Combine(folder, "campaign.md"), $"---\nformat: {CampaignStore.Format}\n---\n# Test\n");
            var empty = store.Load("t")!;
            // Only a debrief can save what happened in play.
            c.Threads[0].Entries.Clear();
            empty.Threads.AddRange(c.Threads);
            empty.Sessions.AddRange(c.Sessions);
            c = empty;
            Planner.AddPiece(c, s, "CLAUDES", "threads/a", "claude");
            Planner.AddPiece(c, s, "GEMMAS", "threads/a", "claude", ai: "Gemma 4");
            Assert.True(Planner.Suggest(c, s, "threads/b", "It went quiet.", "Gemma 4"));
            foreach (var p in s.Concept!.Pieces) p.Decision = Decision.Accepted;
            s.Concept.Summary = "S";
            Planner.Approve(c, s);
            store.Save(c, c.Threads[0]);
            store.Save(c, s);

            var read = store.Load("t")!;
            Assert.Empty(read.Errors);
            Assert.Equal(("claude", "Claude"), Who(read, "CLAUDES"));
            Assert.Equal(("claude", "Gemma 4"), Who(read, "GEMMAS"));
            Assert.Equal(["Claude", "Gemma 4", "Gemma 4"], new[] { "p1", "p2", "threads/b" }.Select(read.Sessions.Single(x => x.Id == s.Id).WriterOf));
            // An app from before this keeps a field it doesn't know, but only at the top of a file.
            Assert.Contains("\nai:\n", File.ReadAllText(Path.Combine(c.Folder, s.Key + ".md")));
            Assert.DoesNotContain("ai:", File.ReadAllText(Path.Combine(c.Folder, read.Entries.Single(e => e.Text == "CLAUDES").Id + ".md")));
            // Claude rewording it makes it Claude's again.
            s.Concept.Pieces[1].Decision = Decision.Pending;
            Planner.AddPiece(c, s, "Reworded", "threads/a", "claude", "p2");
            Assert.Equal("Claude", s.WriterOf("p2"));
        }
        finally { Directory.Delete(root, true); }

        static (string?, string) Who(Campaign c, string text) => c.Entries.Single(e => e.Text == text) is var e ? (e.Source, e.Writer) : default;
    }

    [Fact]
    public void Approving_saves_used_pieces_as_prepped_and_the_rest_as_idea_or_retired_never_canon()
    {
        var (c, s) = Setup();
        var used = Piece(c, s, "USED", Decision.Accepted);
        var later = Piece(c, s, "LATER", Decision.Idea);
        var dropped = Piece(c, s, "DROPPED", Decision.Dropped);
        var canon = c.Threads.Sum(t => t.Entries.Count(f => f.State == FactState.Canon));

        Assert.Equal(3, Planner.Approve(c, s).Applied);
        Assert.Equal((FactState.Prepped, "claude"), (FactFor(c, used)!.State, FactFor(c, used)!.Source));
        Assert.Equal(FactState.Idea, FactFor(c, later)!.State);
        Assert.Equal(FactState.Retired, FactFor(c, dropped)!.State);
        Assert.Equal(canon, c.Threads.Sum(t => t.Entries.Count(f => f.State == FactState.Canon)));
        Assert.Equal("s1", c.Threads[0].LastTouched);
        Assert.DoesNotContain("party", FactFor(c, used)!.KnownBy);

        foreach (var brief in new[] { SessionBrief.Debrief(c, s), SessionBrief.Concept(c, s) })
        {
            Assert.Contains("USED", brief);
            Assert.DoesNotContain("LATER", brief);
            Assert.DoesNotContain("DROPPED", brief);
        }
    }

    [Fact]
    public void Undecided_pieces_block_approval_and_stay_out_of_the_campaign()
    {
        var (c, s) = Setup();
        Piece(c, s, "USED", Decision.Accepted);
        Piece(c, s, "MAYBE", Decision.Pending);
        Assert.Equal(0, Planner.Approve(c, s).Applied);
        Assert.False(s.Concept!.Approved);
        Assert.Equal(4, c.Threads[0].Entries.Count);
    }

    [Fact]
    public void Changing_your_mind_updates_the_same_fact_and_flags_what_was_built_on_it()
    {
        var (c, s) = Setup();
        var a = Piece(c, s, "FIRST", Decision.Accepted);
        Piece(c, s, "SECOND", Decision.Accepted);
        Planner.Approve(c, s);
        Assert.Equal(0, Planner.Approve(c, s).Applied);
        c.Threads[1].Entries.Add(new() { Id = "f9", Text = "Built on it", State = FactState.Prepped, DependsOn = [a.Entry!] });
        var count = c.Threads[0].Entries.Count;

        a.Decision = Decision.Dropped;
        // Not approved again yet, so the fact is still prepped, but Claude must already stop hearing it.
        Assert.DoesNotContain("FIRST", SessionBrief.Concept(c, s));
        Assert.Single(Planner.Approve(c, s).Flagged);
        Assert.Equal(FactState.Retired, FactFor(c, a)!.State);
        Assert.Equal(count, c.Threads[0].Entries.Count);
    }

    [Fact]
    public void Planning_cannot_change_what_play_has_settled()
    {
        var (c, s) = Setup();
        var a = Piece(c, s, "PLAYED", Decision.Accepted);
        Piece(c, s, "OTHER", Decision.Accepted);
        Planner.Approve(c, s);
        s.Items.Add(new() { Id = "i1", Text = a.Text, Thread = a.Thread, Entry = a.Entry, Outcome = Outcome.Happened });
        Codifier.Apply(c, s);
        a.Decision = Decision.Dropped;
        Assert.True(Planner.IsLocked(c, a));
        Planner.Approve(c, s);
        Assert.Equal(FactState.Canon, FactFor(c, a)!.State);
    }

    [Fact]
    public void Claude_can_reword_an_undecided_piece_but_not_one_the_gm_decided()
    {
        var (c, s) = Setup();
        var open = Piece(c, s, "One", Decision.Pending);
        var used = Piece(c, s, "Two", Decision.Accepted);
        Planner.AddPiece(c, s, "One again", null, "claude", open.Id);
        Planner.AddPiece(c, s, "Two again", "threads/nope", "claude", used.Id);
        Assert.Equal(["One again", "Two", "Two again"], s.Concept!.Pieces.Select(p => p.Text));
        Assert.Equal("threads/a", open.Thread);
        Assert.Null(s.Concept.Pieces[2].Thread);
        Assert.False(Planner.AddPiece(c, s, "two", null, "claude"));
    }

    [Fact]
    public void A_planned_session_survives_a_reload_and_is_never_created_over_a_file()
    {
        var root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "c")).FullName;
            using var store = new CampaignStore(root);
            var c = store.Load("c")!;
            var s = Planner.Next(c)!;
            Assert.True(store.Create(c, s));
            Assert.False(store.Create(c, s));
            s.Direction = new() { Tone = "Yes: \"no\"", MustHaves = ["- a # b"], Undecided = ["Q?"], Confirmed = true };
            s.SuggestedDirection = new() { Goals = ["g"] };
            s.Picks.Add(new() { Thread = "threads/a", Reason = "Why", State = PickState.Picked });
            s.Concept = new() { Title = "T", Summary = "Line\nline", Suggested = new() { Title = "N" }, Pieces = [new() { Id = "p1", Text = "X", Decision = Decision.Idea }] };
            store.Save(c, s);

            var again = Assert.Single(store.Load("c")!.Sessions);
            Assert.Equal(("Yes: \"no\"", true), (again.Direction!.Tone, again.Direction.Confirmed));
            Assert.Equal(["- a # b"], again.Direction.MustHaves);
            Assert.Equal(["g"], again.SuggestedDirection!.Goals);
            Assert.Equal(PickState.Picked, again.Picks[0].State);
            Assert.Equal(("Line\nline", "N", Decision.Idea), (again.Concept!.Summary, again.Concept.Suggested!.Title, again.Concept.Pieces[0].Decision));

            File.WriteAllText(Path.Combine(folder, "sessions", "s1.md"), "---\ntype: session\nid: s1\npicks:\n- {thread: threads/a, state: maybe}\n---\n");
            var broken = store.Load("c")!;
            Assert.Contains("maybe", Assert.Single(broken.Errors));
            Assert.False(store.Create(broken, Planner.Next(broken)!));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Proposal_blocks_are_read_or_ignored_when_malformed()
    {
        var (text, block) = Proposals.Cut("Here.\n```propose\n{\"summary\":\"S\",\"pieces\":[{\"text\":\"P\",\"thread\":\"threads/a\"}]}\n```");
        Assert.Equal("Here.", text);
        Assert.Equal("P", Assert.Single(Proposals.Read<ConceptProposal>(block)!.Pieces!).Text);
        Assert.Equal(["m"], Proposals.Read<DirectionProposal>("{\"mustHaves\":[\"m\"]}")!.MustHaves);
        Assert.Null(Proposals.Read<ConceptProposal>("[1]"));
    }
}
