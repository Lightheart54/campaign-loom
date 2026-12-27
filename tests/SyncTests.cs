using System.Diagnostics;
using GmStudio.Campaigns;
using Xunit;

namespace GmStudio.Tests;

/// <summary>Uses throwaway repositories on disk: one stands in for GitHub, and "other" for another PC.</summary>
public sealed class SyncTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("gmsync").FullName;
    private readonly CampaignStore store;
    private readonly Sync sync;
    private string Here => Path.Combine(root, "library", "g");
    private string Other => Path.Combine(root, "other");

    public SyncTests()
    {
        Run(root, "init", "-q", "--bare", "-b", "main", "remote.git");
        Directory.CreateDirectory(Path.Combine(root, "library"));
        Run(root, "clone", "-q", "remote.git", Here);
        Identify(Here);
        Write(Here, ".gitignore", ".studio/\n*.md.tmp\n");
        Write(Here, "threads/a.md", "---\ntitle: A\nstatus: open\nlast_touched: s1\n---\none\ntwo\nthree\nfour\n");
        Write(Here, "threads/b.md", "---\ntitle: B\n---\n");
        store = new CampaignStore(Path.Combine(root, "library"));
        sync = new Sync(store);
        Assert.Null(sync.Run(C).Problem);
        Run(root, "clone", "-q", "remote.git", Other);
        Identify(Other);
    }

    public void Dispose()
    {
        store.Dispose();
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    private Campaign C => store.Load("g")!;
    private static void Identify(string folder)
    {
        Run(folder, "config", "user.name", "Test");
        Run(folder, "config", "user.email", "test@example.invalid");
        Run(folder, "config", "commit.gpgsign", "false");
    }

    private static void Write(string folder, string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
        File.WriteAllText(Path.Combine(folder, path), text);
    }

    private static string Text(string folder, string path) => File.ReadAllText(Path.Combine(folder, path)).Replace("\r\n", "\n");

    private static string Run(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, string.Join(' ', args));
        return text.Trim();
    }

    private void FromElsewhere(params (string Path, string? Text)[] files)
    {
        Run(Other, "pull", "-q", "--ff-only");
        foreach (var (path, text) in files)
            if (text is null) File.Delete(Path.Combine(Other, path)); else Write(Other, path, text);
        Run(Other, "add", "-A");
        Run(Other, "commit", "-qm", "elsewhere");
        Run(Other, "push", "-q");
    }

    private string Sent(string path) => Run(root, "-C", "remote.git", "show", $"main:{path}");
    private const string A = "---\ntitle: A\nstatus: open\nlast_touched: s1\n---\none\ntwo\nthree\nfour\n";

    [Fact]
    public void Changes_go_both_ways_and_chats_stay_here()
    {
        Write(Here, ".studio/chats/x.json", "secret");
        Write(Here, "threads/new é.md", "---\ntitle: New one\n---\n");
        FromElsewhere(("threads/c.md", "---\ntitle: C\n---\n"), ("threads/b.md", null));
        Assert.Null(sync.Look(C, true));
        var s = sync.Last(C)!;
        Assert.Equal([("New", "New one")], s.Unsaved.Select(x => (x.Kind, x.Title)));
        Assert.Equal([("Removed", "B"), ("New", "C")], s.Incoming.Select(x => (x.Kind, x.Title)));

        var r = sync.Run(C);
        Assert.Equal((null, 0, 1, 2), (r.Problem, r.Clashes.Count, r.Sent, r.Received));
        Assert.True(File.Exists(Path.Combine(Here, "threads", "c.md")));
        Assert.False(File.Exists(Path.Combine(Here, "threads", "b.md")));
        Assert.Contains("New one", Sent("threads/new é.md"));
        Assert.DoesNotContain(".studio", Run(root, "-C", "remote.git", "ls-tree", "-r", "--name-only", "main"));
        s = sync.Last(C)!;
        Assert.Equal((0, 0), (s.Waiting, s.Incoming.Count));
        Assert.Equal((0, 0), (sync.Run(C).Sent, sync.Run(C).Received));
    }

    [Theory]
    [InlineData(SyncChoice.Mine, "ONE", "four"), InlineData(SyncChoice.Theirs, "one", "FOUR"), InlineData(SyncChoice.Combined, "ONE", "FOUR")]
    public void A_file_changed_in_both_places_waits_for_a_choice(string use, string first, string last)
    {
        Write(Here, "threads/a.md", A.Replace("one", "ONE"));
        FromElsewhere(("threads/a.md", A.Replace("four", "FOUR")), ("threads/c.md", "---\ntitle: C\n---\n"));
        var remote = Run(root, "-C", "remote.git", "rev-parse", "main");

        var clash = Assert.Single(sync.Run(C).Clashes);
        Assert.Equal(A.Replace("one", "ONE"), Text(Here, "threads/a.md"));
        Assert.False(File.Exists(Path.Combine(Here, "threads", "c.md")));
        Assert.Equal(remote, Run(root, "-C", "remote.git", "rev-parse", "main"));
        Assert.Contains("ONE", clash.Mine);
        Assert.Contains("FOUR", clash.Theirs);

        var r = sync.Run(C, null, new Dictionary<string, SyncChoice> { [clash.Path] = new(use, clash.MineId, clash.TheirsId) });
        Assert.Equal((null, 0), (r.Problem, r.Clashes.Count));
        var expected = A.Replace("one", first).Replace("four", last);
        Assert.Equal(expected, Text(Here, "threads/a.md"));
        Assert.Equal(expected.Trim(), Sent("threads/a.md"));
        Assert.True(File.Exists(Path.Combine(Here, "threads", "c.md")));
        // Whatever was not picked can still be found.
        Assert.Contains("+FOUR", Run(Here, "log", "-p", "--all"));
        Assert.Contains("+ONE", Run(Here, "log", "-p", "--all"));
    }

    [Fact]
    public void A_choice_does_not_count_for_a_version_the_gm_never_saw()
    {
        Write(Here, "threads/a.md", A.Replace("one", "mine"));
        FromElsewhere(("threads/a.md", A.Replace("one", "theirs")));
        var clash = Assert.Single(sync.Run(C).Clashes);
        Assert.Null(clash.Combined);
        FromElsewhere(("threads/a.md", A.Replace("one", "newer")));
        var again = Assert.Single(sync.Run(C, null, new Dictionary<string, SyncChoice> { [clash.Path] = new(SyncChoice.Mine, clash.MineId, clash.TheirsId) }).Clashes);
        Assert.Contains("newer", again.Theirs);
        Assert.Contains("newer", Sent("threads/a.md"));
    }

    [Theory, InlineData(SyncChoice.Mine, true), InlineData(SyncChoice.Theirs, false)]
    public void Removing_a_file_that_was_changed_here_is_a_choice_too(string use, bool kept)
    {
        Write(Here, "threads/b.md", "---\ntitle: B\n---\nmore\n");
        FromElsewhere(("threads/b.md", null));
        var clash = Assert.Single(sync.Run(C).Clashes);
        Assert.Null(clash.Theirs);
        Assert.Null(sync.Run(C, null, new Dictionary<string, SyncChoice> { [clash.Path] = new(use, clash.MineId, clash.TheirsId) }).Problem);
        Assert.Equal(kept, File.Exists(Path.Combine(Here, "threads", "b.md")));
    }

    [Fact]
    public void Chats_stay_here_even_if_the_campaign_has_no_ignore_list()
    {
        File.Delete(Path.Combine(Here, ".gitignore"));
        Write(Here, ".studio/chats/x.json", "secret");
        Assert.Null(sync.Run(C).Problem);
        Assert.Empty(sync.Last(C)!.Unsaved);
        Assert.DoesNotContain(".studio", Run(root, "-C", "remote.git", "ls-tree", "-r", "--name-only", "main"));
    }

    [Fact]
    public void The_same_change_in_both_places_is_no_clash()
    {
        Write(Here, "threads/a.md", A.Replace("one", "same"));
        FromElsewhere(("threads/a.md", A.Replace("one", "same")));
        Assert.Equal((null, 0), (sync.Run(C).Problem, sync.Run(C).Clashes.Count));
    }

    [Fact]
    public void A_snapshot_is_kept_here_until_it_is_synced_even_when_github_cannot_be_reached()
    {
        Write(Here, "threads/a.md", A.Replace("one", "x"));
        Assert.Null(sync.Snapshot(C, "Debrief: S1"));
        Assert.Equal("Debrief: S1", Run(Here, "log", "-1", "--format=%s"));
        Assert.Equal((0, 1), (sync.Last(C)!.Unsaved.Count, sync.Last(C)!.Outgoing.Count));
        Run(Here, "remote", "set-url", "origin", Path.Combine(root, "gone.git"));
        Write(Here, "threads/a.md", A.Replace("one", "y"));
        Assert.StartsWith("Saved on this PC.", sync.Run(C).Problem);
        Assert.Empty(sync.Last(C)!.Unsaved);
    }

    [Fact]
    public void A_folder_inside_someone_elses_repository_is_never_saved_there()
    {
        Directory.CreateDirectory(Path.Combine(Here, "inner"));
        using var inner = new CampaignStore(Here);
        var s = new Sync(inner);
        Write(Here, "inner/campaign.md", "# Inner\n");
        var before = Run(Here, "rev-parse", "HEAD");
        Assert.NotNull(s.Run(inner.Load("inner")!).Problem);
        Assert.NotNull(s.Snapshot(inner.Load("inner")!, null));
        Assert.Equal(before, Run(Here, "rev-parse", "HEAD"));
        Assert.NotNull(s.Last(inner.Load("inner")!)!.Blocked);
    }

    [Fact]
    public void A_merge_started_by_hand_is_left_alone()
    {
        File.WriteAllText(Path.Combine(Here, ".git", "MERGE_HEAD"), Run(Here, "rev-parse", "HEAD") + "\n");
        Write(Here, "threads/a.md", A + "x\n");
        Assert.Contains("outside the app", sync.Run(C).Problem);
    }
}
