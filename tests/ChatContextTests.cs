using CampaignLoom.Campaigns;
using CampaignLoom.Chat;
using System.Text.Json.Nodes;
using Xunit;

namespace CampaignLoom.Tests;

public class ChatContextTests
{
    private static Entry E(string id, string? state, string text) => new() { Id = "entries/" + id, State = state, Text = text };

    private static (Campaign C, CampaignThread Home, CampaignThread Far, Session S) Setup()
    {
        var c = new Campaign { Slug = "t", Name = "Test" };
        var home = new CampaignThread { Key = "threads/home", Title = "Home", Body = "HOME NOTES", Entries = [E("h1", "canon", "HOME CANON"), E("h2", "prepped", "HOME PREP"), E("h3", "idea", "HOME IDEA"), E("h4", "retired", "HOME RETIRED"), E("h5", null, "HOME JOURNAL")] };
        var far = new CampaignThread { Key = "threads/far", Title = "Faraway", Summary = "FAR SUMMARY", Body = "FAR NOTES", Entries = [E("f1", "canon", "FAR CANON"), E("f2", "prepped", "FAR PREP"), E("f3", "idea", "FAR IDEA"), E("f4", "retired", "FAR RETIRED"), E("f5", null, "FAR JOURNAL")] };
        c.Threads.AddRange([far, home]);
        var s = new Session { Id = "s1", Key = "sessions/s1", Title = "First", Body = "SESSION NOTES", Direction = new() { Tone = "GRIM TONE", Undecided = ["WHO DID IT?"], Confirmed = true } };
        c.Sessions.Add(s);
        return (c, home, far, s);
    }

    [Fact]
    public void A_thread_chat_starts_with_its_own_things_and_nothing_retired()
    {
        var (c, home, _, _) = Setup();
        var brief = Brief.Ideation(c, home);
        foreach (var part in new[] { "HOME CANON", "HOME PREP", "HOME IDEA", "HOME JOURNAL", "HOME NOTES", "WHO DID IT?" }) Assert.Contains(part, brief);
        foreach (var part in new[] { "RETIRED", "FAR " }) Assert.DoesNotContain(part, brief);
    }

    [Theory]
    [InlineData("entries/h1", "HOME CANON")]
    [InlineData("entries/h2", "HOME PREP")]
    [InlineData("entries/h3", "HOME IDEA")]
    [InlineData("entries/h5", "HOME JOURNAL")]
    [InlineData("threads/home#notes", "HOME NOTES")]
    public void What_the_gm_takes_out_is_gone_and_can_come_back(string key, string text)
    {
        var (c, home, _, _) = Setup();
        var picks = new ChatPicks();
        ChatContext.Remove(picks, [key]);
        Assert.DoesNotContain(text, Brief.Ideation(c, home, picks));
        Assert.DoesNotContain(ChatContext.For(c, home, picks), p => p.Key == key);
        picks.Hidden.Clear();
        Assert.Contains(text, Brief.Ideation(c, home, picks));
    }

    [Fact]
    public void Adding_a_thread_brings_everything_live_on_it_with_its_certainty()
    {
        var (c, home, far, _) = Setup();
        var picks = new ChatPicks();
        ChatContext.Add(picks, far.Key);
        var brief = Brief.Ideation(c, home, picks);
        foreach (var part in new[] { "FAR SUMMARY", "FAR CANON", "FAR PREP", "FAR IDEA", "FAR JOURNAL", "FAR NOTES" }) Assert.Contains(part, brief);
        Assert.DoesNotContain("FAR RETIRED", brief);
        Assert.True(brief.IndexOf("CANON: happened", StringComparison.Ordinal) < brief.IndexOf("FAR CANON", StringComparison.Ordinal));
        Assert.True(brief.IndexOf("FAR CANON", StringComparison.Ordinal) < brief.IndexOf("PREPPED: the GM", StringComparison.Ordinal));

        // One part of it can go without the rest, and taking the thread out takes it all.
        ChatContext.Remove(picks, ["entries/f3"]);
        brief = Brief.Ideation(c, home, picks);
        Assert.DoesNotContain("FAR IDEA", brief);
        Assert.Contains("FAR PREP", brief);
        ChatContext.Remove(picks, [far.Key]);
        Assert.DoesNotContain("FAR ", Brief.Ideation(c, home, picks));
    }

