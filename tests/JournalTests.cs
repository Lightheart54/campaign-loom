using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.Planning;
using Xunit;

namespace CampaignLoom.Tests;

public class JournalTests
{
    private static (Campaign C, CampaignThread T, Entry Note) Setup(string text)
    {
        var c = new Campaign { Slug = "t", Name = "Test" };
        var t = new CampaignThread { Key = "threads/a", Title = "A" };
        c.Threads.AddRange([t, new() { Key = "threads/b", Title = "Bran" }]);
        return (c, t, Journal.Write(c, t, text)!);
    }

    private static PromoteResult Take(Campaign c, CampaignThread t, Entry note, string words, string state = FactState.Prepped, bool anyway = false, Entry? use = null)
    {
        var at = note.Text.IndexOf(words, StringComparison.Ordinal);
        return Journal.Promote(c, t, note, at, at + words.Length, state, anyway, use);
    }

    [Fact]
    public void Promoting_part_of_an_entry_keeps_every_word_and_links_both_ways()
    {
        var (c, t, note) = Setup("The bell is cracked. The smith hides why. Nobody asks.");
        var made = Take(c, t, note, "The smith hides why.").Made!;
        Assert.Equal($"The bell is cracked. ~~The smith hides why.~~ [[{made.Id}]] Nobody asks.", note.Text);
        Assert.Equal(("The smith hides why.", FactState.Prepped, note.Id), (made.Text, made.State, made.From));
        Assert.Null(note.State);
        Assert.Equal([made], Journal.Became(c, note));
        Assert.Equal("The smith hides why.", Journal.OldWords(note, made));
    }

    [Fact]
    public void Claude_gets_the_new_version_only_and_never_a_dropped_one()
    {
        var (c, t, note) = Setup("The bell is cracked. The smith hides why. Nobody asks.");
        var made = Take(c, t, note, "The smith hides why.").Made!;
        ThreadEditor.Reword(c, t, made, "The smith cracked it.");
        var brief = Brief.Ideation(c, t);
        Assert.Contains("The bell is cracked. Nobody asks.", brief);
        Assert.Contains("- The smith cracked it.", brief);
        Assert.DoesNotContain("hides why", brief);
        ThreadEditor.SetState(c, t, made, FactState.Retired);
        brief = Brief.Ideation(c, t);
        Assert.DoesNotContain("hides why", brief);
        Assert.DoesNotContain("The smith cracked it", brief);
    }

    [Fact]
    public void Session_steps_never_see_the_journal()
    {
        var (c, _, _) = Setup("SECRET NOTE");
        var s = new Session { Id = "s1", Key = "sessions/s1", Direction = new() { Tone = "T", Confirmed = true } };
        c.Sessions.Add(s);
        Planner.Choose(s, "threads/a", PickState.Picked);
        foreach (var brief in new[] { SessionBrief.Interview(c, s), SessionBrief.Threads(c, s), SessionBrief.Concept(c, s), SessionBrief.Debrief(c, s) })
            Assert.DoesNotContain("SECRET NOTE", brief);
    }

    [Fact]
    public void Text_made_canon_here_is_flagged_as_not_in_play_yet()
    {
        var (c, t, note) = Setup("Something. Else.");
        var made = Journal.Promote(c, t, note, 0, 10, FactState.Canon).Made!;
        Assert.True(made is { Early: true, Settled: false, State: FactState.Canon });
        Assert.Equal(note.Id, made.From);
        Assert.NotNull(Journal.Promote(c, t, note, 0, 1, FactState.Retired).Problem);
    }

    [Fact]
    public void Text_from_a_session_journal_goes_to_the_thread_the_gm_chose()
    {
        var (c, t, _) = Setup("x");
        var s = new Session { Id = "s1", Key = "sessions/s1" };
        c.Sessions.Add(s);
        var note = Journal.Write(c, s, "The bell rings alone.")!;
        var made = Journal.Promote(c, t, note, 0, 21, FactState.Working).Made!;
        Assert.Contains(made, t.Entries);
        Assert.Equal([note], s.Entries);
        Assert.Contains("~~The bell rings alone.~~", note.Text);
    }

    [Fact]
    public void What_was_taken_cannot_be_taken_again()
    {
        var (c, t, note) = Setup("One thing here. Another thing there.");
        Take(c, t, note, "One thing here.");
        var text = note.Text;
        Assert.NotNull(Journal.Promote(c, t, note, 0, note.Text.Length, FactState.Idea).Problem);
        Assert.False(ThreadEditor.CanSetState(c, note, FactState.Idea));
        Assert.Equal((text, 2), (note.Text, t.Entries.Count));
    }

