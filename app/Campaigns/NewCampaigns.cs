using System.IO.Compression;
using System.Text;
using CampaignLoom.GitHub;

namespace CampaignLoom.Campaigns;

/// <summary>What came of making a campaign. A note is something the GM should know although the campaign was made.</summary>
public sealed record NewCampaign(string? Slug, string? Problem, string? Note = null);

/// <summary>What came of deleting a campaign from this PC. Left is a folder that is out of the library, but couldn't be deleted.</summary>
public sealed record Deleted(string? Problem, string? Left = null);

/// <summary>
/// Makes campaigns in the library: empty, as the GM's own copy of the example, or from GitHub. Also deletes them from this PC. It never writes into a folder that is
/// already there. A campaign is put together out of sight, so one that fails halfway is never seen.
/// </summary>
public sealed class NewCampaigns(CampaignStore store, Sync sync, string library, string example, bool available = true, Version? app = null)
{
    public const string ExampleName = "The Empty Ferry";
    private const string Unfinished = ".new-", Unwanted = ".deleted-";
    private const string Closed = "Campaign Loom is about to start over. Try again in a moment.";
    private readonly object gate = new();
    private readonly Version app = app ?? typeof(NewCampaigns).Assembly.GetName().Version!;

    /// <summary>False when the app runs on a throwaway copy, where a new campaign would be deleted with it.</summary>
    public bool Available => available;

    /// <summary>Waits for a campaign that is being made, imported or deleted, and lets no other begin.</summary>
    public void Close() { lock (gate) available = false; }

    /// <summary>The folder a campaign with this name gets.</summary>
    public static string FolderFor(string name) => ThreadEditor.FileName(name, "campaign");

    /// <summary>Why a campaign can't have this name, or null if it can.</summary>
    public string? Refuse(string name) =>
        Clean(name).Length == 0 ? "Give the campaign a name."
        : Path.Exists(Path.Combine(library, FolderFor(name))) ? $"There is already a folder named {FolderFor(name)} in your library. Choose another name."
        : null;

    public NewCampaign Create(string name, bool fromExample)
    {
        if (!available) return new(null, "This is a throwaway copy, so a new campaign here would be lost.");
        name = Clean(name);
        lock (gate)
        {
            if (!available) return new(null, Closed);
            if (Refuse(name) is { } refused) return new(null, refused);
            var slug = FolderFor(name);
            var stopped = Build(slug, c =>
            {
                if (fromExample)
                {
                    var tags = Sync.Git(c, "ls-remote", "--quiet", "--tags", "--refs", example);
                    var got = tags.Code != 0 ? tags : Sync.Git(c, ["clone", "--quiet", "--depth", "1", .. For(app, tags.Text) is { } tag ? new[] { "--branch", tag } : [], example, "."]);
                    if (got.Code != 0) return $"The example couldn't be downloaded. {Sync.Reason(got)}";
                    // The copy is the GM's own, so it starts with a history of its own.
                    Remove(Path.Combine(c.Folder, ".git"));
                    if (IsNewer(c)) return "The example is made for a newer version of Campaign Loom. Update Campaign Loom on this PC to use it.";
                }
                else
                {
                    Write(c.Folder, ".gitignore", "# Chats and backups the app keeps on this PC\n.studio/\n*.md.tmp\n");
                    Write(c.Folder, ".gitattributes", "* text=auto eol=lf\n*.png binary\n");
                    Write(c.Folder, "campaign.md", $"---\nformat: {CampaignStore.Format}\n---\n");
                }
                Rename(c.Folder, name);
                var made = Sync.Git(c, "init", "--quiet", "-b", "main");
                return made.Code == 0 ? null : Sync.Reason(made);
            });
            if (stopped is not null) return new(null, stopped);

            var problem = sync.Snapshot(store.Load(slug)!, fromExample ? $"Start from {ExampleName}" : "Start the campaign");
            return new(slug, null, problem is null ? null : $"The campaign is ready, but its first snapshot wasn't saved. {problem}");
        }
    }

