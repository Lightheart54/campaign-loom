using System.Diagnostics;
using FractalStories.Campaigns;
using Xunit;

namespace FractalStories.Tests;

/// <summary>A repository on disk stands in for the example on GitHub, so nothing here needs the internet.</summary>
public sealed class NewCampaignTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("gmnew").FullName;
    private readonly CampaignStore store;
    private readonly Sync sync;
    private string Library => Path.Combine(root, "library");
    private string Example => Path.Combine(root, "example");

    public NewCampaignTests()
    {
        Directory.CreateDirectory(Path.Combine(Example, "threads"));
        File.WriteAllText(Path.Combine(Example, "campaign.md"), "# The Empty Ferry\n\nWords below the name.\n");
        File.WriteAllText(Path.Combine(Example, "threads", "cass.md"), "---\ntitle: Cass\n---\nNotes.\n");
        Run(Example, "init", "-q", "-b", "main");
        Run(Example, "add", "-A");
        Run(Example, "-c", "user.name=E", "-c", "user.email=e@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "The example's own history");
        store = new CampaignStore(Library);
        sync = new Sync(store);
    }

    public void Dispose()
    {
        store.Dispose();
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    private NewCampaigns Maker(string? example = null, bool available = true) => new(store, sync, Library, example ?? new Uri(Example).AbsoluteUri, available);
    private string[] InLibrary() => Directory.GetFileSystemEntries(Library).Select(p => Path.GetFileName(p)).Order().ToArray();

    private static string Run(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var errors = p.StandardError.ReadToEndAsync();
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, errors.Result);
        return text.Trim();
    }

    [Fact]
    public void An_empty_campaign_has_its_name_and_a_repository_of_its_own()
    {
        var made = Maker().Create("  The Gran's   Vale ", false);
        Assert.Equal(("the-grans-vale", null), (made.Slug, made.Problem));
        Assert.Equal(["the-grans-vale"], InLibrary());
        var c = Assert.Single(store.List());
        Assert.Equal("The Gran's Vale", c.Name);
        Assert.Empty(c.Errors);
        sync.Look(c, false);
        var state = sync.Last(c)!;
        Assert.Null(state.Blocked);
        Assert.True(state.OnlyHere);
        Assert.Contains(".studio/", File.ReadAllText(Path.Combine(c.Folder, ".gitignore")));
    }

    [Fact]
    public void A_copy_of_the_example_is_the_gms_own()
    {
        var made = Maker().Create("Practice", true);
        Assert.Null(made.Problem);
        var c = store.Load("practice")!;
        Assert.Equal("Practice", c.Name);
        Assert.Equal("Cass", Assert.Single(c.Threads).Title);
        Assert.Equal("# Practice\n\nWords below the name.\n", File.ReadAllText(Path.Combine(c.Folder, "campaign.md")));
        // Nothing leads back to the example, so a sync can never try to send to it.
        Assert.Equal("", Run(c.Folder, "remote"));
        Assert.DoesNotContain("own history", Run(c.Folder, "log", "--all", "--format=%s"));
        Assert.Equal("# The Empty Ferry", File.ReadLines(Path.Combine(Example, "campaign.md")).First());
    }

    [Fact]
    public void The_first_snapshot_holds_everything_or_the_gm_is_told()
    {
        var made = Maker().Create("Practice", true);
        var folder = Path.Combine(Library, "practice");
        // Not every PC that runs the tests has a name set for Git.
        if (made.Note is not null) { Assert.Contains("snapshot wasn't saved", made.Note); return; }
        Assert.Equal("", Run(folder, "status", "--porcelain"));
        Assert.Equal("Start from The Empty Ferry", Run(folder, "log", "--format=%s"));
    }

    [Theory]
    [InlineData("Winter Vale")]
    [InlineData("WINTER vale!")]
    public void A_folder_that_is_already_there_is_never_written_to(string name)
    {
        var folder = Path.Combine(Library, "winter-vale");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "mine.txt"), "mine");
        Assert.NotNull(Maker().Refuse(name));
        Assert.Contains("already a folder", Maker().Create(name, false).Problem);
        Assert.Equal(["mine.txt"], Directory.GetFileSystemEntries(folder).Select(p => Path.GetFileName(p)));
    }

    [Fact]
    public void A_failed_download_leaves_nothing_behind()
    {
        var made = Maker(new Uri(Path.Combine(root, "nowhere")).AbsoluteUri).Create("Practice", true);
        Assert.Null(made.Slug);
        Assert.Contains("couldn't be downloaded", made.Problem);
        Assert.Empty(InLibrary());
    }

    [Fact]
    public void An_unfinished_campaign_is_never_listed_and_is_cleared_out()
    {
        Directory.CreateDirectory(Path.Combine(Library, ".new-old"));
        Assert.Empty(store.List());
        Assert.Null(store.Load(".new-old"));
        Maker().Create("Next", false);
        Assert.Equal(["next"], InLibrary());
    }

    [Theory]
    [InlineData("../../Outside", "outside")]
    [InlineData("Con", "con-1")]
    [InlineData("冬の谷", "campaign")]
    public void Any_name_gets_a_safe_folder(string name, string folder)
    {
        Assert.Equal(folder, Maker().Create(name, false).Slug);
        Assert.Equal(name, store.Load(folder)!.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_name_is_needed(string name) => Assert.NotNull(Maker().Create(name, false).Problem);

    [Fact]
    public void A_throwaway_copy_makes_no_campaigns()
    {
        Assert.NotNull(Maker(available: false).Create("Next", false).Problem);
        Assert.Empty(InLibrary());
    }
}
