using System.Text;
using CampaignLoom.Campaigns;
using static CampaignLoom.Campaigns.Saves;

namespace CampaignLoom.Modules.GitHub;

/// <summary>One file that is different on this PC and on GitHub. A side is null if the file was removed there.</summary>
public sealed record SyncClash(string Path, string Title, string? Mine, string? Theirs, string? Combined, string MineId, string TheirsId);

/// <summary>What the GM picked for a clash. It only counts for the two versions they were shown.</summary>
public sealed record SyncChoice(string Use, string MineId, string TheirsId)
{
    public const string Mine = "mine", Theirs = "theirs", Combined = "combined";
}

public sealed record SyncResult(string? Problem, List<SyncClash> Clashes, int Sent = 0, int Received = 0);

/// <summary>
/// Syncs a campaign's saves with its repository on GitHub. It never forces a push. The merge is worked out beside the files, so they only
/// change once it is complete.
/// </summary>
public sealed class Sync(CampaignStore store, Saves saves, GitHubAccount? account = null) : IElsewhere
{
    public (string Name, string Email)? Who => account is { Login: { } l, Email: { } e } ? (l, e) : null;

    /// <summary>
    /// Saves a snapshot, takes in what is new on GitHub and sends what is new here. If a file was changed in both
    /// places, nothing is taken in or sent until each of them has a choice.
    /// </summary>
    public SyncResult Run(Campaign c, string? note = null, IReadOnlyDictionary<string, SyncChoice>? choices = null)
    {
        SyncResult result;
        try { result = saves.Held(c, () => Exchange(c, note, choices ?? new Dictionary<string, SyncChoice>())); }
        catch (GitException e) { result = new(e.Message, []); }
        saves.Look(c, false);
        return result;
    }

