using CampaignLoom.Campaigns;
using CampaignLoom.Modules;
using CampaignLoom.Modules.Brainstorming;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.AtTheTable;
using CampaignLoom.Modules.Sessions.Debriefing;
using CampaignLoom.Modules.Sessions.Planning;
using Xunit;

namespace CampaignLoom.Tests;

/// <summary>
/// A test that uses the example campaign, from library/campaign-loom-example or the folder named in CAMPAIGN_LOOM_EXAMPLE. Without
/// it the test is skipped, and says so.
/// </summary>
public sealed class ExampleFactAttribute : FactAttribute
{
    public static readonly string? Folder = Find();

    public ExampleFactAttribute()
    {
        if (Folder is null) Skip = "The example campaign isn't here. Clone Lightheart54/campaign-loom-example into library/campaign-loom-example.";
    }

    private static string? Find()
    {
        if (Environment.GetEnvironmentVariable("CAMPAIGN_LOOM_EXAMPLE") is { Length: > 0 } set) return set;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Path.Combine(d.FullName, "library", "campaign-loom-example") is var here && File.Exists(Path.Combine(here, "campaign.md"))) return here;
        return null;
    }
}

/// <summary>Every test gets a copy of its own, so none can change the example or another test's copy.</summary>
public sealed class ExampleTests : IDisposable
{
    private readonly Throwaway? copy = ExampleFactAttribute.Folder is { } folder ? new(folder) : null;
    private readonly CampaignStore? store;

    public ExampleTests() => store = copy is null ? null : new(copy.Library);

    public void Dispose()
    {
        store?.Dispose();
        copy?.Dispose();
    }

    private Campaign Load() => store!.Load(copy!.Slug)!;

    [ExampleFact]
    public void It_can_start_at_a_point_where_there_is_something_to_try()
    {
        Session Last() => Load().Sessions.MaxBy(s => s.Number)!;
        Assert.False(StartingPoints.StartAt(store!, copy!.Slug, "nowhere"));
        Assert.True(StartingPoints.StartAt(store!, copy.Slug, "table"));
        Assert.Equal("run", Last().Step);
        Assert.NotEmpty(Last().Log);
        Assert.True(StartingPoints.StartAt(store!, copy.Slug, "debrief"));
        Assert.Equal("debrief", Last().Step);
        Assert.NotEmpty(Last().Items);
        Assert.True(StartingPoints.StartAt(store!, copy.Slug, "planning"));
        Assert.Equal(("interview", 0), (Last().Step, Last().Scenes.Count));
        Assert.Empty(Load().Errors);
    }

    [ExampleFact]
    public void It_can_be_read_and_nothing_in_it_leads_nowhere_by_accident()
    {
        var c = Load();
        Assert.Empty(c.Errors);
        Assert.Equal(["The Heron Inn"], Links.All(c).Where(l => l.Targets.Count != 1).Select(l => l.Target));

        var entries = c.Entries.Select(e => e.Id).ToHashSet();
        var scenes = c.Sessions.SelectMany(s => s.Scenes.Concat(s.SuggestedScenes)).ToList();
        Assert.All(c.Threads.SelectMany(t => t.Links).Concat(c.Topics.SelectMany(f => f.Pages)).Concat(c.Sessions.SelectMany(s => s.Picks).Select(p => p.Thread))
            .Concat(scenes.SelectMany(x => x.Cast).Select(x => x.Thread)), k => Assert.NotNull(c.Find(k)));
        Assert.All(c.Entries.SelectMany(e => e.DependsOn.Append(e.From).Append(e.Replaces)).OfType<string>().Concat(scenes.SelectMany(x => x.Secrets))
            .Concat(c.Sessions.SelectMany(s => s.Items).Select(i => i.Entry).OfType<string>()), id => Assert.Contains(id, entries));
    }