    [Fact]
    public void A_retired_fact_is_labeled_as_untrue_when_the_gm_adds_it()
    {
        var (c, home, _, s) = Setup();
        var picks = new ChatPicks();
        ChatContext.Add(picks, "entries/h4");
        foreach (var brief in new[] { Brief.Ideation(c, home, picks), Brief.Added(c, picks) })
            Assert.True(brief.IndexOf("RETIRED: dropped or replaced. Not true", StringComparison.Ordinal) is var at && at >= 0 && at < brief.IndexOf("- HOME RETIRED", StringComparison.Ordinal));
    }

    [Fact]
    public void A_session_step_gets_only_what_was_added_and_each_part_is_labeled()
    {
        var (c, _, _, s) = Setup();
        Assert.Equal("", Brief.Added(c, new()));
        var picks = new ChatPicks();
        ChatContext.Add(picks, "entries/f3");
        var added = Brief.Added(c, picks);
        Assert.Contains("IDEAS: only possibilities. The GM has not chosen them.\n- FAR IDEA", added);
        Assert.DoesNotContain("HOME", added);
        Assert.DoesNotContain("CANON:", added);
        ChatContext.Add(picks, s.Key);
        added = Brief.Added(c, picks);
        Assert.Contains("It doesn't say what happened", added);
        Assert.Contains("GRIM TONE", added);
        Assert.Contains("SESSION NOTES", added);
    }

    [Fact]
    public void The_list_on_the_page_and_what_claude_is_told_always_match()
    {
        var (c, home, far, s) = Setup();
        string[] keys = [far.Key, s.Key, .. c.Entries.Select(e => e.Id), "threads/home#notes", "threads/far#notes"];
        var random = new Random(1);
        for (var n = 0; n < 300; n++)
        {
            var picks = new ChatPicks();
            for (var i = 0; i < 6; i++)
            {
                var key = keys[random.Next(keys.Length)];
                if (random.Next(2) == 0) ChatContext.Add(picks, key); else ChatContext.Remove(picks, [key]);
            }
            var shown = ChatContext.For(c, home, picks);
            var brief = Brief.Ideation(c, home, picks);
            foreach (var e in c.Entries) Assert.Equal(shown.Any(p => p.Entry == e), brief.Contains(e.Text));
            foreach (var t in c.Threads) Assert.Equal(shown.Any(p => p.Key == t.Key + "#notes"), brief.Contains(t.Body));
        }
    }

    [Fact]
    public void Everything_can_be_found_to_add_except_what_is_already_there()
    {
        var (c, home, _, _) = Setup();
        var shown = ChatContext.For(c, home);
        Assert.Equal(["entries/f2"], ChatContext.Options(c, shown, "far prep").Where(o => o.Label == "prepped").Select(o => o.Key));
        Assert.Contains(ChatContext.Options(c, shown, "retired"), o => o.Key == "entries/h4");
        Assert.Contains(ChatContext.Options(c, shown, "faraway"), o => o.Key == "threads/far");
        Assert.DoesNotContain(ChatContext.Options(c, shown, ""), o => o.Key is "entries/h1" or "threads/home");
    }

    [Fact]
    public void A_chat_about_an_entry_says_so_and_uses_the_new_wording_only()
    {
        var (c, home, _, _) = Setup();
        var note = Journal.Write(c, home, "Keep this part. Take that part.")!;
        Journal.Promote(c, home, note, 16, 31, FactState.Idea, anyway: true);
        var brief = Brief.Ideation(c, home, new() { Focus = note.Id });
        Assert.Contains("THE GM STARTED THIS CHAT TO TALK ABOUT\n[journal entry, unconfirmed] Keep this part.\n", brief);
        Assert.Contains("- Take that part.", brief);
        Assert.DoesNotContain("~~", brief);
    }

