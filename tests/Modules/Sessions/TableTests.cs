using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.AtTheTable;
using CampaignLoom.Modules.Sessions.Debriefing;
using CampaignLoom.Modules.Sessions.Planning;
using Xunit;

namespace CampaignLoom.Tests.Modules.Sessions;

public sealed class TableTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private readonly CampaignStore store;

    public TableTests()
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
        Assert.Contains("[revealed] The bell is hollow.", SessionBrief.AtTable(c, s, null));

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
    public void Scenes_from_claude_use_only_pages_and_secrets_that_exist()
    {
        var c = Load();
        var secret = Entry.New(c, c.Threads[0], "Hollow.", "gm", FactState.Working);
        var scenes = PlanProposals.Scenes(c, $$"""[{"title":"Gate","beats":["x",""],"cast":[{"thread":"threads/b"},{"thread":"threads/no"}],"secrets":["{{secret.Id}}","entries/no"]},{"title":" "}]""");
        var s = Assert.Single(scenes);
        Assert.Equal((1, 1, 1), (s.Beats.Count, s.Cast.Count, s.Secrets.Count));
        Assert.Empty(PlanProposals.Scenes(c, "nonsense"));
    }
}