    private SyncResult Exchange(Campaign c, string? note, IReadOnlyDictionary<string, SyncChoice> choices)
    {
        var branch = saves.Branch(c);
        var (sent, received) = (0, 0);
        // Someone can write a file here, or push to GitHub, between two steps. Then the only safe thing is to look again.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            saves.Commit(c, note);
            if (Git(c, "remote", "get-url", "origin").Code != 0) return new("Saved on this PC. This campaign has no GitHub repository to sync with.", []);
            if (Fetch(c) is { } offline) return new($"Saved on this PC. {offline}", []);
            var (head, up) = (Id(c, "HEAD"), Id(c, $"refs/remotes/origin/{branch}"));
            if (head is null) return new("There is nothing in this campaign to save yet.", []);
            if (up is not null && head != up)
            {
                var start = Base(c, head, up) ?? throw new GitException("The copy on GitHub has a completely different history, so nothing was changed. This needs sorting out by hand.");
                if (start != up)
                {
                    // Taking this in would leave the GM with a campaign that this app can't open.
                    if (Git(c, "show", $"{up}:campaign.md") is { Code: 0 } told && CampaignStore.Head(told.Text).Format > CampaignStore.Format)
                        return new("Saved on this PC, but not synced. The campaign on GitHub was saved by a newer version of Campaign Loom. Update Campaign Loom on this PC, then sync again.", []);
                    var arriving = Diff(c, start, up);
                    var target = up;
                    if (start != head)
                    {
                        var (merged, clashes) = Merge(c, start, head, up, arriving, choices);
                        if (clashes.Count > 0) return new(null, clashes);
                        target = merged!;
                    }
                    // Git refuses this if a file it would change was edited since the snapshot.
                    if (store.Locked(() => Git(c, "merge", "--ff-only", "--quiet", target)).Code != 0) continue;
                    received += arriving.Count;
                    head = target;
                }
            }
            if (head == up) return new(null, [], sent, received);
            var leaving = Diff(c, up ?? Empty(c), head).Count;
            var push = Online(c, "push", "--quiet", "origin", $"{head}:refs/heads/{branch}");
            if (push.Code == 0) return new(null, [], sent + leaving, received);
            if (!push.Error.Contains("[rejected]") && !push.Error.Contains("fetch first")) return new($"Saved on this PC, but not sent. {Reason(push)}", []);
        }
        return new("Files kept changing while this was syncing. Everything is saved on this PC. Try again in a moment.", []);
    }

    /// <summary>
    /// Ties a campaign to a new, empty repository on GitHub and sends it there. From then on it syncs with the app's own
    /// sign-in. Returns a problem, or null once it has been sent.
    /// </summary>
    public string? Connect(Campaign c, string url)
    {
        try
        {
            var problem = saves.Held(c, () =>
            {
                saves.Branch(c);
                if (Git(c, "remote", "get-url", "origin").Code == 0) return "This campaign already has a repository to sync with.";
                Must(Git(c, "config", "gmstudio.signin", "github"));
                var there = Online(c, "ls-remote", "--quiet", url);
                if (there.Code != 0) return Reason(there);
                if (there.Text.Trim().Length > 0) return "The repository on GitHub isn't empty, so nothing was sent to it. Choose another name.";
                Must(Git(c, "remote", "add", "origin", url));
                return null;
            });
            if (problem is not null) return problem;
        }
        catch (GitException e) { return e.Message; }
        return Run(c).Problem;
    }

    /// <summary>The owner and name of the repository on GitHub that a campaign syncs with. Null if it has none.</summary>
    public string? Repository(Campaign c)
    {
        try
        {
            // In a folder without a repository of its own, Git would answer for the one around it.
            if (Git(c, "rev-parse", "--show-prefix") is not { Code: 0 } prefix || prefix.Text.Trim().Length > 0) return null;
            var url = Git(c, "remote", "get-url", "origin").Text.Trim();
            var m = System.Text.RegularExpressions.Regex.Match(url, @"^(?:https://(?:[^/@]*@)?|ssh://git@|git@)github\.com[:/]([^/]+/[^/]+?)(?:\.git)?/?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }
        catch (GitException) { return null; }
    }

    /// <summary>
    /// Fills an empty folder with a campaign from GitHub, which from then on syncs with the app's own sign-in. Returns a problem,
    /// if there was one.
    /// </summary>
    internal string? Download(Campaign c, string url, string branch)
    {
        Must(Git(c, "init", "--quiet", "-b", branch));
        // A campaign can come from someone else, and a link in it could lead to any file on this PC.
        Must(Git(c, "config", "core.symlinks", "false"));
        Must(Git(c, "config", "gmstudio.signin", "github"));
        Must(Git(c, "remote", "add", "origin", url));
        // A campaign with many pictures takes a while.
        var r = Online(c, TimeSpan.FromMinutes(10), "fetch", "--quiet", "origin");
        if (r.Code != 0) return Reason(r);
        Must(Git(c, "checkout", "--quiet", "-B", branch, $"refs/remotes/origin/{branch}"));
        return null;
    }

    // The setting has the app's old name, because campaigns already on GitHub have it.
    public bool UsesAccount(Campaign c) => Git(c, "config", "--local", "gmstudio.signin").Text.Trim() == "github";

    /// <summary>From now on a campaign syncs with the GitHub account connected in the app. False if its address on GitHub can't be used that way.</summary>
    public bool UseAccount(Campaign c) => saves.Held(c, () =>
    {
        if (UsesAccount(c)) return true;
        var url = Git(c, "remote", "get-url", "origin").Text.Trim();
        if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) return false;
        return Git(c, "config", "gmstudio.signin", "github").Code == 0;
    });

    /// <summary>Runs something that talks to GitHub, with the app's own sign-in if this campaign uses it.</summary>
    internal Reply Online(Campaign c, params string[] args) => Online(c, Patience, args);

    private Reply Online(Campaign c, TimeSpan wait, params string[] args)
    {
        if (!UsesAccount(c)) return Feed(c, null, null, args, null, wait);
        // On a thread of its own, so waiting for it can't block the screen that asked.
        var (token, problem) = account is null ? (null, "Connect GitHub first.") : Task.Run(() => account.Token()).GetAwaiter().GetResult();
        if (token is null) return new(-1, [], Said + problem);
        var r = Feed(c, null, null, ["-c", "credential.helper=", .. args], token, wait);
        if (r.Code != 0 && new[] { "not found", "403", "401", "Authentication failed", "could not read Username", "terminal prompts disabled" }.Any(r.Error.Contains))
            return r with { Error = Said + "GitHub didn't let Campaign Loom into this campaign's repository. Check on GitHub that the repository still exists and that Campaign Loom may use it, or disconnect GitHub on the first page and connect it again." };
        return r;
    }

    public string? Fetch(Campaign c)
    {
        if (Git(c, "remote", "get-url", "origin").Code != 0) return null;
        var r = Online(c, "fetch", "--quiet", "--prune", "origin");
        return r.Code == 0 ? null : Reason(r);
    }

    /// <summary>Joins both histories in one new snapshot, without touching the files in the folder.</summary>
    private (string? Merged, List<SyncClash> Clashes) Merge(Campaign c, string start, string head, string up,
        List<(string Path, string Kind)> arriving, IReadOnlyDictionary<string, SyncChoice> choices)
    {
        var (mine, theirs, old) = (Files(c, head), Files(c, up), Files(c, start));
        var clashes = new List<SyncClash>();
        var changes = new StringBuilder();
        foreach (var (path, _) in arriving)
        {
            var (m, t, b) = (mine.GetValueOrDefault(path), theirs.GetValueOrDefault(path), old.GetValueOrDefault(path));
            if (m == t) continue;
            var use = t;
            if (m != b)
            {
                var clash = Clash(c, path, m, t, b);
                if (choices.GetValueOrDefault(path) is not { } pick || pick.MineId != clash.MineId || pick.TheirsId != clash.TheirsId
                    || pick.Use == SyncChoice.Combined && clash.Combined is null) { clashes.Add(clash); continue; }
                use = pick.Use switch
                {
                    SyncChoice.Mine => m, SyncChoice.Theirs => t,
                    _ => "100644 " + Must(Feed(c, Encoding.UTF8.GetBytes(clash.Combined!), null, "hash-object", "-w", "--stdin")).Trim(),
                };
            }
            changes.Append(use is null ? $"0 {new string('0', 40)}\t{path}\0" : $"{use}\t{path}\0");
        }
        if (clashes.Count > 0) return (null, clashes);

        var index = Path.Combine(Path.GetTempPath(), $"campaign-loom-{Guid.NewGuid():N}");
        try
        {
            Must(Feed(c, null, index, "read-tree", head));
            Must(Feed(c, Encoding.UTF8.GetBytes(changes.ToString()), index, "update-index", "-z", "--index-info"));
            var tree = Must(Feed(c, null, index, "write-tree")).Trim();
            return (Must(Git(c, "commit-tree", tree, "-p", head, "-p", up, "-m", "Bring in changes from GitHub")).Trim(), []);
        }
        finally { File.Delete(index); }
    }

    private SyncClash Clash(Campaign c, string path, string? mine, string? theirs, string? old)
    {
        var (m, t) = (Read(c, mine), Read(c, theirs));
        var words = path.EndsWith(".md");
        string? combined = null;
        if (words && m is not null && t is not null) combined = Combine(c, m, Read(c, old) ?? [], t);
        string? Show(byte[]? bytes) => bytes is null ? null : words ? Encoding.UTF8.GetString(bytes) : "A file that can't be shown as text.";
        return new(path, Title(path, m ?? t), Show(m), Show(t), combined, mine ?? "", theirs ?? "");
    }

    /// <summary>Both sets of changes in one text. Null if they touch the same lines, or the result can't be read.</summary>
    private static string? Combine(Campaign c, byte[] mine, byte[] old, byte[] theirs)
    {
        var folder = Directory.CreateTempSubdirectory("campaign-loom-merge").FullName;
        try
        {
            string Put(string name, byte[] bytes) { var p = Path.Combine(folder, name); File.WriteAllBytes(p, bytes); return p; }
            var r = Git(c, "merge-file", "-p", "--quiet", Put("mine", mine), Put("old", old), Put("theirs", theirs));
            return r.Code == 0 && CampaignStore.IsReadable(r.Text) ? r.Text : null;
        }
        finally { Directory.Delete(folder, true); }
    }
}
