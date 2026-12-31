using System.Diagnostics;
using System.IO.Compression;
using CampaignLoom.Campaigns;
using CampaignLoom.Modules.GitHub;
using CampaignLoom.Tests.Modules.GitHub;
using CampaignLoom.Chat;
using Xunit;

namespace CampaignLoom.Tests;

/// <summary>The history of a campaign's saves, and a copy of a campaign in one file.</summary>
public sealed class CopyTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("gmcopy").FullName;
    private readonly CampaignStore store;
    private readonly Saves saves;
    private readonly Sync sync;
    private readonly NewCampaigns campaigns;
    private string Library => Path.Combine(root, "library");
    private string Here => Path.Combine(Library, "marsh");
    private Campaign C => store.Load("marsh")!;

    public CopyTests()
    {
        store = new CampaignStore(Library);
        (saves, sync) = Together.With(store);
        campaigns = new NewCampaigns(store, saves, Library, "nowhere");
        Assert.Null(campaigns.Create("Marsh", false).Problem);
        Write("threads/a.md", "---\ntitle: Aldo\n---\none\n");
        Write("entries/e.md", "---\ntype: entry\non: [threads/a]\n---\nHe owes the ferryman.\n");
        Assert.Null(saves.Snapshot(C, "Before session 1"));
        Write("threads/a.md", "---\ntitle: Aldo\n---\none\ntwo\n");
        Write("threads/é b.md", "---\ntitle: Bea\n---\n");
        Assert.Null(saves.Snapshot(C, null));
    }

    public void Dispose()
    {
        store.Dispose();
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Here, path))!);
        File.WriteAllText(Path.Combine(Here, path), text);
    }

    private static string Git(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, string.Join(' ', args));
        return text.Trim();
    }

    private string Make()
    {
        var made = new Copies(store, saves).Make(C);
        Assert.Null(made.Problem);
        var file = Path.Combine(root, "copy.zip");
        File.Move(made.File!, file, true);
        return file;
    }

    [Fact]
    public void The_history_lists_every_save_with_what_changed_in_it()
    {
        var (past, problem) = saves.History(C, 50);
        Assert.Null(problem);
        Assert.Equal([Saves.NoNote, "Before session 1", "Start the campaign"], past.Select(s => s.Note));
        Assert.All(past, s => Assert.False(s.Waiting));
        Assert.Equal("2 pages", Saves.Summary(past[0].Files));
        Assert.Equal("1 entry and 1 page", Saves.Summary(past[1].Files));
        Assert.Equal([("Changed", "Aldo"), ("New", "Bea")], saves.Changes(C, past[0]).Select(x => (x.Kind, x.Title)));
        Assert.Contains(past[2].Files, f => f.Path == "campaign.md");
        Assert.Single(saves.History(C, 1).Saves);

        var view = saves.Past(C, past[0].Id, "threads/a.md")!;
        Assert.Equal(("one", "one\ntwo"), (view.Before!.Split("---\n")[^1].Trim(), view.After!.Split("---\n")[^1].Trim()));
        Assert.NotNull(saves.Past(C, past[2].Id, "campaign.md"));
        Assert.Null(saves.Past(C, past[0].Id, "entries/e.md"));
        Assert.Null(saves.Past(C, "HEAD", "threads/a.md"));
        Assert.Null(saves.Past(C, "--all", "threads/a.md"));
    }

    [Fact]
    public void Going_back_changes_one_file_and_keeps_every_version_in_the_history()
    {
        var past = saves.History(C, 50).Saves;
        Write("threads/a.md", "---\ntitle: Aldo\n---\nnot saved\n");
        Write("threads/é b.md", "---\ntitle: Bea\n---\nnot saved either\n");
        var way = saves.Ways(C, past[0].Id, "threads/a.md")!;
        Assert.True(way.Before && way.After);
        Assert.Null(saves.GoBack(C, past[0].Id, "threads/a.md", true, way.Now));
        Assert.EndsWith("---\none\n", File.ReadAllText(Path.Combine(Here, "threads", "a.md")));
        Assert.Equal(["Go back: Aldo", "Before going back: Aldo"], saves.History(C, 2).Saves.Select(s => s.Note));
        // Anything else that isn't saved stays that way.
        Assert.Equal(["threads/é b.md"], saves.Last(C)!.Unsaved.Select(x => x.Path));

        // Forward again.
        var latest = saves.History(C, 1).Saves[0];
        way = saves.Ways(C, latest.Id, "threads/a.md")!;
        Assert.False(way.After);
        Assert.Null(saves.GoBack(C, latest.Id, "threads/a.md", true, way.Now));
        Assert.Contains("not saved", File.ReadAllText(Path.Combine(Here, "threads", "a.md")));
    }

    [Fact]
    public void Going_back_needs_the_file_as_the_gm_saw_it_and_never_leaves_an_entry_without_its_page()
    {
        var past = saves.History(C, 50).Saves;
        var way = saves.Ways(C, past[0].Id, "threads/a.md")!;
        Write("threads/a.md", "---\ntitle: Aldo\n---\nnewer\n");
        Assert.Contains("changed since", saves.GoBack(C, past[0].Id, "threads/a.md", true, way.Now));
        Assert.Contains("newer", File.ReadAllText(Path.Combine(Here, "threads", "a.md")));
        // The campaign as a whole can't go back.
        Assert.Null(saves.Ways(C, past[2].Id, "campaign.md"));

        // The entry's page is gone, so the entry can only come back after it.
        File.Delete(Path.Combine(Here, "threads", "a.md"));
        File.Delete(Path.Combine(Here, "entries", "e.md"));
        Assert.Null(saves.Snapshot(C, "Clear out"));
        var gone = saves.History(C, 1).Saves[0];
        Assert.Contains("Nothing was changed", saves.GoBack(C, gone.Id, "entries/e.md", true, null));
        Assert.False(File.Exists(Path.Combine(Here, "entries", "e.md")));
        Assert.Equal(gone.Id, saves.History(C, 1).Saves[0].Id);
        Assert.Empty(saves.Last(C)!.Unsaved);
        Assert.Null(saves.GoBack(C, gone.Id, "threads/a.md", true, null));
        Assert.Null(saves.GoBack(C, gone.Id, "entries/e.md", true, null));
        Assert.Single(C.Pages.SelectMany(p => p.Entries));
    }

    [Fact]
    public void Going_back_says_if_an_entry_would_stop_being_canon()
    {
        const string entry = "---\ntype: entry\non: [threads/a]\nstate: {0}\n---\nHe owes the ferryman.\n";
        Write("entries/e.md", string.Format(entry, "prepped"));
        Assert.Null(saves.Snapshot(C, "Prep"));
        var prep = saves.History(C, 1).Saves[0];
        Write("entries/e.md", string.Format(entry, "canon"));
        Assert.Null(saves.Snapshot(C, "Debrief"));
        var way = saves.Ways(C, prep.Id, "entries/e.md")!;
        Assert.Equal(("Canon", "Entry", "Prep"), (way.State, way.StateBefore, way.StateAfter));
    }

    [Fact]
    public void What_came_in_from_github_is_one_save_and_what_is_not_there_yet_says_so()
    {
        var (remote, other) = (Path.Combine(root, "remote.git"), Path.Combine(root, "other"));
        Git(root, "init", "-q", "--bare", "-b", "main", remote);
        Git(Here, "remote", "add", "origin", remote);
        Assert.Null(sync.Run(C).Problem);
        Git(root, "clone", "-q", remote, other);
        foreach (var n in new[] { "x", "y" })
        {
            File.WriteAllText(Path.Combine(other, "threads", $"{n}.md"), $"---\ntitle: {n}\n---\n");
            Git(other, "add", "-A");
            Git(other, "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qm", n);
        }
        Git(other, "push", "-q");
        Write("threads/a.md", "---\ntitle: Aldo\n---\nthree\n");
        Assert.Null(sync.Run(C, "Mine").Problem);
        Write("threads/a.md", "---\ntitle: Aldo\n---\nfour\n");
        Assert.Null(saves.Snapshot(C, "Later"));

        var past = saves.History(C, 50).Saves;
        Assert.Equal(["Later", "Bring in changes from GitHub", "Mine"], past.Take(3).Select(s => s.Note));
        Assert.Equal([true, false, false], past.Take(3).Select(s => s.Waiting));
        Assert.Equal(["threads/x.md", "threads/y.md"], past[1].Files.Select(f => f.Path));
    }

    [Fact]
    [Trait(Also.On, Also.Windows)]
    public void A_copy_brings_back_everything_as_a_campaign_of_its_own()
    {
        Git(Here, "remote", "add", "origin", "https://github.com/someone/marsh.git");
        new ChatLog { SessionId = "x", Messages = [new("gm", "Hello")] }.Save(Here, "thread-a");
        Write("threads/a.md", "---\ntitle: Aldo\n---\nnot saved yet\n");
        File.WriteAllBytes(Path.Combine(Here, "p.png"), [1, 0, 2]);
        var status = Git(Here, "status", "--porcelain");
        var file = Make();
        Assert.Equal(status, Git(Here, "status", "--porcelain"));

        var made = campaigns.Open(file, "copy.zip");
        Assert.Equal((null, null), (made.Problem, made.Note));
        var copy = store.Load(made.Slug!)!;
        Assert.Equal(("Marsh (copy)", "Marsh"), (copy.Name, C.Name));
        Assert.Equal(["Aldo", "Bea"], copy.Threads.Select(t => t.Title).Order());
        Assert.Contains("not saved yet", File.ReadAllText(Path.Combine(copy.Folder, "threads", "a.md")));
        Assert.Equal([1, 0, 2], File.ReadAllBytes(Path.Combine(copy.Folder, "p.png")));
        Assert.Equal(Git(Here, "rev-parse", "HEAD"), Git(copy.Folder, "rev-parse", "HEAD"));
        Assert.Equal("", Git(copy.Folder, "remote"));
        Assert.False(File.Exists(Path.Combine(copy.Folder, ".studio", "history.bundle")));
        saves.Look(copy, false);
        // The new name is a change too.
        Assert.Equal(["campaign.md", "p.png", "threads/a.md"], saves.Last(copy)!.Unsaved.Select(x => x.Path).Order());
        // Both would otherwise go on in the same conversation.
        var chat = ChatLog.Load(copy.Folder, "thread-a");
        Assert.Equal((null, "Hello"), (chat.SessionId, chat.Messages[0].Text));
        Assert.Equal("x", ChatLog.Load(Here, "thread-a").SessionId);

        // On another PC it has its own name. A copy of a copy works too.
        Assert.Equal("Marsh (copy 2)", store.Load(campaigns.Open(file, "copy.zip").Slug!)!.Name);
        using var elsewhere = new CampaignStore(Path.Combine(root, "elsewhere"));
        var there = new NewCampaigns(elsewhere, new Saves(elsewhere), Path.Combine(root, "elsewhere"), "nowhere").Open(file, "copy.zip");
        Assert.Equal("Marsh", elsewhere.Load(there.Slug!)!.Name);
    }

    [Fact]
    public void A_campaign_without_a_history_can_be_copied_too()
    {
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Here, ".git"), "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(Path.Combine(Here, ".git"), true);
        File.Delete(Path.Combine(Here, "campaign.md"));
        var made = campaigns.Open(Make(), "My marsh.zip");
        Assert.Equal((null, null), (made.Problem, made.Note));
        Assert.Equal("My marsh", store.Load(made.Slug!)!.Name);
        Assert.Equal("Open a copy", Assert.Single(saves.History(store.Load(made.Slug!)!, 9).Saves).Note);
    }

    [Theory]
    [InlineData("../out.md"), InlineData("/out.md"), InlineData("threads/../../out.md"), InlineData("C:/out.md"), InlineData("threads\\..\\out.md")]
    [InlineData(".git/config"), InlineData(".GIT/hooks/post-checkout"), InlineData("threads/.git/config"), InlineData(".git /config"), InlineData("GIT~1/config")]
    public void A_crafted_file_cant_write_elsewhere_or_bring_git_settings(string name)
    {
        var file = Make();
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        using (var to = new StreamWriter(zip.CreateEntry(name).Open())) to.Write("x");
        var before = Directory.GetFileSystemEntries(root).Concat(Directory.GetFileSystemEntries(Library)).Order().ToList();
        Assert.Contains("never has", campaigns.Open(file, "copy.zip").Problem);
        Assert.Equal(before, Directory.GetFileSystemEntries(root).Concat(Directory.GetFileSystemEntries(Library)).Order());
    }

    [Fact]
    public void A_file_that_isnt_a_good_copy_leaves_nothing_behind()
    {
        var file = Path.Combine(root, "copy.zip");
        File.WriteAllText(file, "not a zip");
        Assert.Contains("can't be read", campaigns.Open(file, "copy.zip").Problem);
        File.Delete(file);
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create)) zip.CreateEntry("holiday.txt");
        Assert.Contains("isn't a copy", campaigns.Open(file, "copy.zip").Problem);

        Make();
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            zip.GetEntry(".studio/history.bundle")!.Delete();
            using var to = new StreamWriter(zip.CreateEntry(".studio/history.bundle").Open());
            to.Write("damaged");
        }
        Assert.NotNull(campaigns.Open(file, "copy.zip").Problem);

        Write("campaign.md", $"---\nformat: {CampaignStore.Format + 1}\n---\n# Marsh\n");
        Assert.Contains("newer version", campaigns.Open(Make(), "copy.zip").Problem);
        Assert.Equal(["marsh"], Directory.GetFileSystemEntries(Library).Select(p => Path.GetFileName(p)));
    }

    [Theory, InlineData("Marsh: the \"end\"?", "Marsh the end 2026-12-27.zip"), InlineData("???", "marsh 2026-12-27.zip")]
    public void The_file_is_named_after_the_campaign(string name, string expected) =>
        Assert.Equal(expected, Copies.FileName(new() { Name = name, Slug = "marsh" }, new(2026, 12, 27)));
}
