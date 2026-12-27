using System.Text;

namespace FractalStories.Campaigns;

/// <summary>What came of making a campaign. A note is something the GM should know although the campaign was made.</summary>
public sealed record NewCampaign(string? Slug, string? Problem, string? Note = null);

/// <summary>
/// Makes campaigns in the library, empty or as the GM's own copy of the example. It never writes into a folder that is
/// already there. A campaign is put together out of sight, so one that fails halfway is never seen.
/// </summary>
public sealed class NewCampaigns(CampaignStore store, Sync sync, string library, string example, bool available = true)
{
    public const string ExampleName = "The Empty Ferry";
    private const string Unfinished = ".new-";
    private readonly object gate = new();

    /// <summary>False when the app runs on a throwaway copy, where a new campaign would be deleted with it.</summary>
    public bool Available => available;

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
            if (Refuse(name) is { } refused) return new(null, refused);
            var slug = FolderFor(name);
            var draft = Path.Combine(library, Unfinished + Guid.NewGuid().ToString("N"));
            try
            {
                // Left behind if the app was closed at the wrong moment.
                foreach (var old in Directory.GetDirectories(library, Unfinished + "*")) Remove(old);
                Directory.CreateDirectory(draft);
                var c = new Campaign { Folder = draft };
                if (fromExample)
                {
                    var got = Sync.Git(c, "clone", "--quiet", "--depth", "1", example, ".");
                    if (got.Code != 0) return new(null, $"The example couldn't be downloaded. {Sync.Reason(got)}");
                    // The copy is the GM's own, so it starts with a history of its own.
                    Remove(Path.Combine(draft, ".git"));
                }
                else
                {
                    Write(draft, ".gitignore", "# Chats and backups the app keeps on this PC\n.studio/\n*.md.tmp\n");
                    Write(draft, ".gitattributes", "* text=auto eol=lf\n*.png binary\n");
                }
                Rename(draft, name);
                var made = Sync.Git(c, "init", "--quiet", "-b", "main");
                if (made.Code != 0) return new(null, Sync.Reason(made));
                Move(draft, Path.Combine(library, slug));
            }
            catch (Sync.GitException e) { return new(null, e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(null, $"The campaign's files couldn't be written. {e.Message}"); }
            finally
            {
                try { Remove(draft); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The next new campaign tries again. */ }
            }

            var problem = sync.Snapshot(store.Load(slug)!, fromExample ? $"Start from {ExampleName}" : "Start the campaign");
            return new(slug, null, problem is null ? null : $"The campaign is ready, but its first snapshot wasn't saved. {problem}");
        }
    }

    private static string Clean(string name) => string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Puts the name in campaign.md, and keeps whatever else is in it.</summary>
    private static void Rename(string folder, string name)
    {
        var file = Path.Combine(folder, "campaign.md");
        var lines = File.Exists(file) ? File.ReadAllText(file).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').ToList() : [];
        var title = lines.FindIndex(l => l.StartsWith("# "));
        if (title >= 0) lines[title] = $"# {name}"; else lines.Insert(0, $"# {name}");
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
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, true);
    }
}
