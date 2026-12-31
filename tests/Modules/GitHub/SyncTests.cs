using System.Diagnostics;
using CampaignLoom.Campaigns;
using CampaignLoom.Modules.GitHub;
using Xunit;

namespace CampaignLoom.Tests.Modules.GitHub;

/// <summary>Uses throwaway repositories on disk: one stands in for GitHub, and "other" for another PC.</summary>
public sealed class SyncTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("gmsync").FullName;
    private readonly CampaignStore store;
    private readonly Saves saves;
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
        (saves, sync) = Together.With(store);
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
    public void A_campaign_from_git_can_change_over_to_the_connected_account()
    {
        Assert.Equal(Saves.NotLetIn, Saves.Reason(new(128, [], "fatal: could not read Username for 'https://github.com': terminal prompts disabled")));
        // Only an address that takes the account's sign-in.
        Assert.False(sync.UseAccount(C));
        Run(Here, "remote", "set-url", "origin", "https://github.com/someone/game.git");
        Assert.True(sync.UseAccount(C));
        Assert.Equal("Connect GitHub first.", saves.Look(C, true));
        Assert.True(saves.Last(C)!.UsesAccount);
    }

    [Fact]
    public void A_snapshot_needs_no_name_or_email_for_git()
    {
        // As on a PC where nobody has set them.
        Run(Here, "config", "user.name", "");
        Run(Here, "config", "user.email", "");
        Write(Here, "threads/a.md", "---\ntitle: Mine\n---\n");
        Assert.Null(saves.Snapshot(C, null));
        Assert.Equal("Campaign Loom <gm@campaign-loom.invalid>", Run(Here, "log", "-1", "--format=%an <%ae>"));

        // One that the GM did set is kept.
        Identify(Here);
        Write(Here, "threads/a.md", "---\ntitle: Mine again\n---\n");
        Assert.Null(saves.Snapshot(C, null));
        Assert.Equal("Test <test@example.invalid>", Run(Here, "log", "-1", "--format=%an <%ae>"));
    }

    [Fact]
    [Trait(Also.On, Also.Windows), Trait(Also.On, Also.Mac)]
    public void The_git_that_comes_with_the_app_is_only_for_a_pc_that_has_no_good_one()
    {
        var included = Path.Combine(root, "included.exe");
        Assert.Equal("git", Saves.Choose(included, "git"));
        Assert.Equal("no-such-git", Saves.Choose(included, "no-such-git"));
        File.WriteAllText(included, "");
        Assert.Equal("git", Saves.Choose(included, "git"));
        Assert.Equal(included, Saves.Choose(included, "no-such-git"));
        if (OperatingSystem.IsWindows()) return;
        var old = Path.Combine(root, "old-git");
        StandIn.Write(old, "#!/bin/sh\necho git version 2.30.9\n");
        Assert.Equal(included, Saves.Choose(included, old));
    }

    [Fact]
    public void A_newer_format_on_github_isnt_brought_in_and_nothing_here_is_lost()
    {
        FromElsewhere(("campaign.md", $"---\nformat: {CampaignStore.Format + 1}\n---\n# G\n"), ("threads/b.md", "---\ntitle: New B\n---\n"));
        var before = Run(Here, "rev-parse", "origin/main");
        Write(Here, "threads/a.md", "---\ntitle: Mine\n---\n");
        Assert.Contains("newer version", sync.Run(C).Problem);
        Assert.False(File.Exists(Path.Combine(Here, "campaign.md")));
        Assert.Equal(["B", "Mine"], C.Threads.Select(t => t.Title).Order());
        Assert.Empty(saves.Last(C)!.Unsaved);
        Assert.NotEqual(before, Run(Here, "rev-parse", "HEAD"));
        Assert.Equal(Run(Other, "rev-parse", "HEAD"), Run(Path.Combine(root, "remote.git"), "rev-parse", "main"));
    }

    [Fact]
    [Trait(Also.On, Also.Windows)]
    public void Changes_go_both_ways_and_chats_stay_here()
    {
        Write(Here, ".studio/chats/x.json", "secret");
        Write(Here, "threads/new é.md", "---\ntitle: New one\n---\n");
        FromElsewhere(("threads/c.md", "---\ntitle: C\n---\n"), ("threads/b.md", null));
        Assert.Null(saves.Look(C, true));
        var s = saves.Last(C)!;
        Assert.Equal([("New", "New one")], s.Unsaved.Select(x => (x.Kind, x.Title)));
        Assert.Equal([("Removed", "B"), ("New", "C")], s.Incoming.Select(x => (x.Kind, x.Title)));

        var r = sync.Run(C);
        Assert.Equal((null, 0, 1, 2), (r.Problem, r.Clashes.Count, r.Sent, r.Received));
        Assert.True(File.Exists(Path.Combine(Here, "threads", "c.md")));
        Assert.False(File.Exists(Path.Combine(Here, "threads", "b.md")));
        Assert.Contains("New one", Sent("threads/new é.md"));
        Assert.DoesNotContain(".studio", Run(root, "-C", "remote.git", "ls-tree", "-r", "--name-only", "main"));
        s = saves.Last(C)!;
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
        Assert.Empty(saves.Last(C)!.Unsaved);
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
        Assert.Null(saves.Snapshot(C, "Debrief: S1"));
        Assert.Equal("Debrief: S1", Run(Here, "log", "-1", "--format=%s"));
        Assert.Equal((0, 1), (saves.Last(C)!.Unsaved.Count, saves.Last(C)!.Outgoing.Count));
        Run(Here, "remote", "set-url", "origin", Path.Combine(root, "gone.git"));
        Write(Here, "threads/a.md", A.Replace("one", "y"));
        Assert.StartsWith("Saved on this PC.", sync.Run(C).Problem);
        Assert.Empty(saves.Last(C)!.Unsaved);
    }

    [Fact]
    public void A_folder_inside_someone_elses_repository_is_never_saved_there()
    {
        Directory.CreateDirectory(Path.Combine(Here, "inner"));
        using var inner = new CampaignStore(Here);
        var (kept, s) = Together.With(inner);
        Write(Here, "inner/campaign.md", "# Inner\n");
        var before = Run(Here, "rev-parse", "HEAD");
        Assert.NotNull(s.Run(inner.Load("inner")!).Problem);
        Assert.NotNull(kept.Snapshot(inner.Load("inner")!, null));
        Assert.Equal(before, Run(Here, "rev-parse", "HEAD"));
        Assert.NotNull(kept.Last(inner.Load("inner")!)!.Blocked);
    }

    [Fact]
    public void A_merge_started_by_hand_is_left_alone()
    {
        File.WriteAllText(Path.Combine(Here, ".git", "MERGE_HEAD"), Run(Here, "rev-parse", "HEAD") + "\n");
        Write(Here, "threads/a.md", A + "x\n");
        Assert.Contains("outside the app", sync.Run(C).Problem);
    }

    private string? Undo(SyncPart part, string path) => saves.Undo(C, part, path, saves.View(C, part, path)!.Seen);

    [Fact]
    public void A_change_that_is_not_saved_can_be_seen_undone_and_brought_back()
    {
        Write(Here, "threads/a.md", A.Replace("two", "2"));
        Write(Here, "threads/b.md", "---\ntitle: B\n---\nkeep\n");
        var v = saves.View(C, SyncPart.Unsaved, "threads/a.md")!;
        Assert.Equal((A, A.Replace("two", "2"), "Changed", "A"), (v.Before!, v.After!, v.Kind, v.Title));
        Assert.Null(Undo(SyncPart.Unsaved, "threads/a.md"));
        Assert.Equal(A, Text(Here, "threads/a.md"));
        Assert.Equal(["threads/b.md"], saves.Last(C)!.Unsaved.Select(x => x.Path));

        var undone = Assert.Single(saves.Undone(C));
        Assert.Null(saves.BringBack(C, undone));
        Assert.Equal(A.Replace("two", "2"), Text(Here, "threads/a.md"));
        Assert.Empty(saves.Undone(C));
        Assert.NotNull(saves.BringBack(C, undone));
    }

    [Fact]
    [Trait(Also.On, Also.Windows)]
    public void Undoing_a_new_file_removes_it_and_undoing_a_removal_puts_it_back()
    {
        Write(Here, "threads/new é.md", "---\ntitle: New one\n---\n");
        File.Delete(Path.Combine(Here, "threads", "b.md"));
        Assert.Null(Undo(SyncPart.Unsaved, "threads/new é.md"));
        Assert.Null(Undo(SyncPart.Unsaved, "threads/b.md"));
        Assert.False(File.Exists(Path.Combine(Here, "threads", "new é.md")));
        Assert.Equal("---\ntitle: B\n---\n", Text(Here, "threads/b.md"));
        Assert.Empty(saves.Last(C)!.Unsaved);

        foreach (var x in saves.Undone(C).ToList()) Assert.Null(saves.BringBack(C, x));
        Assert.Contains("New one", Text(Here, "threads/new é.md"));
        Assert.False(File.Exists(Path.Combine(Here, "threads", "b.md")));
    }

    [Fact]
    public void Undoing_a_saved_change_goes_back_to_github_and_leaves_other_changes_alone()
    {
        Write(Here, "threads/a.md", A.Replace("two", "2"));
        Write(Here, "threads/c.md", "---\ntitle: C\n---\n");
        Assert.Null(saves.Snapshot(C, null));
        Write(Here, "threads/b.md", "---\ntitle: B\n---\nmore\n");
        FromElsewhere(("threads/a.md", A.Replace("four", "4")));
        saves.Look(C, true);

        Assert.Null(Undo(SyncPart.Outgoing, "threads/a.md"));
        Assert.Null(Undo(SyncPart.Outgoing, "threads/c.md"));
        Assert.Equal(A, Text(Here, "threads/a.md"));
        Assert.False(File.Exists(Path.Combine(Here, "threads", "c.md")));
        Assert.Empty(saves.Last(C)!.Outgoing);
        Assert.Equal(["threads/b.md"], saves.Last(C)!.Unsaved.Select(x => x.Path));
        Assert.Contains("+2", Run(Here, "log", "-p"));

        // The version on GitHub then comes in without a question.
        Assert.Equal((null, 0), (sync.Run(C).Problem, sync.Run(C).Clashes.Count));
        Assert.Equal(A.Replace("four", "4"), Text(Here, "threads/a.md"));
    }

    [Fact]
    public void A_saved_change_waits_while_the_file_has_newer_ones()
    {
        Write(Here, "threads/a.md", A.Replace("two", "2"));
        Assert.Null(saves.Snapshot(C, null));
        Write(Here, "threads/a.md", A.Replace("two", "3"));
        Assert.Contains("newer changes", Undo(SyncPart.Outgoing, "threads/a.md"));
        Assert.Equal(A.Replace("two", "3"), Text(Here, "threads/a.md"));
        Assert.Null(Undo(SyncPart.Unsaved, "threads/a.md"));
        Assert.Equal(A.Replace("two", "2"), Text(Here, "threads/a.md"));
        Assert.Null(Undo(SyncPart.Outgoing, "threads/a.md"));
        Assert.Equal(A, Text(Here, "threads/a.md"));
    }

    [Fact]
    public void Nothing_the_gm_has_not_seen_is_undone_or_replaced()
    {
        Write(Here, "threads/a.md", A.Replace("two", "2"));
        var seen = saves.View(C, SyncPart.Unsaved, "threads/a.md")!.Seen;
        Write(Here, "threads/a.md", A.Replace("two", "newer"));
        Assert.Contains("has changed since", saves.Undo(C, SyncPart.Unsaved, "threads/a.md", seen));
        Assert.Contains("newer", Text(Here, "threads/a.md"));

        Assert.Null(Undo(SyncPart.Unsaved, "threads/a.md"));
        Write(Here, "threads/a.md", A.Replace("two", "newest"));
        Assert.Contains("left alone", saves.BringBack(C, saves.Undone(C)[0]));
        Assert.Contains("newest", Text(Here, "threads/a.md"));
        Assert.Contains("newer", File.ReadAllText(saves.Undone(C)[0].Kept!));
    }

    [Theory, InlineData(SyncPart.Unsaved), InlineData(SyncPart.Outgoing)]
    public void A_page_that_entries_are_on_is_not_removed_from_under_them(SyncPart part)
    {
        Write(Here, "threads/c.md", "---\ntitle: C\n---\n");
        Write(Here, "entries/e.md", "---\ntype: entry\non: [threads/c]\nstate: idea\n---\nAn idea\n");
        Write(Here, "entries/f.md", "---\ntype: entry\non: [threads/a]\n---\nabout threads/c-other\n");
        if (part == SyncPart.Outgoing) Assert.Null(saves.Snapshot(C, null));
        var head = Run(Here, "rev-parse", "HEAD");

        Assert.Equal(["An idea"], saves.View(C, part, "threads/c.md")!.UsedBy);
        Assert.Contains("entries/e.md", Undo(part, "threads/c.md"));
        Assert.True(File.Exists(Path.Combine(Here, "threads", "c.md")));
        Assert.Empty(C.Errors);
        Assert.Equal(head, Run(Here, "rev-parse", "HEAD"));
        Assert.Equal(part == SyncPart.Outgoing ? 0 : 3, saves.Last(C)!.Unsaved.Count);
        Assert.Empty(saves.Undone(C));

        Assert.Null(Undo(part, "entries/e.md"));
        Assert.Null(Undo(part, "threads/c.md"));
    }

    [Fact]
    public void Only_files_that_are_listed_as_changed_can_be_looked_at()
    {
        Write(Here, ".studio/chats/x.json", "secret");
        Write(root, "outside.md", "secret");
        foreach (var path in new[] { ".studio/chats/x.json", "../../outside.md", ".git/config", "threads/a.md" })
        {
            Assert.Null(saves.View(C, SyncPart.Unsaved, path));
            Assert.NotNull(saves.Undo(C, SyncPart.Unsaved, path, ":"));
        }
        Assert.True(File.Exists(Path.Combine(root, "outside.md")));
    }

    [Fact]
    public void What_is_new_on_github_can_be_looked_at_but_not_undone()
    {
        FromElsewhere(("threads/a.md", A.Replace("four", "4")));
        saves.Look(C, true);
        var v = saves.View(C, SyncPart.Incoming, "threads/a.md")!;
        Assert.Equal((A, A.Replace("four", "4")), (v.Before!, v.After!));
        Assert.NotNull(saves.Undo(C, SyncPart.Incoming, v.Path, v.Seen));
    }

    [Fact]
    public void A_picture_is_not_shown_as_text_and_can_be_undone()
    {
        Directory.CreateDirectory(Path.Combine(Here, "images"));
        File.WriteAllBytes(Path.Combine(Here, "images", "x.png"), [0x89, 0x50, 0x4E, 0x47, 0, 1, 2]);
        Assert.False(saves.View(C, SyncPart.Unsaved, "images/x.png")!.IsText);
        Assert.Null(Undo(SyncPart.Unsaved, "images/x.png"));
        Assert.Null(saves.BringBack(C, saves.Undone(C)[0]));
        Assert.Equal(7, new FileInfo(Path.Combine(Here, "images", "x.png")).Length);
    }

    [Fact]
    [Trait(Also.On, Also.Windows)]
    public void Line_endings_from_windows_are_no_change_and_survive_an_undo()
    {
        Run(Here, "config", "core.autocrlf", "true");
        Write(Here, "threads/a.md", A.Replace("two", "2").Replace("\n", "\r\n"));
        var v = saves.View(C, SyncPart.Unsaved, "threads/a.md")!;
        Assert.Equal(["two", "2"], Differences.Between(v.Before, v.After).Where(l => l.Kind is DiffLine.Added or DiffLine.Removed).Select(l => l.Parts[0].Text));
        Assert.Null(Undo(SyncPart.Unsaved, "threads/a.md"));
        Assert.Empty(saves.Last(C)!.Unsaved);
        Assert.Null(saves.BringBack(C, saves.Undone(C)[0]));
    }
}
