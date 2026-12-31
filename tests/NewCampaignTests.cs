using System.Diagnostics;
using CampaignLoom.Campaigns;
using CampaignLoom.Tests.Modules.GitHub;
using CampaignLoom.Modules.GitHub;
using Xunit;

namespace CampaignLoom.Tests;

/// <summary>A repository on disk stands in for the example on GitHub, so nothing here needs the internet.</summary>
public sealed class NewCampaignTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("gmnew").FullName;
    private readonly CampaignStore store;
    private readonly Saves saves;
    private readonly Sync sync;
    private string Library => Path.Combine(root, "library");
    private string Example => Path.Combine(root, "example");

    public NewCampaignTests()
    {
        Directory.CreateDirectory(Path.Combine(Example, "threads"));
        File.WriteAllText(Path.Combine(Example, "campaign.md"), "# The Empty Ferry\n\nWords below the name.\n");
        File.WriteAllText(Path.Combine(Example, ".gitignore"), ".studio/\n");
        File.WriteAllText(Path.Combine(Example, "threads", "cass.md"), "---\ntitle: Cass\n---\nNotes.\n");
        Run(Example, "init", "-q", "-b", "main");
        Run(Example, "add", "-A");
        Run(Example, "-c", "user.name=E", "-c", "user.email=e@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "The example's own history");
        store = new CampaignStore(Library);
        (saves, sync) = Together.With(store);
    }

    public void Dispose()
    {
        store.Dispose();
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    private NewCampaigns Maker(string? example = null, bool available = true, string? app = null) =>
        new(store, saves, Library, example ?? new Uri(Example).AbsoluteUri, available, app is null ? null : Version.Parse(app));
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
        Assert.Equal("---\nformat: 3\n---\n# The Gran's Vale\n", File.ReadAllText(Path.Combine(c.Folder, "campaign.md")));
        Assert.Empty(c.Errors);
        saves.Look(c, false);
        var state = saves.Last(c)!;
        Assert.Null(state.Blocked);
        Assert.True(state.OnlyHere);
        Assert.Contains(".studio/", File.ReadAllText(Path.Combine(c.Folder, ".gitignore")));
    }

    [Theory]
    [InlineData("0.1.0", "for 0.1.0")]
    [InlineData("0.1.9", "for 0.1.0")]
    [InlineData("0.2.0.0", "for 0.2.0")]
    [InlineData("0.10.1", "for 0.10.0")]
    [InlineData("0.0.9", "newest")]
    public void The_example_is_the_one_for_this_version_of_the_app(string app, string expected)
    {
        foreach (var version in new[] { "0.1.0", "0.2.0", "0.10.0", null })
        {
            File.WriteAllText(Path.Combine(Example, "made.md"), version is null ? "newest" : $"for {version}");
            Run(Example, "add", "-A");
            Run(Example, "-c", "user.name=E", "-c", "user.email=e@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qm", "Next");
            if (version is not null) Run(Example, "-c", "user.name=E", "-c", "user.email=e@example.invalid", "tag", "-a", "-m", version, $"v{version}");
        }
        Run(Example, "tag", "v0.1.0-draft");
        Run(Example, "tag", "later");
        var made = Maker(app: app).Create("Practice", true);
        Assert.Null(made.Problem);
        Assert.Equal(expected, File.ReadAllText(Path.Combine(Library, "practice", "made.md")));
    }

    [Fact]
    public void A_copy_of_the_example_is_the_gms_own()
    {
        var made = Maker().Create("Practice", true);
        Assert.Null(made.Problem);
        var c = store.Load("practice")!;
        Assert.Equal("Practice", c.Name);
        Assert.Equal("Cass", Assert.Single(c.Threads).Title);
        Assert.Equal("---\nformat: 3\n---\n# Practice\n\nWords below the name.\n", File.ReadAllText(Path.Combine(c.Folder, "campaign.md")));
        // Nothing leads back to the example, so a saves can never try to send to it.
        Assert.Equal("", Run(c.Folder, "remote"));
        Assert.DoesNotContain("own history", Run(c.Folder, "log", "--all", "--format=%s"));
        Assert.Equal("# The Empty Ferry", File.ReadLines(Path.Combine(Example, "campaign.md")).First());
    }

    [Fact]
    public void The_first_snapshot_holds_everything()
    {
        var made = Maker().Create("Practice", true);
        var folder = Path.Combine(Library, "practice");
        Assert.Null(made.Note);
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
    public void A_copy_keeps_the_examples_format_and_one_that_is_too_new_isnt_made()
    {
        File.WriteAllText(Path.Combine(Example, "campaign.md"), "---\n# A comment\nformat: 3\n---\n# The Empty Ferry\n");
        Run(Example, "-c", "user.name=E", "-c", "user.email=e@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qam", "Number");
        Assert.Null(Maker().Create("Practice", true).Problem);
        Assert.Equal("---\n# A comment\nformat: 3\n---\n# Practice\n", File.ReadAllText(Path.Combine(Library, "practice", "campaign.md")));

        File.WriteAllText(Path.Combine(Example, "campaign.md"), $"---\nformat: {CampaignStore.Format + 1}\n---\n# The Empty Ferry\n");
        Run(Example, "-c", "user.name=E", "-c", "user.email=e@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qam", "Newer");
        Assert.Contains("newer version", Maker().Create("Another", true).Problem);
        Assert.Equal(["practice"], InLibrary());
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
    [Trait(Also.On, Also.Windows)]
    public void Any_name_gets_a_safe_folder(string name, string folder)
    {
        Assert.Equal(folder, Maker().Create(name, false).Slug);
        Assert.Equal(name, store.Load(folder)!.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_name_is_needed(string name) => Assert.NotNull(Maker().Create(name, false).Problem);

    /// <summary>A campaign that is completely in a repository on disk, which stands in for GitHub.</summary>
    [Fact]
    public void What_is_on_github_is_not_taken_for_granted_while_github_is_turned_off()
    {
        var c = Synced();
        Assert.True(saves.Weigh(c).Safe);
        var alone = new Saves(store).Weigh(c);
        Assert.False(alone.Safe);
        Assert.Contains("turned off", alone.Unsure);
    }

    private Campaign Synced()
    {
        var c = store.Load(Maker().Create("Winter Vale", false).Slug!)!;
        Run(c.Folder, "config", "user.name", "E");
        Run(c.Folder, "config", "user.email", "e@example.invalid");
        Run(root, "init", "-q", "--bare", "-b", "main", "online.git");
        Run(c.Folder, "remote", "add", "origin", Path.Combine(root, "online.git"));
        Assert.Null(sync.Run(c).Problem);
        return c;
    }

    [Fact]
    [Trait(Also.On, Also.Windows)]
    public void Deleting_takes_the_whole_folder_and_nothing_on_github()
    {
        var c = Synced();
        new Chat.ChatLog().Save(c.Folder, "one");
        var there = Run(Path.Combine(root, "online.git"), "rev-parse", "main");
        var copy = saves.Weigh(c);
        Assert.Equal((true, 1), (copy.Safe, copy.Chats));
        var told = 0;
        store.Changed += () => told++;
        Assert.Equal(new(null), Maker().Delete(c, copy));
        Assert.Empty(InLibrary());
        Assert.True(told > 0);
        Assert.Equal(there, Run(Path.Combine(root, "online.git"), "rev-parse", "main"));

        // A page that is still open must not bring the folder back.
        new Chat.ChatLog().Save(c.Folder, "one");
        Remembered.SaveFlipped(c, ["x"]);
        Assert.Empty(InLibrary());
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("new")]
    [InlineData("snapshot")]
    [InlineData("branch")]
    [InlineData("stash")]
    [InlineData("ignored")]
    [InlineData("offline")]
    [InlineData("only here")]
    [InlineData("merge")]
    [InlineData("no repository")]
    public void Anything_that_is_only_on_this_PC_is_never_called_safe(string what)
    {
        var c = Synced();
        var file = Path.Combine(c.Folder, "campaign.md");
        void Edit() => File.AppendAllText(file, "\nMore.\n");
        switch (what)
        {
            case "edit": Edit(); break;
            case "new": File.WriteAllText(Path.Combine(c.Folder, "extra.txt"), "x"); break;
            case "snapshot": Edit(); Assert.Null(saves.Snapshot(c, null)); break;
            case "branch": Run(c.Folder, "checkout", "-q", "-b", "side"); Edit(); Run(c.Folder, "commit", "-qam", "Side"); Run(c.Folder, "checkout", "-q", "main"); break;
            case "stash": Edit(); Run(c.Folder, "stash", "-q"); break;
            case "ignored": File.AppendAllText(Path.Combine(c.Folder, ".gitignore"), "private/\n"); Assert.Null(sync.Run(c).Problem);
                Directory.CreateDirectory(Path.Combine(c.Folder, "private")); File.WriteAllText(Path.Combine(c.Folder, "private", "a.txt"), "x"); break;
            case "offline": Run(c.Folder, "remote", "set-url", "origin", Path.Combine(root, "nowhere")); break;
            case "only here": Run(c.Folder, "remote", "remove", "origin"); break;
            case "merge": File.WriteAllText(Path.Combine(c.Folder, ".git", "MERGE_HEAD"), ""); break;
            default: Directory.Move(Path.Combine(c.Folder, ".git"), Path.Combine(root, "git-aside")); break;
        }
        var copy = saves.Weigh(c);
        Assert.False(copy.Safe);
        // The GM can still decide to delete it.
        Assert.Equal(new(null), Maker().Delete(c, copy));
        Assert.Empty(InLibrary());
    }

    [Fact]
    public void A_campaign_that_changed_after_the_check_is_kept()
    {
        var c = Synced();
        var copy = saves.Weigh(c);
        File.WriteAllText(Path.Combine(c.Folder, "extra.txt"), "x");
        Assert.Contains("nothing was deleted", Maker().Delete(c, copy).Problem);
        File.Delete(Path.Combine(c.Folder, "extra.txt"));
        Run(c.Folder, "remote", "set-url", "origin", Path.Combine(root, "nowhere"));
        Assert.Contains("nothing was deleted", Maker().Delete(c, copy).Problem);
        Assert.Contains("throwaway", Maker(available: false).Delete(c, copy).Problem);
        Assert.Equal(["winter-vale"], InLibrary());
    }

    [Fact]
    [Trait(Also.On, Also.Windows), Trait(Also.On, Also.Mac)]
    public void Deleting_never_follows_a_link_out_of_the_campaign()
    {
        var c = Synced();
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "mine.txt"), "mine");
        try { Directory.CreateSymbolicLink(Path.Combine(c.Folder, "link"), outside); }
        // Windows allows this only in developer mode.
        catch (IOException) { return; }
        Assert.Equal(new(null), Maker().Delete(c, saves.Weigh(c)));
        Assert.True(File.Exists(Path.Combine(outside, "mine.txt")));
        Directory.CreateSymbolicLink(Path.Combine(Library, "linked"), outside);
        var linked = store.Load("linked")!;
        Assert.Contains("is a link", Maker().Delete(linked, saves.Weigh(linked)).Problem);
        Directory.Delete(Path.Combine(Library, "linked"));
        Assert.True(File.Exists(Path.Combine(outside, "mine.txt")));
    }

    [Fact]
    public void A_throwaway_copy_makes_no_campaigns()
    {
        Assert.NotNull(Maker(available: false).Create("Next", false).Problem);
        Assert.Empty(InLibrary());
    }
}