    [ExampleFact]
    public void It_shows_what_the_app_can_do()
    {
        var c = Load();
        Assert.All(FactState.All, state => Assert.Contains(c.Entries, e => e.State == state));
        Assert.All(ThreadType.Offered, type => Assert.Contains(c.Threads, t => t.Type == type));
        Assert.All(EntryKind.All, kind => Assert.Contains(c.Entries, e => e.Kind == kind));
        Assert.DoesNotContain(c.Threads, t => ThreadType.Former.Contains(t.Type));
        Assert.All(new[] { Outcome.Happened, Outcome.Changed, Outcome.NotYet, Outcome.Dropped }, o => Assert.Contains(c.Sessions.SelectMany(s => s.Items), i => i.Outcome == o));
        Assert.Contains(c.Entries, e => EntryPages.Of(c, e).Count > 1);
        Assert.Contains(c.Entries, e => e.Early);
        Assert.Contains(c.Entries, e => e.Shelved);
        Assert.Contains(c.Entries, e => e.Review);
        Assert.Contains(c.Entries, e => e.Settled && !e.KnownBy.Contains("party"));
        Assert.Contains(c.Entries, e => e.State is null && Journal.Became(c, e).Count > 0);
    }

    [ExampleFact]
    public void One_brainstorm_is_finished_and_the_other_has_things_to_organize()
    {
        var c = Load();
        Assert.Equal(c.Brainstorms.Count(b => b.Archived), c.Brainstorms.Count(b => !b.Archived));
        Assert.All(c.Brainstorms, b => Assert.Equal(["claude", "gm"], b.Entries.Select(e => e.Source).Distinct().Order()));
        Assert.All(c.Brainstorms, b => Assert.NotEmpty(Brainstorms.CameOut(c, b)));

        // By hand, it has a new character and an idea that is close to one that is already there.
        var plan = new Organizing();
        var part = c.Brainstorms.Single(b => !b.Archived).Entries.Single(e => e.Text.Contains("Wren"));
        const string words = "Maybe Wren took the oil, not Lisbet, and needs light to work at night.";
        var at = part.Text.IndexOf(words, StringComparison.Ordinal);
        Assert.Null(plan.Add(c, part, at, at + words.Length));
        Assert.Equal(FactState.Idea, Organizing.ExistingFor(c, plan.Things[0])?.State);
        Assert.Contains("threads/lisbet-carrow", plan.Things[0].On);
    }

    [ExampleFact]
    public void Its_next_session_can_be_run_and_debriefed()
    {
        var c = Load();
        var s = c.Sessions.MaxBy(x => x.Number)!;
        Assert.Equal("prep", s.Step);
        Assert.Null(Planner.Blocker(s));
        var secret = c.Entries.Single(e => e.Id == Table.Current(s)!.Secrets[0]);
        Table.Tap(c, s, secret, NoteKind.Revealed);
        Table.StartDebrief(c, s);
        Codifier.Apply(c, s);
        foreach (var p in c.Pages.ToList()) store!.Save(c, p);

        var again = Load();
        Assert.Empty(again.Errors);
        Assert.Equal((FactState.Canon, s.Id), (again.Entries.Single(e => e.Id == secret.Id).State, again.Entries.Single(e => e.Id == secret.Id).Session));
        // The change is in the copy only.
        Assert.Contains($"state: {FactState.Prepped}", File.ReadAllText(Path.Combine(ExampleFactAttribute.Folder!, secret.Id + ".md")));
    }
}

public sealed class ThrowawayTests
{
    [Fact]
    public void A_copy_leaves_out_history_and_chats_and_is_gone_afterwards()
    {
        var root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
        try
        {
            foreach (var file in new[] { "campaign.md", "threads/a.md", ".git/HEAD", ".studio/chats/a.json" })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, "g", file))!);
                File.WriteAllText(Path.Combine(root, "g", file), "# G\n");
            }
            string library;
            using (var copy = new Throwaway(Path.Combine(root, "g")))
            {
                library = copy.Library;
                Assert.Equal("g", copy.Slug);
                Assert.Equal(["campaign.md", "threads"], Directory.GetFileSystemEntries(Path.Combine(library, "g")).Select(Path.GetFileName).Order());
                File.WriteAllText(Path.Combine(library, "g", "threads", "a.md"), "changed");
            }
            Assert.False(Directory.Exists(library));
            Assert.Equal("# G\n", File.ReadAllText(Path.Combine(root, "g", "threads", "a.md")));
            Assert.Throws<DirectoryNotFoundException>(() => new Throwaway(Path.Combine(root, "nothing")));
        }
        finally { Directory.Delete(root, true); }
    }
}