    [Fact]
    public void Something_close_is_shown_first_and_can_be_pointed_to_or_added_anyway()
    {
        var (c, t, note) = Setup("The clerks hold the old signet. More.");
        ThreadEditor.AddIdea(c, t, "The clerks hold his old signet", "gm");
        var have = t.Entries.Single(e => e.State == FactState.Idea);
        var before = note.Text;
        Assert.Same(have, Take(c, t, note, "The clerks hold the old signet.").Existing);
        Assert.Equal((before, 2), (note.Text, t.Entries.Count));

        Assert.Same(have, Take(c, t, note, "The clerks hold the old signet.", use: have).Made);
        Assert.Equal((2, note.Id), (t.Entries.Count, have.From));

        var second = Journal.Write(c, t, before)!;
        Assert.NotSame(have, Take(c, t, second, "The clerks hold the old signet.", anyway: true).Made);
    }

    [Theory]
    [InlineData("First part.\n\nSecond part.\n\nThird.", "First part.\n\nSecond part.", 2)]
    [InlineData("Plan:\n\n- one door\n- two keys\n- three", "one door\n- two keys", 2)]
    [InlineData("See [[Bran]] at the forge. Later.", "See [[Bran]] at the forge.", 1)]
    [InlineData("It is **very bold** today.", "It is **very bold** today.", 1)]
    [InlineData("half a word", "half", 1)]
    public void A_passage_can_cross_paragraphs_lists_links_and_formatting(string text, string words, int marks)
    {
        var (c, t, note) = Setup(text);
        var made = Take(c, t, note, words).Made!;
        Assert.Equal(words, made.Text);
        Assert.Equal(marks, Links.TakenIn(note.Text).Count);
    }

    [Fact]
    public void A_selection_that_cuts_through_formatting_changes_nothing()
    {
        var (c, t, note) = Setup("A **bold claim** here.");
        Assert.NotNull(Take(c, t, note, "claim** here").Problem);
        Assert.Equal(("A **bold claim** here.", 1), (note.Text, t.Entries.Count));
    }

    [Fact]
    public void Text_that_starts_inside_bold_takes_the_stars_too()
    {
        var (c, t, note) = Setup("A **bold claim** here.");
        Assert.Equal("**bold claim** here", Take(c, t, note, "bold claim** here").Made!.Text);
    }

    [Fact]
    public void Crossing_out_without_a_link_is_only_the_gms_own()
    {
        var (c, t, note) = Setup("~~Old thought.~~ [[Bran]] New thought.");
        Assert.Empty(Links.TakenIn(note.Text));
        Assert.Contains("Old thought", Brief.Ideation(c, t));
    }

    [Fact]
    public void The_page_marks_each_piece_of_text_with_its_place_in_the_file()
    {
        var (c, t, note) = Setup("Ask [[Bran]] *now*. <b>x</b> Take this.");
        var made = Take(c, t, note, "Take this.").Made!;
        var html = Links.JournalHtml(c, note.Text, (_, _) => "/page", _ => "/entry");
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, "<span data-at=\"(\\d+)\">([^<]*)</span>"))
        {
            var shown = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value);
            Assert.Equal(shown, note.Text.Substring(int.Parse(m.Groups[1].Value), shown.Length));
        }
        Assert.Contains("class=\"taken\"", html);
        Assert.Contains("→ Now prep", html);
        Assert.Contains("<b><span data-at=\"23\">x</span></b>", html);
        made.State = FactState.Canon;
        Assert.Contains("→ Now canon", Links.JournalHtml(c, note.Text, (_, _) => "", _ => ""));
    }

    [Fact]
    public void A_journal_survives_saving_and_loading()
    {
        var root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "g", "threads"));
            File.WriteAllText(Path.Combine(root, "g", "threads", "a.md"), "---\ntitle: A\n---\n");
            using var store = new CampaignStore(root);
            var c = store.Load("g")!;
            var note = Journal.Write(c, c.Threads[0], "Keep this. Take that.")!;
            var made = Take(c, c.Threads[0], note, "Take that.").Made!;
            store.Save(c, c.Threads[0]);
            var again = store.Load("g")!;
            Assert.Empty(again.Errors);
            Assert.Equal((note.Text, null), (Journal.Notes(again, again.Threads[0]).Single().Text, Journal.Notes(again, again.Threads[0]).Single().State));
            Assert.Equal((note.Id, FactState.Prepped), (again.Entries.Single(e => e.Id == made.Id).From, again.Entries.Single(e => e.Id == made.Id).State));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("2026-12-26T09:00", "Today")]
    [InlineData("2026-12-25", "Yesterday")]
    [InlineData("2026-12-01", "December 1")]
    [InlineData("2025-12-01", "December 1, 2025")]
    [InlineData(null, "No date")]
    public void Dates_read_naturally(string? written, string expected) =>
        Assert.Equal(expected, Journal.Day(written, new DateTime(2026, 12, 26, 20, 0, 0)));
}
