using FractalStories.Campaigns;
using FractalStories.Chat;
using Xunit;

namespace FractalStories.Tests;

public sealed class WorkspaceTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("fractal-stories").FullName;
    private readonly CampaignStore store;

    public WorkspaceTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "g", "threads"));
        Directory.CreateDirectory(Path.Combine(root, "g", "sessions"));
        foreach (var (file, title, type) in new[] { ("a", "The Bell", "thread"), ("b", "Bran", "npc"), ("c", "Bran's sheet", "stat-block") })
            File.WriteAllText(Path.Combine(root, "g", "threads", file + ".md"), $"---\ntype: {type}\ntitle: {title}\n---\n");
        File.WriteAllText(Path.Combine(root, "g", "sessions", "s1.md"), "---\ntype: session\nid: s1\ntitle: Session 1\nstep: prep\n---\nKeep these notes.\n");
        store = new CampaignStore(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    private Campaign Load() => store.Load("g")!;

    [Fact]
    public void Folders_survive_a_reload_and_a_page_is_only_ever_in_one()
    {
        var c = Load();
        c.Topics.AddRange([new() { Name = "One" }, new() { Name = "Two" }]);
        Assert.True(Topics.Move(c, "threads/a", "One"));
        Assert.True(Topics.Move(c, "threads/b", "Two"));
        Assert.True(Topics.Move(c, "threads/a", "Two", before: "threads/b"));
        Assert.False(Topics.Move(c, "threads/zz", "One"));
        Assert.True(store.SaveTopics(c));
        c = Load();
        Assert.Equal([0, 2], Topics.Own(c).Select(g => g.Pages.Count));
        Assert.Equal(["threads/a", "threads/b"], c.Topics[1].Pages);
        Assert.Empty(Topics.Loose(c, ThreadType.Story));
        Topics.Move(c, "threads/a", null);
        Assert.Single(Topics.Loose(c, ThreadType.Story));
        Assert.NotNull(Topics.NameProblem(c, "two"));
    }

    [Fact]
    public void Folders_that_could_not_be_read_are_never_written_over()
    {
        var path = Path.Combine(root, "g", "topics.md");
        File.WriteAllText(path, "---\nfolders: [oops\n---\n");
        var c = Load();
        Assert.Contains(c.Errors, e => e.StartsWith("topics.md"));
        Assert.False(store.SaveTopics(c));
        Assert.Contains("oops", File.ReadAllText(path));
    }

    [Fact]
    public void A_session_keeps_its_journal_scenes_log_and_notes()
    {
        var c = Load();
        var s = c.Sessions[0];
        Journal.Write(c, s, "A thought.");
        s.Scenes.Add(new() { Title = "Gate", Beats = [new() { Text = "It opens" }], Cast = [new() { Thread = "threads/b", Note = "By the gate" }] });
        Table.Mark(s, s.Scenes[0].Beats[0]);
        Assert.Equal("run", s.Step);
        store.Save(c, s);
        s = Load().Sessions[0];
        Assert.Equal("A thought.", Assert.Single(s.Entries).Text);
        Assert.True(s.Scenes[0].Beats[0].Happened);
        Assert.Equal(("It opens", NoteKind.Happened), (s.Log[0].Text, s.Log[0].Kind));
        Assert.Equal("Keep these notes.\n", s.Body);
        Table.Mark(s, s.Scenes[0].Beats[0]);
        Assert.Empty(s.Log);
    }

    [Fact]
    public void A_tap_that_lands_before_the_screen_has_caught_up_still_counts()
    {
        var c = Load();
        var s = c.Sessions[0];
        var secret = Entry.New(c, c.Threads[0], "The bell is hollow.", "gm", FactState.Prepped);
        s.Scenes.Add(new() { Title = "Gate", Beats = [new() { Text = "It opens" }, new() { Text = "It closes" }], Secrets = [secret.Id] });
        store.Save(c, c.Threads[0]);
        store.Save(c, s);
        // What is on the screen, and what the page has loaded since.
        var (shown, now) = (Load(), Load());
        var (old, live) = (shown.Sessions[0], now.Sessions[0]);

        Table.Mark(live, old.Scenes[0].Beats[1]);
        Assert.Equal([false, true], live.Scenes[0].Beats.Select(b => b.Happened));
        Table.Tap(now, live, shown.Entries.Single(e => e.Id == secret.Id), NoteKind.Hinted);
        Assert.Equal("threads/a", live.Log[1].Thread);
        store.Save(now, live);

        var later = Load().Sessions[0];
        Table.Remove(later, live.Log[0]);
        Assert.Equal(NoteKind.Hinted, Assert.Single(later.Log).Kind);
        Assert.All(later.Scenes[0].Beats, b => Assert.False(b.Happened));
        Table.Mark(later, new() { Text = "Gone from the plan" });
        Assert.Single(later.Log);
    }

    [Fact]
    public void What_is_marked_at_the_table_is_never_canon_until_the_debrief()
    {
        var c = Load();
        var (s, t) = (c.Sessions[0], c.Threads[0]);
        var secret = Entry.New(c, t, "The bell is hollow.", "gm", FactState.Prepped);
        s.Scenes.Add(new() { Title = "Gate", Secrets = [secret.Id] });
        Table.Tap(c, s, secret, NoteKind.Hinted);
        Table.Tap(c, s, secret, NoteKind.Revealed);
        Assert.Equal((FactState.Prepped, 0), (secret.State!, secret.KnownBy.Count));
        Assert.Contains("[revealed] The bell is hollow.", Brief.AtTable(c, s, null));

        Table.StartDebrief(c, s);
        Table.StartDebrief(c, s);
        var item = Assert.Single(s.Items);
        Assert.Equal((secret.Id, Outcome.Happened, "debrief"), (item.Entry, item.Outcome, s.Step));
        Assert.Equal(FactState.Prepped, secret.State);
        s.Recaps.Add(new() { Thread = t.Key, Text = "They cracked it open." });
        Codifier.Apply(c, s);
        Assert.True(secret.Settled);
        Assert.Contains("party", secret.KnownBy);
        Assert.Equal("s1", Assert.Single(t.Entries, e => e.State is null).Session);
    }

    [Fact]
    public void Connections_say_which_way_and_why()
    {
        var c = Load();
        var (bell, bran, sheet) = (c.Threads[0], c.Threads[1], c.Threads[2]);
        Entry.New(c, bell, "Bran heard it.", "gm", FactState.Idea);
        Assert.Contains("name comes up", Assert.Single(Connections.Recommended(c, bell, [])).Why);
        Journal.Write(c, bell, "Ask [[Bran]] about it.");
        var m = Assert.Single(Connections.Mentioned(c, bell, DateTime.Now));
        Assert.True(m is { Out: true, In: false, Why: "In today's entry" });
        Assert.True(Assert.Single(Connections.Mentioned(c, bran, DateTime.Now)) is { Out: false, In: true });
        ThreadEditor.Link(bran, sheet.Key);
        Assert.Equal(sheet, Table.StatBlock(c, bran));
        Assert.Equal("Both are linked with Bran.", Assert.Single(Connections.Recommended(c, bell, [])).Why);
        Assert.Equal("Because.", Connections.Recommended(c, bell, [(sheet.Key, "Because."), ("threads/gone", "x")])[0].Why);
        Assert.DoesNotContain("threads/c", Brief.Interview(c, c.Sessions[0]));
    }

    [Fact]
    public void Scenes_from_claude_use_only_pages_and_secrets_that_exist()
    {
        var c = Load();
        var secret = Entry.New(c, c.Threads[0], "Hollow.", "gm", FactState.Working);
        var scenes = Proposals.Scenes(c, $$"""[{"title":"Gate","beats":["x",""],"cast":[{"thread":"threads/b"},{"thread":"threads/no"}],"secrets":["{{secret.Id}}","entries/no"]},{"title":" "}]""");
        var s = Assert.Single(scenes);
        Assert.Equal((1, 1, 1), (s.Beats.Count, s.Cast.Count, s.Secrets.Count));
        Assert.Empty(Proposals.Scenes(c, "nonsense"));
    }

    [Theory]
    [InlineData("FIT: explain\n\nIt could.", "explain", "It could.")]
    [InlineData("`FIT: breaks`\nNo.", "breaks", "No.")]
    [InlineData("FIT: maybe\nHm.", null, "FIT: maybe\nHm."), InlineData("It fits.", null, "It fits.")]
    public void A_verdict_is_read_only_when_it_is_one(string reply, string? fit, string text) => Assert.Equal((fit, text), Proposals.Fit(reply));

    [Fact]
    public void Only_real_pictures_are_kept_and_nothing_outside_the_folder_is_served()
    {
        var c = Load();
        Assert.Null(Images.Save(c, "<svg onload=x>"u8.ToArray()));
        var text = Images.Save(c, [0x89, 0x50, 0x4E, 0x47, 1, 2])!;
        var name = text["![](images/".Length..^1];
        Assert.NotNull(Images.Find(c, name));
        foreach (var bad in new[] { "../topics.md", "..\\threads\\a.md", "a.md", "../images/" + name }) Assert.Null(Images.Find(c, bad));
        Assert.Contains($"src=\"/image/g/{name}\"", Links.Html(c, text, (_, _) => ""));
        Assert.Equal("See (an image)", Links.Plain("See " + text));
    }
}