    /// <summary>
    /// Brings in a campaign that is already on GitHub, with its whole history. It keeps its own name, and syncs with the same
    /// repository from then on.
    /// </summary>
    public NewCampaign Import(OnlineCampaign from)
    {
        if (!available) return new(null, "This is a throwaway copy, so an imported campaign would be lost.");
        lock (gate)
        {
            if (!available) return new(null, Closed);
            if (Here().GetValueOrDefault(from.Repository) is { } there) return new(null, $"{there.Name} is already on this PC.");
            var slug = Free(FolderFor(from.Repository.Split('/')[^1]));
            var problem = Build(slug, c => sync.Download(c, from.Url, from.Branch) is { } stopped ? stopped
                : !File.Exists(Path.Combine(c.Folder, "campaign.md")) ? $"{from.Repository} has no campaign.md, so it isn't a campaign."
                : IsNewer(c) ? $"{from.Name} wasn't imported. {CampaignStore.Newer}" : null);
            return problem is null ? new(slug, null) : new(null, problem);
        }
    }

    /// <summary>
    /// Puts a copy that the GM saved back in the library, as a campaign of its own. It never replaces the one it was made from, and isn't
    /// tied to its repository on GitHub. Two with the same name would be hard to tell apart, so the copy gets another.
    /// </summary>
    public NewCampaign Open(string file, string fileName)
    {
        if (!available) return new(null, "This is a throwaway copy, so a campaign opened here would be lost.");
        lock (gate)
        {
            if (!available) return new(null, Closed);
            try
            {
                using var zip = ZipFile.OpenRead(file);
                var about = Copies.About(zip);
                if (about is not null && CampaignStore.Head(about).Format > CampaignStore.Format) return new(null, $"The copy wasn't opened. {CampaignStore.Newer}");
                var own = about is null ? null : CampaignStore.Head(about).Name;
                var first = Clean(own ?? Path.GetFileNameWithoutExtension(fileName));
                var taken = store.List().Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var name = first;
                for (var n = 1; taken.Contains(name); n++) name = n == 1 ? $"{first} (copy)" : $"{first} (copy {n})";
                var (slug, whole) = (Free(FolderFor(name)), false);
                var stopped = Build(slug, c =>
                {
                    whole = Copies.Unpack(zip, c);
                    if (name != own) Rename(c.Folder, name);
                    return null;
                });
                if (stopped is not null) return new(null, stopped);
                var problem = whole ? null : sync.Snapshot(store.Load(slug)!, "Open a copy");
                return new(slug, null, problem is null ? null : $"The campaign is ready, but its first snapshot wasn't saved. {problem}");
            }
            catch (Sync.GitException e) { return new(null, e.Message); }
            catch (InvalidDataException) { return new(null, "This file can't be read. It may be damaged, or not a copy of a campaign."); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(null, $"The file couldn't be opened. {e.Message}"); }
        }
    }