    [Fact]
    public void A_thread_can_have_several_chats_that_remember_their_picks()
    {
        var root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
        try
        {
            Assert.Empty(ChatLog.Extra(root, "thread-a"));
            var two = ChatLog.Start(root, "thread-a", "One", new() { Focus = "entries/x" });
            var three = ChatLog.Start(root, "thread-a", "Two", new());
            ChatLog.Start(root, "thread-ab", "Other", new());
            Assert.Equal(["thread-a~2", "thread-a~3"], [two, three]);
            var extra = ChatLog.Extra(root, "thread-a");
            Assert.Equal([("One", "entries/x"), ("Two", null)], extra.Select(x => (x.Chat.Title!, x.Chat.Picks.Focus)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("Short", "Short")]
    [InlineData("What if the bell rings by itself at dusk?", "What if the bell rings by…")]
    public void A_chat_is_named_after_its_first_words(string text, string title) => Assert.Equal(title, Links.ShortTitle(text));

    [Fact]
    public void Naming_a_page_brings_what_is_settled_or_planned_and_not_what_was_only_thought_about()
    {
        var (c, home, far, s) = Setup();
        var cloak = new CampaignThread { Key = "threads/cloak", Title = "Marsh Cloak", Type = ThreadType.Loot, Body = "CLOAK RULES", Links = [far.Key] };
        c.Threads.Add(cloak);
        var picks = new ChatPicks();
        Assert.Contains("- threads/far: Faraway [", Brief.Others(c, ""));
        Assert.Equal([far], ChatContext.Name(c, picks, "What would Faraway do?"));
        Assert.Empty(ChatContext.Name(c, picks, "Faraway again"));

        foreach (var brief in new[] { Brief.Ideation(c, home, picks), Brief.Added(c, picks) })
        {
            foreach (var part in new[] { "FAR SUMMARY", "FAR CANON", "FAR PREP", "Marsh Cloak", "CLOAK RULES" }) Assert.Contains(part, brief);
            foreach (var part in new[] { "FAR IDEA", "FAR JOURNAL", "FAR NOTES", "FAR RETIRED" }) Assert.DoesNotContain(part, brief);
            Assert.DoesNotContain("threads/far", Brief.Others(c, brief));
        }
        // What the GM takes out stays out, also when they name it again.
        ChatContext.Remove(picks, [far.Key]);
        ChatContext.Name(c, picks, "Faraway");
        Assert.DoesNotContain("FAR CANON", Brief.Added(c, picks));
    }

    private static JsonObject With(string name, string value) => new() { [name] = value };

    [Fact]
    public void An_ai_can_look_up_what_is_settled_or_planned_but_no_ideas_journals_or_dropped_facts()
    {
        var (c, _, far, s) = Setup();
        s.Scenes.Add(new() { Title = "The chamber", ReadAloud = "Empty cradles line the walls.", Beats = [new() { Text = "It hums", Happened = true }] });
        s.Recaps.Add(new() { Thread = far.Key, Text = "They broke the crystal." });
        far.Entries[0].Session = "s1";
        var picks = new ChatPicks();
        var look = new Lookups(c, picks);

        var page = look.Run("read_page", With("page", "faraway"));
        foreach (var part in new[] { "FAR SUMMARY", "FAR CANON", "FAR PREP" }) Assert.Contains(part, page);
        var found = look.Run("search", With("words", "far"));
        Assert.Contains("FAR CANON", found);
        foreach (var said in new[] { page, found })
        foreach (var part in new[] { "FAR IDEA", "FAR JOURNAL", "FAR NOTES", "FAR RETIRED" }) Assert.DoesNotContain(part, said);
        Assert.Contains("as it was planned", look.Run("search", With("words", "cradles in the chamber")));
        var session = look.Run("read_page", With("page", "s1"));
        foreach (var part in new[] { "FAR CANON", "Empty cradles", "[happened] It hums", "They broke the crystal." }) Assert.Contains(part, session);
        Assert.Equal("read Faraway", look.Say("read_page", With("page", "threads/far")));
        Assert.Contains("Nothing in the campaign", look.Run("search", With("words", "zeppelin")));
        Assert.Contains("No page", look.Run("read_page", null));
        Assert.Contains("no such tool", look.Run("delete", null));

        // Taken out of the chat is taken out of this too.
        ChatContext.Remove(picks, [far.Key]);
        Assert.Contains("left this page out", look.Run("read_page", With("page", "Faraway")));
        Assert.DoesNotContain("FAR", look.Run("search", With("words", "far canon")));
    }
}
