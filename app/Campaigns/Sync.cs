using System.Diagnostics;
using System.Text;
using CampaignLoom.GitHub;

namespace CampaignLoom.Campaigns;

public sealed record SyncChange(string Path, string Kind, string Title);

/// <summary>One file that is different on this PC and on GitHub. A side is null if the file was removed there.</summary>
public sealed record SyncClash(string Path, string Title, string? Mine, string? Theirs, string? Combined, string MineId, string TheirsId);

/// <summary>What the GM picked for a clash. It only counts for the two versions they were shown.</summary>
public sealed record SyncChoice(string Use, string MineId, string TheirsId)
{
    public const string Mine = "mine", Theirs = "theirs", Combined = "combined";
}

/// <summary>Which list of changes a file is in.</summary>
public enum SyncPart { Unsaved, Outgoing, Incoming }

/// <summary>
/// What changed in one file. A side is null if there is no file there, or it isn't text. Seen stands for the two versions shown.
/// </summary>
public sealed record SyncView(string Path, string Title, string Kind, string? Before, string? After, bool IsText, string Seen)
{
    /// <summary>Why this change can't be undone here.</summary>
    public string? Fixed { get; init; }
    /// <summary>Other files that point to this one, if undoing would remove it.</summary>
    public List<string> UsedBy { get; init; } = [];
}

/// <summary>A change that was undone. Kept is where the undone version is, or null if the change had removed the file.</summary>
public sealed record SyncUndone(string Path, string Title, string? Kept, string? Left);

public sealed record SyncState
{
    /// <summary>Why this campaign can't be saved or synced at all.</summary>
    public string? Blocked { get; init; }
    /// <summary>True if the campaign has no repository on GitHub, so its snapshots stay on this PC.</summary>
    public bool OnlyHere { get; init; }
    /// <summary>True if it syncs with the app's own GitHub sign-in, and not with the one Git keeps on this PC.</summary>
    public bool UsesAccount { get; init; }
    public List<SyncChange> Unsaved { get; init; } = [];
    /// <summary>Saved in a snapshot, but not on GitHub yet.</summary>
    public List<SyncChange> Outgoing { get; init; } = [];
    public List<SyncChange> Incoming { get; init; } = [];
    public int Waiting => Unsaved.Concat(Outgoing).Select(c => c.Path).Distinct().Count();
}

/// <summary>
/// What would be lost if a campaign's folder were deleted from this PC. Seen stands for the state of the folder that was looked at.
/// </summary>
public sealed record LocalCopy(string Seen)
{
    /// <summary>The owner and name of its repository on GitHub, if it has one there.</summary>
    public string? Repository { get; init; }
    /// <summary>True if it has no repository to sync with, so this is the only copy.</summary>
    public bool OnlyHere { get; init; }
    /// <summary>Why the app can't tell what is on GitHub.</summary>
    public string? Unsure { get; init; }
    /// <summary>Files that are different from the ones on GitHub.</summary>
    public int Changes { get; init; }
    /// <summary>Snapshots that GitHub doesn't have, on any branch.</summary>
    public int Snapshots { get; init; }
    /// <summary>Files that Git was told to leave out, so they can only be here.</summary>
    public List<string> LeftOut { get; init; } = [];
    public int Chats { get; init; }
    public bool UsesAccount { get; init; }
    /// <summary>True only if GitHub was asked just now, and has everything except the chats and backups.</summary>
    public bool Safe => !OnlyHere && Unsure is null && Changes == 0 && Snapshots == 0 && LeftOut.Count == 0;
}

public sealed record SyncResult(string? Problem, List<SyncClash> Clashes, int Sent = 0, int Received = 0);

