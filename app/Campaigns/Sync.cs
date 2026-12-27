using System.Diagnostics;
using System.Text;

namespace GmStudio.Campaigns;

public sealed record SyncChange(string Path, string Kind, string Title);

/// <summary>One file that is different on this PC and on GitHub. A side is null if the file was removed there.</summary>
public sealed record SyncClash(string Path, string Title, string? Mine, string? Theirs, string? Combined, string MineId, string TheirsId);

/// <summary>What the GM picked for a clash. It only counts for the two versions they were shown.</summary>
public sealed record SyncChoice(string Use, string MineId, string TheirsId)
{
    public const string Mine = "mine", Theirs = "theirs", Combined = "combined";
}

public sealed record SyncState
{
    /// <summary>Why this campaign can't be saved or synced at all.</summary>
    public string? Blocked { get; init; }
    /// <summary>True if the campaign has no repository on GitHub, so its snapshots stay on this PC.</summary>
    public bool OnlyHere { get; init; }
    public List<SyncChange> Unsaved { get; init; } = [];
    /// <summary>Saved in a snapshot, but not on GitHub yet.</summary>
    public List<SyncChange> Outgoing { get; init; } = [];
    public List<SyncChange> Incoming { get; init; } = [];
    public int Waiting => Unsaved.Concat(Outgoing).Select(c => c.Path).Distinct().Count();
}

public sealed record SyncResult(string? Problem, List<SyncClash> Clashes, int Sent = 0, int Received = 0);

/// <summary>
/// Saves a campaign's folder as snapshots in its own Git repository, and syncs them with its remote.
/// It never forces a push. The merge is worked out beside the files, so they only change once it is complete.
/// </summary>
public sealed class Sync(CampaignStore store)
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(10);

    private sealed class Known
    {
        public readonly object Gate = new();
        public SyncState? State;
        public DateTime Checked;
        public int Asked;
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
            var push = Git(c, "push", "--quiet", "origin", $"{head}:refs/heads/{branch}");
            if (push.Code == 0) return new(null, [], sent + leaving, received);
            if (!push.Error.Contains("[rejected]") && !push.Error.Contains("fetch first")) return new($"Saved on this PC, but not sent. {Reason(push)}", []);
        }
        return new("Files kept changing while this was syncing. Everything is saved on this PC. Try again in a moment.", []);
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

        var index = Path.Combine(Path.GetTempPath(), $"gmstudio-{Guid.NewGuid():N}");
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
        var folder = Directory.CreateTempSubdirectory("gmstudio-merge").FullName;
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
            Must(Git(c, "commit", "--quiet", "-m", string.IsNullOrWhiteSpace(note) ? "Snapshot" : note.Trim()));
            return 0;
        });
    }

    /// <summary>The branch in use. Throws if this folder can't be synced safely.</summary>
    private static string Branch(Campaign c)
    {
        var prefix = Git(c, "rev-parse", "--show-prefix");
        // A folder that only sits inside another repository, such as the app's own, must never be saved into that one.
        if (prefix.Code != 0 || prefix.Text.Trim().Length > 0) throw new GitException("This campaign isn't in a repository of its own yet, so it can't be saved to GitHub.");
        var git = Path.Combine(c.Folder, Must(Git(c, "rev-parse", "--git-dir")).Trim());
        if (new[] { "MERGE_HEAD", "rebase-merge", "rebase-apply", "CHERRY_PICK_HEAD", "REVERT_HEAD" }.Any(f => Path.Exists(Path.Combine(git, f))))
            throw new GitException("A merge or rebase was started in this campaign's folder outside the app. Finish or cancel it there first.");
        var branch = Git(c, "symbolic-ref", "--quiet", "--short", "HEAD");
        return branch.Code == 0 ? branch.Text.Trim() : throw new GitException("This campaign's folder isn't on a branch, so there is nothing to sync it with. Switch it to its main branch first.");
    }

    private static string? Fetch(Campaign c)
    {
        if (Git(c, "remote", "get-url", "origin").Code != 0) return null;
        var r = Git(c, "fetch", "--quiet", "--prune", "origin");
        return r.Code == 0 ? null : Reason(r);
    }

    internal static string Reason(Reply r)
    {
        var e = r.Error;
        if (e.Contains("Could not resolve host") || e.Contains("Failed to connect") || e.Contains("Could not connect") || e.Contains("timed out")) return "GitHub couldn't be reached. Check your connection.";
        if (e.Contains("Authentication failed") || e.Contains("could not read Username") || e.Contains("terminal prompts disabled") || e.Contains("403") || e.Contains("user interaction"))
            return "GitHub didn't accept this PC's sign-in. Run git fetch in the campaign's folder once to sign in, then try again.";
        return e.Trim().Length > 0 ? $"Git said: {e.Trim()}" : "Git stopped without saying why.";
    }

    private static string? Id(Campaign c, string name)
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
        return parts.Chunk(2).Where(p => p.Length == 2).Select(p => (p[1], p[0] switch { "A" => "New", "D" => "Removed", _ => "Changed" })).ToList();
    }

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
                if (path.StartsWith("entries/") && !string.IsNullOrWhiteSpace(body)) return Chat.ChatLog.ShortTitle(Links.Said(body).Trim(), 80);
                if (yaml.Split('\n').FirstOrDefault(l => l.StartsWith("title:")) is { } t) return t[6..].Trim().Trim('"', '\'');
            }
            catch (InvalidDataException) { }
        return path;
    }

    private static string Must(Reply r) => r.Code == 0 ? r.Text : throw new GitException(Reason(r));

    internal static Reply Git(Campaign c, params string[] args) => Feed(c, null, null, args);

    private static Reply Feed(Campaign c, byte[]? input, string? index, params string[] args)
    {
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo("git")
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
        if (args[0] == "status") start.Environment["GIT_OPTIONAL_LOCKS"] = "0";

        Process process;
        try { process = Process.Start(start)!; }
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
            if (!process.WaitForExit(TimeSpan.FromSeconds(90)))
            {
                process.Kill(true);
                return new(-1, [], "timed out");
            }
            Task.WaitAll(copy, errors);
            return new(process.ExitCode, output.ToArray(), errors.Result);
        }
    }
}
