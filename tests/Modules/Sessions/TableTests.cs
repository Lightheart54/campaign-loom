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

    [Fact]
    public void What_the_session_uses_is_apart_from_the_rest_of_the_campaign()
    {
        File.WriteAllText(Path.Combine(root, "g", "threads", "cloak.md"), "---\ntype: loot\ntitle: Cloak\n---\n");
        File.WriteAllText(Path.Combine(root, "g", "threads", "axe.md"), "---\ntype: loot\ntitle: Axe\n---\n");
        Directory.CreateDirectory(Path.Combine(root, "g", "entries"));
        foreach (var (file, on) in new[] { ("hound", "threads/b"), ("wolf", "threads/a") })
            File.WriteAllText(Path.Combine(root, "g", "entries", file + ".md"), $"---\ntype: entry\non: [{on}]\nkind: stat-block\ntitle: {file}\n---\nAC 13\n");
        var c = Load();
        var s = c.Sessions[0];
        s.Scenes.Add(new() { Title = "Gate", Cast = [new() { Thread = "threads/b" }, new() { Thread = "entries/hound" }, new() { Thread = "threads/cloak" }] });

        var loot = Table.List(c, s, [ThreadType.Loot], []);
        Assert.Equal(("Cloak", "Axe"), (Assert.Single(loot.Here).Title, Assert.Single(loot.Rest).Title));
        var creatures = Table.List(c, s, [], [EntryKind.StatBlock]);
        Assert.Equal(("hound", "wolf"), (Assert.Single(creatures.Here).Title, Assert.Single(creatures.Rest).Title));
        Assert.Equal([Table.People, Table.Items, Table.Creatures], Table.Parts(c, s.Scenes[0]).Select(p => p.Part));
        Assert.Equal("Gate", Assert.Single(Table.ScenesWith(c, s, loot.Here[0])).Title);
        // A thread the GM picked brings what is on it.
        Planner.Choose(s, "threads/a", PickState.Picked);
        Assert.Equal(2, Table.List(c, s, [], [EntryKind.StatBlock]).Here.Count);
    }

    [Fact]
    public void A_new_draft_leaves_the_others_waiting()
    {
        var s = new Session { SuggestedScenes = [new() { Title = "The gate" }, new() { Title = "Camp", ReadAloud = "Old" }] };
        PlanProposals.AddDrafts(s, [new Scene { Title = "camp", ReadAloud = "New" }, new() { Title = "Road" }]);
        Assert.Equal(["The gate", "camp", "Road"], s.SuggestedScenes.Select(x => x.Title));
        Assert.Equal("New", s.SuggestedScenes[1].ReadAloud);
        var c = Load();
        c.Sessions[0].SuggestedScenes.AddRange(s.SuggestedScenes);
        Assert.Contains("DRAFTS WAITING", SessionBrief.Prep(c, c.Sessions[0]));
    }

    [Fact]
    public void A_drafted_item_or_creature_is_nothing_in_the_campaign_until_the_gm_uses_it()
    {
        const string block = """[{"title":"Gate","beats":["x"]},{"make":"item","title":"Marsh Cloak","scene":"gate","note":"For Bran","text":"Advantage in reeds."},{"make":"creature","title":"Tide Wolf","scene":"Gate","note":"3, on the wall","text":"**AC** 12"},{"make":"castle","title":"No","text":"No"}]""";
        var c = Load();
        var s = c.Sessions[0];
        s.Scenes.AddRange(PlanProposals.Scenes(c, block));
        PlanProposals.AddDrafts(s, PlanProposals.Things(block));
        store.Save(c, s);

        c = Load();
        s = c.Sessions[0];
        Assert.Equal("Gate", Assert.Single(s.Scenes).Title);
        Assert.Equal(["Marsh Cloak", "Tide Wolf"], s.SuggestedThings.Select(d => d.Title));
        Assert.DoesNotContain(c.Threads, t => t.Title == "Marsh Cloak");
        foreach (var d in s.SuggestedThings.ToList()) store.Save(c, PlanProposals.Use(c, s, d, "Gemma"), s);

        c = Load();
        s = c.Sessions[0];
        Assert.Empty(s.SuggestedThings);
        Assert.Equal([Table.Items, Table.Creatures], Table.Parts(c, s.Scenes[0]).Select(p => p.Part));
        var cloak = c.Threads.Single(t => t.Title == "Marsh Cloak").Entries[0];
        Assert.Equal((FactState.Prepped, "claude", "Gemma"), (cloak.State, cloak.Source, cloak.Ai));
        Assert.Equal("3, on the wall", s.Scenes[0].Cast[1].Note);
        var brief = SessionBrief.AtTable(c, s, null);
        Assert.Contains("Advantage in reeds.", brief);
        Assert.Contains("**AC** 12", brief);
    }
}