/// <summary>
/// Saves a campaign's folder as snapshots in its own Git repository, and syncs them with its remote.
/// It never forces a push. The merge is worked out beside the files, so they only change once it is complete.
/// </summary>
public sealed partial class Sync(CampaignStore store, GitHubAccount? account = null)
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(10);
    /// <summary>How long Git may take, unless a lot has to come in.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(90);

    private sealed class Known
    {
        public readonly object Gate = new();
        public SyncState? State;
        public DateTime Checked;
        public int Asked;
        public List<SyncUndone> Undone = [];
    }

    internal sealed class GitException(string message) : Exception(message);
    internal sealed record Reply(int Code, byte[] Bytes, string Error) { public string Text => Encoding.UTF8.GetString(Bytes); }

    private readonly Dictionary<string, Known> known = [];

    /// <summary>Raised when what is known about a campaign's sync has changed.</summary>
    public event Action? Changed;

    private Known For(Campaign c)
    {
        lock (known) return known.TryGetValue(c.Folder, out var k) ? k : known[c.Folder] = new();
    }

    public SyncState? Last(Campaign c) => For(c).State;

    /// <summary>Looks again in the background. GitHub is asked only now and then.</summary>
    public void Watch(Campaign c)
    {
        var k = For(c);
        // One look is enough for a burst of saves. It starts late enough to see them all.
        if (Interlocked.Exchange(ref k.Asked, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(800);
            Interlocked.Exchange(ref k.Asked, 0);
            Look(c, DateTime.Now - k.Checked > CheckEvery);
        });
    }

    /// <summary>What has changed on this PC, and on GitHub as far as is known. Returns a problem if GitHub couldn't be asked.</summary>
    public string? Look(Campaign c, bool ask)
    {
        var k = For(c);
        string? problem = null;
        lock (k.Gate)
        {
            SyncState state;
            try
            {
                var branch = Branch(c);
                if (ask) { k.Checked = DateTime.Now; problem = Fetch(c); }
                var (head, up) = (Id(c, "HEAD"), Id(c, $"refs/remotes/origin/{branch}"));
                var start = head is null || up is null ? null : Base(c, head, up);
                state = new()
                {
                    UsesAccount = UsesAccount(c),
                    OnlyHere = Git(c, "remote", "get-url", "origin").Code != 0,
                    Unsaved = Unsaved(c),
                    Outgoing = head is null ? [] : Titles(c, Diff(c, start ?? Empty(c), head), "HEAD", up),
                    Incoming = up is null ? [] : Titles(c, Diff(c, start ?? Empty(c), up), up, "HEAD"),
                };
            }
            catch (GitException e) { state = new() { Blocked = e.Message }; }
            k.State = state;
        }
        Changed?.Invoke();
        return problem;
    }

    /// <summary>Saves everything in the campaign's folder on this PC. Returns a problem, if there was one.</summary>
    public string? Snapshot(Campaign c, string? note)
    {
        string? problem = null;
        lock (For(c).Gate)
        {
            try
            {
                Branch(c);
                Commit(c, note);
            }
            catch (GitException e) { problem = e.Message; }
        }
        Look(c, false);
        return problem;
    }

    /// <summary>
    /// Saves a snapshot, takes in what is new on GitHub and sends what is new here. If a file was changed in both
    /// places, nothing is taken in or sent until each of them has a choice.
    /// </summary>
    public SyncResult Run(Campaign c, string? note = null, IReadOnlyDictionary<string, SyncChoice>? choices = null)
    {
        SyncResult result;
        lock (For(c).Gate)
        {
            try { result = Exchange(c, note, choices ?? new Dictionary<string, SyncChoice>()); }
            catch (GitException e) { result = new(e.Message, []); }
        }
        Look(c, false);
        return result;
    }

    /// <summary>What was undone since the app started, the latest first.</summary>
    public IReadOnlyList<SyncUndone> Undone(Campaign c) => For(c).Undone;

    /// <summary>What changed in one file. Null if it isn't in that list any more.</summary>
    public SyncView? View(Campaign c, SyncPart part, string path)
    {
        lock (For(c).Gate)
        {
            try { return Compare(c, part, path)?.View; }
            catch (GitException) { return null; }
        }
    }

    /// <summary>
    /// Puts one file back as it was before a change: as in the last snapshot, or as on GitHub if the change is in a snapshot already.
    /// It only counts for the versions the GM was shown. The undone version is kept on this PC. Returns a problem, if there was one.
    /// </summary>
    public string? Undo(Campaign c, SyncPart part, string path, string seen)
    {
        string? problem;
        var k = For(c);
        lock (k.Gate)
        {
            try
            {
                Branch(c);
                problem = store.Locked(() =>
                {
                    if (Compare(c, part, path) is not { } now) return "That change isn't there any more.";
                    if (now.View.Seen != seen) return "This file has changed since you opened it, so nothing was undone. Look at it again first.";
                    if (now.View.Fixed is { } no) return no;
                    var file = Full(c, path);
                    string? kept = null;
                    if (File.Exists(file))
                    {
                        kept = System.IO.Path.Combine(c.Folder, ".studio", "backups", $"undone-{DateTime.Now:yyyyMMdd-HHmmss-fff}", path.Replace('/', System.IO.Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(kept)!);
                        File.Copy(file, kept);
                    }
                    var stuck = Swap(c, path, () =>
                    {
                        if (now.Before is null) File.Delete(file);
                        else Must(Git(c, "--literal-pathspecs", "restore", $"--source={now.From}", "--worktree", "--", path));
                        // Only this file goes in the snapshot. Anything else that isn't saved stays that way.
                        if (part == SyncPart.Outgoing) Must(Git(c, "--literal-pathspecs", "commit", "--quiet", "-m", $"Undo: {now.View.Title}", "--", path));
                        else
                        {
                            // An earlier snapshot that failed can have left the file marked as ready to save.
                            Git(c, "--literal-pathspecs", "reset", "--quiet", "--", path);
                            // Git on Windows can restore it with other line endings, and lists it as changed until it reads the file again.
                            if (now.Before is not null) Must(Git(c, "--literal-pathspecs", "add", "--", path));
                        }
                    });
                    if (stuck is not null) return stuck;
                    k.Undone = [new(path, now.View.Title, kept, Current(c, path)), .. k.Undone];
                    return null;
                });
            }
            catch (GitException e) { problem = e.Message; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = $"The file couldn't be changed. {e.Message}"; }
        }
        Look(c, false);
        return problem;
    }

    /// <summary>Takes an undo back, unless the file has changed since. Returns a problem, if there was one.</summary>
    public string? BringBack(Campaign c, SyncUndone undone)
    {
        string? problem;
        var k = For(c);
        lock (k.Gate)
        {
            try
            {
                Branch(c);
                problem = store.Locked(() =>
                {
                    if (!k.Undone.Contains(undone)) return "That was brought back already.";
                    if (Current(c, undone.Path) != undone.Left)
                        return $"{undone.Title} has changed since, so it was left alone. {(undone.Kept is null ? "" : $"The version you undid is still at {undone.Kept}.")}".Trim();
                    if (undone.Kept is not null && !File.Exists(undone.Kept)) return "The version you undid isn't on this PC any more.";
                    var file = Full(c, undone.Path);
                    var stuck = Swap(c, undone.Path, () =>
                    {
                        if (undone.Kept is null) { File.Delete(file); return; }
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                        File.Copy(undone.Kept, file, true);
                    });
                    if (stuck is null) k.Undone = k.Undone.Where(u => u != undone).ToList();
                    return stuck;
                });
            }
            catch (GitException e) { problem = e.Message; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = $"The file couldn't be changed. {e.Message}"; }
        }
        Look(c, false);
        return problem;
    }

    /// <summary>Changes one file, and puts it back if that fails or makes the app unable to read something it could read before.</summary>
    private string? Swap(Campaign c, string path, Action change)
    {
        var file = Full(c, path);
        var old = File.Exists(file) ? File.ReadAllBytes(file) : null;
        void Restore()
        {
            if (old is null) { File.Delete(file); return; }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, old);
        }
        var errors = store.Load(c.Slug)?.Errors ?? [];
        var head = Id(c, "HEAD");
        try
        {
            change();
            var broken = (store.Load(c.Slug)?.Errors ?? []).Except(errors).ToList();
            if (broken.Count == 0) return null;
            // The snapshot made a moment ago holds only this file, and was never sent.
            if (head is not null && Id(c, "HEAD") != head)
            {
                Must(Git(c, "update-ref", "HEAD", head));
                Git(c, "--literal-pathspecs", "reset", "--quiet", "--", path);
            }
            Restore();
            return $"Nothing was changed, because something else needs this file: {string.Join("; ", broken.Take(3))}{(broken.Count > 3 ? $"; and {broken.Count - 3} more" : "")}. Undo that first.";
        }
        catch
        {
            Restore();
            throw;
        }
    }

    /// <summary>The two versions of a file that a list of changes is about. From is the snapshot that Before is in.</summary>
    private (SyncView View, string? From, string? Before)? Compare(Campaign c, SyncPart part, string path)
    {
        var (head, up) = (Id(c, "HEAD"), Id(c, $"refs/remotes/origin/{Branch(c)}"));
        var start = head is null || up is null ? null : Base(c, head, up);
        // Only a file that Git lists as changed is ever read or written, whatever the page asks for.
        var kind = part switch
        {
            SyncPart.Unsaved => Unsaved(c).FirstOrDefault(x => x.Path == path)?.Kind,
            SyncPart.Outgoing => head is null ? null : Diff(c, start ?? Empty(c), head).FirstOrDefault(x => x.Path == path).Kind,
            _ => up is null ? null : Diff(c, start ?? Empty(c), up).FirstOrDefault(x => x.Path == path).Kind,
        };
        if (kind is null) return null;

        var from = part == SyncPart.Unsaved ? head : start;
        var before = Blob(c, from, path);
        var after = part switch { SyncPart.Unsaved => Current(c, path), SyncPart.Outgoing => Blob(c, head, path), _ => Blob(c, up, path) };
        byte[]? Bytes(string? id) => id is null ? null : Read(c, $"- {id}");
        var (b, a) = (Bytes(before), part == SyncPart.Unsaved ? after is null ? null : File.ReadAllBytes(Full(c, path)) : Bytes(after));
        return (Compared(path, kind, b, a, $"{before}:{after}") with
        {
            Fixed = part switch
            {
                SyncPart.Incoming => "This hasn't been brought in yet.",
                SyncPart.Outgoing when start is null => "This campaign isn't on GitHub yet, so there is no earlier version to go back to.",
                SyncPart.Outgoing when Current(c, path) != after => "This file has newer changes that aren't in a snapshot. Undo those first, or save a snapshot.",
                _ => null,
            },
            UsedBy = part != SyncPart.Incoming && before is null ? Users(c, path) : [],
        }, from, before);
    }

    private static SyncView Compared(string path, string kind, byte[]? before, byte[]? after, string seen)
    {
        // Git looks for the same thing to tell text from anything else.
        var text = !(before ?? []).Concat(after ?? []).Contains((byte)0);
        string? Show(byte[]? bytes) => bytes is null || !text ? null : Encoding.UTF8.GetString(bytes);
        return new(path, Title(path, after ?? before), kind, Show(before), Show(after), text, seen);
    }

    /// <summary>The titles of files that name this one.</summary>
    private static List<string> Users(Campaign c, string path)
    {
        var name = path.EndsWith(".md") ? path[..^3] : path;
        var whole = new System.Text.RegularExpressions.Regex($@"(?<![\w/-]){System.Text.RegularExpressions.Regex.Escape(name)}(?![\w-])");
        return CampaignStore.Kinds.Select(f => System.IO.Path.Combine(c.Folder, f)).Where(Directory.Exists)
            .SelectMany(f => Directory.GetFiles(f, "*.md")).Append(Full(c, "topics.md")).Where(File.Exists)
            .Select(f => (Path: System.IO.Path.GetRelativePath(c.Folder, f).Replace('\\', '/'), Bytes: File.ReadAllBytes(f)))
            .Where(f => f.Path != path && whole.IsMatch(Encoding.UTF8.GetString(f.Bytes)))
            .Select(f => Title(f.Path, f.Bytes)).ToList();
    }

    private static string Full(Campaign c, string path) => System.IO.Path.Combine(c.Folder, path.Replace('/', System.IO.Path.DirectorySeparatorChar));

    /// <summary>What Git would call the file as it is now. Null if there is none.</summary>
    private static string? Current(Campaign c, string path) => File.Exists(Full(c, path)) ? Must(Git(c, "hash-object", "--", path)).Trim() : null;

    private static string? Blob(Campaign c, string? commit, string path) =>
        commit is not null && Git(c, "rev-parse", "--verify", "--quiet", $"{commit}:{path}") is { Code: 0 } r ? r.Text.Trim() : null;

    private SyncResult Exchange(Campaign c, string? note, IReadOnlyDictionary<string, SyncChoice> choices)
    {
        var branch = Branch(c);
        var (sent, received) = (0, 0);
        // Someone can write a file here, or push to GitHub, between two steps. Then the only safe thing is to look again.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            Commit(c, note);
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
        lock (For(c).Gate)
        {
            try
            {
                Branch(c);
                if (Git(c, "remote", "get-url", "origin").Code == 0) return "This campaign already has a repository to sync with.";
                Must(Git(c, "config", "gmstudio.signin", "github"));
                var there = Online(c, "ls-remote", "--quiet", url);
                if (there.Code != 0) return Reason(there);
                if (there.Text.Trim().Length > 0) return "The repository on GitHub isn't empty, so nothing was sent to it. Choose another name.";
                Must(Git(c, "remote", "add", "origin", url));
            }
            catch (GitException e) { return e.Message; }
        }
        return Run(c).Problem;
    }

    /// <summary>The owner and name of the repository on GitHub that a campaign syncs with. Null if it has none.</summary>
    public static string? Repository(Campaign c)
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

    /// <summary>Asks GitHub, and says what would be lost if this campaign were deleted from this PC.</summary>
    public LocalCopy Weigh(Campaign c)
    {
        lock (For(c).Gate)
        {
            var chats = Path.Combine(c.Folder, ".studio", "chats");
            var copy = new LocalCopy("") { Chats = Directory.Exists(chats) ? Directory.GetFiles(chats, "*.json").Length : 0 };
            var problem = Look(c, true);
            var state = Last(c)!;
            if (state.Blocked is { } blocked) return copy with { Unsure = blocked };
            try
            {
                return copy with
                {
                    Seen = Seen(c), Repository = Repository(c), OnlyHere = state.OnlyHere, UsesAccount = state.UsesAccount, Unsure = problem, Changes = state.Waiting,
                    Snapshots = int.Parse(Must(Git(c, "rev-list", "--count", "--all", "--not", "--remotes=origin")).Trim()), LeftOut = LeftOut(c),
                };
            }
            catch (GitException e) { return copy with { Unsure = e.Message }; }
        }
    }

    /// <summary>
    /// Moves a campaign's folder out of the library, if nothing has changed since the GM was shown what would be lost. Returns a
    /// problem, if there was one, and then the campaign is still where it was.
    /// </summary>
    internal string? Release(Campaign c, LocalCopy shown, Action move)
    {
        const string changed = "This campaign has changed since it was checked, so nothing was deleted. Look at it again first.";
        // Held until the end, so no sync or snapshot is busy in the folder.
        lock (For(c).Gate)
        {
            var now = Weigh(c);
            if (now.Seen != shown.Seen || now.Safe != shown.Safe) return changed;
            try
            {
                var problem = store.Locked(() =>
                {
                    if (shown.Seen.Length > 0 && Seen(c) != shown.Seen) return changed;
                    move();
                    return null;
                });
                if (problem is not null) return problem;
            }
            catch (GitException e) { return e.Message; }
        }
        // A campaign that gets the same folder later is another one.
        lock (known) known.Remove(c.Folder);
        return null;
    }

    /// <summary>Every branch and snapshot, and every file that isn't in one.</summary>
    private static string Seen(Campaign c) =>
        $"{Id(c, "HEAD")}\n{Must(Git(c, "for-each-ref", "--format=%(refname) %(objectname)"))}{string.Join('\n', Unsaved(c).Select(x => $"{x.Kind} {x.Path}").Concat(LeftOut(c)))}";

    private static List<string> LeftOut(Campaign c) =>
        Must(Git(c, "ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "-z")).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            // The app's own files, and the ones Windows and macOS make in any folder.
            .Where(p => p != ".studio/" && !p.StartsWith(".studio/") && !p.EndsWith(".tmp") && p.Split('/')[^1].ToLowerInvariant() is not ("thumbs.db" or "desktop.ini" or ".ds_store")).ToList();

    // The setting has the app's old name, because campaigns already on GitHub have it.
    private static bool UsesAccount(Campaign c) => Git(c, "config", "--local", "gmstudio.signin").Text.Trim() == "github";

    /// <summary>For a campaign that somebody put on this PC with Git, which has a sign-in of its own. The Sync page offers UseAccount.</summary>
    public const string NotLetIn = "GitHub didn't accept the sign-in that Git has on this PC.";

    /// <summary>From now on a campaign syncs with the GitHub account connected in the app. False if its address on GitHub can't be used that way.</summary>
    public bool UseAccount(Campaign c)
    {
        lock (For(c).Gate)
        {
            if (UsesAccount(c)) return true;
            var url = Git(c, "remote", "get-url", "origin").Text.Trim();
            if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) return false;
            return Git(c, "config", "gmstudio.signin", "github").Code == 0;
        }
    }

    /// <summary>Marks an error that is already in words for the GM.</summary>
    private const string Said = "campaign-loom: ";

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

    /// <summary>Stands in for the GM on a snapshot. Addresses that end in .invalid can't belong to anyone.</summary>
    private const string NoName = "Campaign Loom", NoEmail = "gm@campaign-loom.invalid";

    /// <summary>
    /// Git needs a name and email for a snapshot. If this PC has none, the GitHub account's are used, for this campaign only. Without an
    /// account, the app's own name is.
    /// </summary>
    private void Identify(Campaign c)
    {
        var (login, email) = account is { Login: { } l, Email: { } e } ? (l, e) : (NoName, NoEmail);
        var (hasName, hasEmail) = (Git(c, "config", "user.name").Text.Trim(), Git(c, "config", "user.email").Text.Trim());
        // What stood in for them makes way for the GitHub account's as soon as there is one.
        if (hasEmail.Length == 0 || hasEmail == NoEmail && email != NoEmail) Git(c, "config", "user.email", email);
        if (hasName.Length == 0 || hasName == NoName && login != NoName) Git(c, "config", "user.name", login);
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

    private void Commit(Campaign c, string? note)
    {
        store.Locked(() =>
        {
            Must(Git(c, "add", "-A"));
            // Chats and backups are private to this PC, whatever the campaign's own ignore list says.
            Must(Git(c, "rm", "-r", "--cached", "--quiet", "--ignore-unmatch", "--", ".studio", ":(glob)**/*.tmp"));
            if (Git(c, "diff", "--cached", "--quiet").Code == 0) return 0;
            Identify(c);
            Must(Git(c, "commit", "--quiet", "-m", string.IsNullOrWhiteSpace(note) ? NoNote : note.Trim()));
            return 0;
        });
    }

    /// <summary>The branch in use. Throws if this folder can't be synced safely.</summary>
    /// <summary>Waits for Git to finish in every campaign, and starts nothing new.</summary>
    public void Close()
    {
        closed = true;
        Known[] all;
        lock (known) all = [.. known.Values];
        foreach (var k in all) lock (k.Gate) { }
    }

    private volatile bool closed;

    /// <summary>Runs something while no snapshot or sync is busy in the campaign's folder.</summary>
    internal T Held<T>(Campaign c, Func<T> work)
    {
        lock (For(c).Gate) return closed ? throw new GitException("Campaign Loom is about to start over. Try again in a moment.") : work();
    }

    private string Branch(Campaign c)
    {
        if (closed) throw new GitException("Campaign Loom is about to start over. Try again in a moment.");
        var prefix = Git(c, "rev-parse", "--show-prefix");
        // A folder that only sits inside another repository, such as the app's own, must never be saved into that one.
        if (prefix.Code != 0 || prefix.Text.Trim().Length > 0) throw new GitException("This campaign isn't in a repository of its own yet, so it can't be saved to GitHub.");
        var git = Path.Combine(c.Folder, Must(Git(c, "rev-parse", "--git-dir")).Trim());
        if (new[] { "MERGE_HEAD", "rebase-merge", "rebase-apply", "CHERRY_PICK_HEAD", "REVERT_HEAD" }.Any(f => Path.Exists(Path.Combine(git, f))))
            throw new GitException("A merge or rebase was started in this campaign's folder outside the app. Finish or cancel it there first.");
        var branch = Git(c, "symbolic-ref", "--quiet", "--short", "HEAD");
        return branch.Code == 0 ? branch.Text.Trim() : throw new GitException("This campaign's folder isn't on a branch, so there is nothing to sync it with. Switch it to its main branch first.");
    }

    private string? Fetch(Campaign c)
    {
        if (Git(c, "remote", "get-url", "origin").Code != 0) return null;
        var r = Online(c, "fetch", "--quiet", "--prune", "origin");
        return r.Code == 0 ? null : Reason(r);
    }

    internal static string Reason(Reply r)
    {
        var e = r.Error;
        if (e.StartsWith(Said)) return e[Said.Length..];
        if (e.Contains("Could not resolve host") || e.Contains("Failed to connect") || e.Contains("Could not connect") || e.Contains("timed out")) return "GitHub couldn't be reached. Check your connection.";
        if (e.Contains("Authentication failed") || e.Contains("could not read Username") || e.Contains("terminal prompts disabled") || e.Contains("403") || e.Contains("user interaction"))
            return NotLetIn;
        return e.Trim().Length > 0 ? $"Git said: {e.Trim()}" : "Git stopped without saying why.";
    }

    internal static string? Id(Campaign c, string name)
    {
        var r = Git(c, "rev-parse", "--verify", "--quiet", $"{name}^{{commit}}");
        return r.Code == 0 ? r.Text.Trim() : null;
    }

    private static string? Base(Campaign c, string a, string b)
    {
        var r = Git(c, "merge-base", a, b);
        return r.Code == 0 ? r.Text.Trim() : null;
    }

    private static string Empty(Campaign c) => Must(Feed(c, [], null, "hash-object", "-w", "-t", "tree", "--stdin")).Trim();

    private static List<(string Path, string Kind)> Diff(Campaign c, string from, string to)
    {
        var parts = Must(Git(c, "diff-tree", "-r", "-z", "--no-renames", "--name-status", from, to)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return parts.Chunk(2).Where(p => p.Length == 2).Select(p => (p[1], Kind(p[0]))).ToList();
    }

    private static string Kind(string letter) => letter switch { "A" => "New", "D" => "Removed", _ => "Changed" };

    /// <summary>Every file in a snapshot, with its mode and id.</summary>
    private static Dictionary<string, string> Files(Campaign c, string commit) =>
        Must(Git(c, "ls-tree", "-r", "-z", commit)).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t', 2)).ToDictionary(p => p[1], p => { var f = p[0].Split(' '); return $"{f[0]} {f[2]}"; });

    private static byte[]? Read(Campaign c, string? file) => file is null ? null : Git(c, "cat-file", "blob", file.Split(' ')[1]) is { Code: 0 } r ? r.Bytes : null;

    private static List<SyncChange> Unsaved(Campaign c)
    {
        var parts = Must(Git(c, "status", "--porcelain", "-z", "-uall", "--no-renames")).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p[3..].StartsWith(".studio/") && !p.EndsWith(".tmp"));
        return parts.Select(p => (Code: p[..2], Path: p[3..])).Select(p =>
        {
            var file = System.IO.Path.Combine(c.Folder, p.Path);
            var kind = p.Code.Contains('D') ? "Removed" : p.Code.Contains('?') || p.Code.Contains('A') ? "New" : "Changed";
            byte[]? bytes = null;
            try { if (p.Path.EndsWith(".md") && File.Exists(file)) bytes = File.ReadAllBytes(file); } catch (IOException) { }
            if (kind == "Removed") bytes = Git(c, "show", $"HEAD:{p.Path}") is { Code: 0 } r ? r.Bytes : null;
            return new SyncChange(p.Path, kind, Title(p.Path, bytes));
        }).ToList();
    }

    private static List<SyncChange> Titles(Campaign c, List<(string Path, string Kind)> changes, params string?[] sides) =>
        changes.Select((x, n) =>
        {
            byte[]? bytes = null;
            // A first sync can bring in hundreds of files, and each title costs a call to Git.
            if (n < 40 && x.Path.EndsWith(".md"))
                foreach (var from in sides)
                    if (bytes is null && from is not null && Git(c, "show", $"{from}:{x.Path}") is { Code: 0 } r) bytes = r.Bytes;
            return new SyncChange(x.Path, x.Kind, Title(x.Path, bytes));
        }).ToList();

    /// <summary>What the GM would call a file.</summary>
    private static string Title(string path, byte[]? bytes)
    {
        if (path == "topics.md") return "Your folders";
        if (path.StartsWith("images/")) return "A picture";
        if (bytes is not null && path.Contains('/'))
            try
            {
                var (yaml, body) = CampaignStore.Split(Encoding.UTF8.GetString(bytes));
                if (yaml.Split('\n').FirstOrDefault(l => l.StartsWith("title:")) is { } t) return t[6..].Trim().Trim('"', '\'');
                if (path.StartsWith("entries/") && !string.IsNullOrWhiteSpace(body)) return Chat.ChatLog.ShortTitle(Links.Said(body).Trim(), 80);
            }
            catch (InvalidDataException) { }
        return path;
    }

    internal static string Must(Reply r) => r.Code == 0 ? r.Text : throw new GitException(Reason(r));

    /// <summary>The Git that comes with the installed app: see installer/. It isn't there when the app runs from its source.</summary>
    private static readonly string Included = Path.Combine(AppContext.BaseDirectory, "git", OperatingSystem.IsWindows() ? Path.Combine("cmd", "git.exe") : Path.Combine("bin", "git"));

    private static readonly Lazy<string> Program = new(() => Choose(Included, Own()));

    /// <summary>
    /// The PC's own Git. An app that was started from its icon on a Mac doesn't know Homebrew's folders. And every Mac has a /usr/bin/git, but
    /// without Apple's developer tools that one only opens a window that offers to install them, so it isn't even asked for its version.
    /// </summary>
    private static string Own()
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists(Included)) return "git";
        if (new[] { "/opt/homebrew/bin/git", "/usr/local/bin/git" }.FirstOrDefault(File.Exists) is { } brewed) return brewed;
        try
        {
            using var asked = Process.Start(new ProcessStartInfo("/usr/bin/xcode-select", "-p") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            return asked.WaitForExit(TimeSpan.FromSeconds(10)) && asked.ExitCode == 0 ? "/usr/bin/git" : Included;
        }
        catch (System.ComponentModel.Win32Exception) { return Included; }
    }

    /// <summary>
    /// The Git to use. The PC's own comes first, because campaigns that the GM cloned need the sign-in it keeps. The one that comes with
    /// the app is for a PC without Git, or with one from before 2.31, which would ignore the app's own sign-in.
    /// </summary>
    internal static string Choose(string included, string own)
    {
        if (!File.Exists(included)) return own;
        try
        {
            using var asked = Process.Start(new ProcessStartInfo(own, "--version") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            var said = asked.StandardOutput.ReadToEndAsync();
            if (!asked.WaitForExit(TimeSpan.FromSeconds(10))) { asked.Kill(true); return included; }
            var number = System.Text.RegularExpressions.Regex.Match(said.Result, @"^git version (\d+\.\d+)");
            return number.Success && Version.Parse(number.Groups[1].Value) >= new Version(2, 31) ? own : included;
        }
        catch (System.ComponentModel.Win32Exception) { return included; }
    }

    internal static Reply Git(Campaign c, params string[] args) => Feed(c, null, null, args);
    internal static Reply Git(Campaign c, TimeSpan wait, params string[] args) => Feed(c, null, null, args, null, wait);

    private static Reply Feed(Campaign c, byte[]? input, string? index, params string[] args) => Feed(c, input, index, args, null, Patience);

    private static Reply Feed(Campaign c, byte[]? input, string? index, string[] args, string? token, TimeSpan wait)
    {
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo(Program.Value)
        {
            WorkingDirectory = c.Folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = utf8,
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        foreach (var name in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE" }) start.Environment.Remove(name);
        if (index is not null) start.Environment["GIT_INDEX_FILE"] = index;
        start.Environment["LC_ALL"] = "C";
        // Nobody is at a terminal to answer, so a missing sign-in has to fail instead of waiting.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "never";
        if (token is not null)
        {
            // Only Git gets to see this, and it sends it only to GitHub. On the command line, other programs could read it.
            foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("GIT_TRACE") || k == "GIT_CURL_VERBOSE" || k.StartsWith("GIT_CONFIG_")).ToList()) start.Environment.Remove(name);
            start.Environment["GIT_CONFIG_COUNT"] = "1";
            start.Environment["GIT_CONFIG_KEY_0"] = "http.https://github.com/.extraheader";
            start.Environment["GIT_CONFIG_VALUE_0"] = $"Authorization: Basic {Convert.ToBase64String(Encoding.ASCII.GetBytes($"x-access-token:{token}"))}";
        }
        if (Program.Value == Included && !OperatingSystem.IsWindows())
        {
            // This Git was built for another folder, and has to be told where its own parts are.
            var git = Path.Combine(AppContext.BaseDirectory, "git");
            start.Environment["GIT_EXEC_PATH"] = Path.Combine(git, "libexec", "git-core");
            start.Environment["GIT_TEMPLATE_DIR"] = Path.Combine(git, "share", "git-core", "templates");
        }
        if (args[0] == "status") start.Environment["GIT_OPTIONAL_LOCKS"] = "0";

        Process process;
        try { process = Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception) when (!Directory.Exists(c.Folder)) { throw new GitException("This campaign's folder isn't there any more."); }
        catch (System.ComponentModel.Win32Exception) { throw new GitException("Git isn't installed on this PC, so campaigns can't be saved to GitHub."); }
        using (process)
        {
            var output = new MemoryStream();
            var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                if (input is not null) process.StandardInput.BaseStream.Write(input);
                process.StandardInput.Close();
            }
            catch (IOException) { /* It stopped early, and says why on its error output. */ }
            if (!process.WaitForExit(wait))
            {
                process.Kill(true);
                return new(-1, [], "timed out");
            }
            Task.WaitAll(copy, errors);
            return new(process.ExitCode, output.ToArray(), errors.Result);
        }
    }
}
