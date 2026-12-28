using CampaignLoom.Campaigns;
using CampaignLoom.Components;
using CampaignLoom.Modules.Sessions.AtTheTable;
using CampaignLoom.Modules.Sessions.Debriefing;
using Xunit;

namespace CampaignLoom.Tests;

/// <summary>Two pages, or a page and another program, can have the same file open. The second one to save must not undo the first.</summary>
public sealed class SavingTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private readonly CampaignStore store;

    public SavingTests()
    {
        foreach (var kind in new[] { "threads", "sessions", "entries" }) Directory.CreateDirectory(Path.Combine(root, "game", kind));
        Put("campaign", "---\nformat: 3\n---\n# Game\n");
        Put("threads/a", "---\ntitle: A\n---\nNotes.\n");
        Put("threads/b", "---\ntitle: B\n---\n");
        Put("sessions/s1", "---\nid: s1\ntitle: One\nstep: run\n---\n");
        Put("entries/idea", "---\ntype: entry\non: [threads/a]\nstate: idea\n---\nAn idea.\n");
        Put("entries/played", "---\ntype: entry\non: [threads/a]\nstate: canon\nsession: s1\n---\nIt happened.\n");
        store = new(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    private string At(string key) => Path.Combine(root, "game", key + ".md");
    private void Put(string key, string text) => File.WriteAllText(At(key), text);
    private Campaign Load() => store.Load("game")!;
    private static Entry Find(Campaign c, string name) => c.Entries.Single(e => e.Name == name);

    [Fact]
    public void A_note_saved_elsewhere_is_not_lost()
    {
        var (first, second) = (Load(), Load());
        Table.Note(first.Sessions[0], "First.");
        store.Save(first, first.Sessions[0]);
        Table.Note(second.Sessions[0], "Second.");
        var told = 0;
        store.Changed += () => told++;
        Assert.Throws<ChangedElsewhereException>(() => store.Save(second, second.Sessions[0]));
        Assert.True(told > 0);
        Assert.Equal("First.", Assert.Single(Load().Sessions[0].Log).Text);

        // The page that did save can go on.
        Table.Note(first.Sessions[0], "Third.");
        store.Save(first, first.Sessions[0]);
        Assert.Equal(2, Load().Sessions[0].Log.Count);
    }

    [Fact]
    public void An_entry_changed_or_removed_elsewhere_is_left_alone()
    {
        var c = Load();
        var text = File.ReadAllText(At("entries/idea")).Replace("An idea.", "A better idea.");
        Put("entries/idea", text);
        Find(c, "idea").Text = "Mine.";
        Assert.Throws<ChangedElsewhereException>(() => store.Save(c, c.Threads[0]));
        Assert.Equal(text, File.ReadAllText(At("entries/idea")));

        c = Load();
        File.Delete(At("entries/idea"));
        Find(c, "idea").Text = "Mine.";
        Assert.Throws<ChangedElsewhereException>(() => store.Save(c, c.Threads[0]));
        Assert.False(File.Exists(At("entries/idea")));
    }

    [Fact]
    public void Several_pages_are_saved_together_or_not_at_all()
    {
        var c = Load();
        Put("threads/b", "---\ntitle: Bee\n---\n");
        (c.Threads[0].Title, c.Threads[1].Title) = ("Changed", "Changed too");
        Assert.Throws<ChangedElsewhereException>(() => store.Save(c, c.Threads[0], c.Threads[1]));
        Assert.Equal(["A", "Bee"], Load().Threads.Select(t => t.Title));
    }

    [Fact]
    public void What_was_not_changed_here_does_not_stand_in_the_way()
    {
        var c = Load();
        // The page's own fields, its notes and another entry are all newer. Only the idea is changed here.
        Put("threads/a", "---\ntitle: Renamed\n---\nNewer notes.\n");
        Put("entries/played", File.ReadAllText(At("entries/played")).Replace("It happened.", "It [[Really|happened]]."));
        Find(c, "idea").Text = "Mine.";
        store.Save(c, c.Threads[0]);
        var now = Load();
        Assert.Equal(("Renamed", "Newer notes.\n", "Mine."), (now.Threads[0].Title, now.Threads[0].Body, Find(now, "idea").Text));
        Assert.Contains("Really", Find(now, "played").Text);
    }

    [Fact]
    public void A_file_with_windows_line_endings_can_be_saved()
    {
        Put("threads/a", "---\r\ntitle: A\r\n---\r\nNotes.\r\n");
        Put("entries/idea", File.ReadAllText(At("entries/idea")).Replace("\n", "\r\n"));
        var c = Load();
        (c.Threads[0].Title, Find(c, "idea").Text) = ("New", "Mine.");
        store.Save(c, c.Threads[0]);
        Assert.Equal(("New", "Mine."), (Load().Threads[0].Title, Find(Load(), "idea").Text));
    }

    [Fact]
    public void Folders_changed_elsewhere_are_left_alone()
    {
        var (first, second) = (Load(), Load());
        first.Topics.Add(new() { Name = "First" });
        Assert.True(store.SaveTopics(first));
        second.Topics.Add(new() { Name = "Second" });
        Assert.Throws<ChangedElsewhereException>(() => store.SaveTopics(second));
        Assert.Equal("First", Assert.Single(Load().Topics).Name);
        first.Topics.Add(new() { Name = "Third" });
        Assert.True(store.SaveTopics(first));
    }

    [Fact]
    public void A_screen_says_what_was_not_saved_until_something_is()
    {
        var saver = new Saver(store);
        var c = Load();
        Put("threads/a", "---\ntitle: Renamed\n---\n");
        c.Threads[0].Title = "Mine";
        Assert.False(saver.Save(c, c.Threads[0]));
        Assert.Contains("threads/a.md was changed somewhere else", saver.Problem);
        c = Load();
        c.Threads[0].Title = "Mine";
        Assert.True(saver.Save(c, c.Threads[0]));
        Assert.Null(saver.Problem);
    }

    [Fact]
    public void Only_a_debrief_makes_something_canon_that_happened_in_play()
    {
        var c = Load();
        Entry.New(c, c.Threads[0], "Invented.", "claude", FactState.Canon);
        Assert.Throws<InvalidDataException>(() => store.Save(c, c.Threads[0]));
        c = Load();
        Find(c, "idea").State = FactState.Canon;
        Assert.Throws<InvalidDataException>(() => store.Save(c, c.Threads[0]));
        Assert.Equal(FactState.Idea, Find(Load(), "idea").State);

        // The GM can mark it before play. It stays flagged.
        c = Load();
        ThreadEditor.SetState(c, c.Threads[0], Find(c, "idea"), FactState.Canon);
        store.Save(c, c.Threads[0]);
        Assert.True(Find(Load(), "idea").Early);

        c = Load();
        c.Sessions[0].Items.Add(new() { Id = "i1", Thread = "threads/a", Entry = "entries/idea", Text = "An idea.", Outcome = Outcome.Happened });
        var result = Codifier.Apply(c, c.Sessions[0]);
        store.Save(c, [.. result.Threads, c.Sessions[0]]);
        Assert.True(Find(Load(), "idea").Settled);
    }

    [Fact]
    public void Only_a_debrief_takes_back_what_play_established()
    {
        foreach (var change in new Action<Entry>[] { e => e.State = FactState.Idea, e => e.Early = true, e => e.State = FactState.Retired })
        {
            var c = Load();
            change(Find(c, "played"));
            Assert.Throws<InvalidDataException>(() => store.Save(c, c.Threads[0]));
        }
        // Links in it can still follow a page that got another name.
        var kept = Load();
        Find(kept, "played").Text = "It [[B|happened]].";
        store.Save(kept, kept.Threads[0]);

        var d = Load();
        d.Sessions[0].Items.Add(new() { Id = "i1", Thread = "threads/a", Entry = "entries/played", Text = "It happened.", Outcome = Outcome.Changed, Actual = "It nearly happened." });
        var result = Codifier.Apply(d, d.Sessions[0]);
        store.Save(d, [.. result.Threads, d.Sessions[0]]);
        Assert.Equal(FactState.Retired, Find(Load(), "played").State);
    }
}