    /// <summary>The campaigns on this PC that are on GitHub too, by the owner and name of their repository.</summary>
    public Dictionary<string, Campaign> Here()
    {
        var here = new Dictionary<string, Campaign>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in store.List()) if (Sync.Repository(c) is { } name) here.TryAdd(name, c);
        return here;
    }

    /// <summary>
    /// Deletes a campaign's folder from this PC, with its chats and backups. Nothing on GitHub is touched. It only counts for what
    /// the GM was shown. The folder leaves the library in one step, so a campaign is never left with half its files.
    /// </summary>
    public Deleted Delete(Campaign c, LocalCopy shown)
    {
        if (!available) return new("This is a throwaway copy. It is deleted when you stop the app.");
        lock (gate)
        {
            if (!available) return new(Closed);
            var gone = Path.Combine(library, Unwanted + Guid.NewGuid().ToString("N"));
            try
            {
                if (new DirectoryInfo(c.Folder).LinkTarget is not null) return new("This campaign's folder is a link to another place, so the app doesn't delete it.");
                if (sync.Release(c, shown, () => Move(c.Folder, gone)) is { } problem) return new(problem);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new($"Nothing was deleted, because something is still using the campaign's folder. Close any program that has it open, and wait for Claude if it is answering in a chat. {e.Message}");
            }
            store.Announce();
            try { Remove(gone); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(null, gone); }
            return new(null);
        }
    }

    /// <summary>The folder's name, with a number if there is one already.</summary>
    private string Free(string folder)
    {
        var slug = folder;
        for (var n = 2; Path.Exists(Path.Combine(library, slug)); n++) slug = $"{folder}-{n}";
        return slug;
    }

    /// <summary>Puts a campaign together out of sight, and moves it into place once it is complete. Returns a problem, if there was one.</summary>
    private string? Build(string slug, Func<Campaign, string?> fill)
    {
        var draft = Path.Combine(library, Unfinished + Guid.NewGuid().ToString("N"));
        try
        {
            // Left behind if the app was closed at the wrong moment, or if a file was in use.
            foreach (var old in new[] { Unfinished, Unwanted }.SelectMany(p => Directory.GetDirectories(library, p + "*"))) Remove(old);
            Directory.CreateDirectory(draft);
            if (fill(new Campaign { Folder = draft }) is { } problem) return problem;
            Move(draft, Path.Combine(library, slug));
        }
        catch (Sync.GitException e) { return e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"The campaign's files couldn't be written. {e.Message}"; }
        finally
        {
            try { Remove(draft); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The next new campaign tries again. */ }
        }
        store.Announce();
        return null;
    }

    /// <summary>
    /// The example's tag that fits this version of the app: the newest that isn't newer than the app. Null if there is none, and then the
    /// newest example is used. The tags are named after the app's versions, such as v0.1.0: see "Releases" in DESIGN.md.
    /// </summary>
    internal static string? For(Version app, string tags) => tags.Split('\n')
        .Select(line => System.Text.RegularExpressions.Regex.Match(line, @"\trefs/tags/(v(\d{1,6}\.\d{1,6}\.\d{1,6}))\s*$")).Where(m => m.Success)
        .Select(m => (Tag: m.Groups[1].Value, Version: Version.Parse(m.Groups[2].Value)))
        .Where(t => t.Version <= new Version(app.Major, app.Minor, Math.Max(app.Build, 0))).OrderByDescending(t => t.Version).Select(t => t.Tag).FirstOrDefault();

    private static bool IsNewer(Campaign c) =>
        Path.Combine(c.Folder, "campaign.md") is var file && File.Exists(file) && CampaignStore.Head(File.ReadAllText(file)).Format > CampaignStore.Format;

    private static string Clean(string name) => string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Puts the name in campaign.md, and keeps whatever else is in it.</summary>
    private static void Rename(string folder, string name)
    {
        var file = Path.Combine(folder, "campaign.md");
        var lines = File.Exists(file) ? File.ReadAllText(file).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').ToList() : [];
        // The part between the --- lines isn't text, and a comment in it looks like a title.
        var start = lines is ["---", ..] ? lines.IndexOf("---", 1) + 1 : 0;
        var title = lines.FindIndex(start, l => l.StartsWith("# "));
        if (title >= 0) lines[title] = $"# {name}"; else lines.Insert(start, $"# {name}");
        Write(folder, "campaign.md", string.Join('\n', lines) + "\n");
    }

    private static void Write(string folder, string file, string text) => File.WriteAllText(Path.Combine(folder, file), text, new UTF8Encoding(false));

    /// <summary>Windows refuses to move a folder while something, such as a virus scanner, is still reading in it.</summary>
    private static void Move(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
            try { Directory.Move(from, to); return; }
            catch (Exception e) when (attempt < 10 && !Path.Exists(to) && e is IOException or UnauthorizedAccessException) { Thread.Sleep(100 * attempt); }
    }

    private static void Remove(string folder)
    {
        if (!Directory.Exists(folder)) return;
        // Git marks its files as read-only, and Windows won't delete those.
        // What a link leads to isn't part of the campaign.
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(folder, "*", all)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, true);
    }
}
