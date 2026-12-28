using System.IO.Compression;
using System.Security.Cryptography;

namespace CampaignLoom.Campaigns;

/// <summary>What came of putting a campaign in one file. File is a temporary one, and whoever asked for it removes it.</summary>
public sealed record MadeCopy(string? File, string? Problem);

/// <summary>
/// Puts a whole campaign in one zip file, and takes it out again: its files, changes that aren't in a snapshot, chats, backups and history.
/// The history goes in as a Git bundle, which holds nothing but snapshots. A repository's own folder can also hold settings that run
/// programs, and a copy can come from someone else.
/// </summary>
public sealed class Copies(CampaignStore store, Saves saves)
{
    /// <summary>In a folder that is never in a snapshot, so it can't be one of the campaign's own files.</summary>
    private const string History = ".studio/history.bundle";
    /// <summary>The most that is taken out of a file, so a crafted one can't fill the drive.</summary>
    internal const long Most = 4L << 30;
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);

    /// <summary>The name the file gets, unless the GM types another.</summary>
    public static string FileName(Campaign c, DateTime day)
    {
        var name = string.Join(' ', c.Name.Split([.. "<>:\"/\\|?* ", .. Enumerable.Range(0, 32).Select(n => (char)n)], StringSplitOptions.RemoveEmptyEntries)).Trim('.');
        return $"{(name.Length == 0 ? c.Slug : name)} {day:yyyy-MM-dd}.zip";
    }

    /// <summary>Makes the file and reads it back before saying that it worked. Nothing in the campaign changes.</summary>
    public MadeCopy Make(Campaign c)
    {
        var work = Directory.CreateTempSubdirectory("campaign-loom-copy-").FullName;
        var file = Path.Combine(Path.GetTempPath(), $"campaign-loom-{Guid.NewGuid():N}.zip");
        var done = false;
        try
        {
            // No snapshot, sync or save may change the campaign halfway.
            saves.Held(c, () => store.Locked(() =>
            {
                var bundle = Path.Combine(work, "history.bundle");
                var head = Bundle(c, bundle);
                var sums = new Dictionary<string, byte[]>();
                using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
                {
                    foreach (var f in Files(new(c.Folder)))
                        if (Path.GetRelativePath(c.Folder, f.FullName).Replace('\\', '/') is var name && name != History) sums[name] = Put(zip, name, f);
                    if (head is not null) sums[History] = Put(zip, History, new(bundle));
                }
                using (var zip = ZipFile.OpenRead(file))
                {
                    if (zip.Entries.Count != sums.Count) throw new IOException("The copy isn't complete.");
                    foreach (var e in zip.Entries)
                    {
                        using var stream = e.Open();
                        if (!SHA256.HashData(stream).SequenceEqual(sums[e.FullName])) throw new IOException($"The copy of {e.FullName} isn't the same as the original.");
                    }
                }
                if (head is not null && Unbundle(new() { Folder = Directory.CreateDirectory(Path.Combine(work, "check")).FullName }, bundle) != head)
                    throw new IOException("The history in the copy isn't the same as the original.");
                return 0;
            }));
            done = true;
            return new(file, null);
        }
        catch (Saves.GitException e) { return new(null, $"No copy was made. {e.Message}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return new(null, $"No copy was made. {e.Message}"); }
        finally
        {
            Clear(work);
            if (!done) File.Delete(file);
        }
    }

    /// <summary>The text of the campaign.md in a copy, or null if it has none. Throws if this isn't a copy of a campaign.</summary>
    internal static string? About(ZipArchive zip)
    {
        if (!zip.Entries.Any(e => e.FullName == "campaign.md" || CampaignStore.Kinds.Any(k => e.FullName.StartsWith(k + "/"))))
            throw new Saves.GitException("This isn't a copy of a campaign.");
        if (zip.GetEntry("campaign.md") is not { } about) return null;
        if (about.Length > 1_000_000) throw new Saves.GitException("This isn't a copy of a campaign.");
        using var reader = new StreamReader(about.Open());
        return reader.ReadToEnd();
    }

    /// <summary>Fills an empty folder from a copy. Returns false if the copy had no history. It is never tied to a repository on GitHub.</summary>
    internal static bool Unpack(ZipArchive zip, Campaign into)
    {
        var left = Most;
        foreach (var e in zip.Entries)
        {
            var parts = e.FullName.TrimEnd('/').Split('/');
            // Nothing may land outside the folder, or in a place where Git looks for its own settings.
            if (e.FullName.IndexOfAny(['\\', ':', '\0']) >= 0 || parts.Any(p => p.Trim(' ', '.').Length == 0 || p.TrimEnd(' ', '.').ToLowerInvariant() is var low && (low == ".git" || low.StartsWith("git~"))))
                throw new Saves.GitException($"It wasn't opened, because it has something in it that a copy of a campaign never has: {e.FullName}");
            var path = Path.Combine([into.Folder, .. parts]);
            if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var from = e.Open();
            using var to = new FileStream(path, FileMode.CreateNew);
            var buffer = new byte[81920];
            for (int n; (n = from.Read(buffer)) > 0; to.Write(buffer, 0, n))
                if ((left -= n) < 0) throw new Saves.GitException("It wasn't opened, because it is too big for a campaign.");
        }
        Forget(into.Folder);

        var bundle = Path.Combine(into.Folder, ".studio", "history.bundle");
        if (!File.Exists(bundle))
        {
            Saves.Must(Saves.Git(into, "init", "--quiet", "-b", "main"));
            return false;
        }
        Unbundle(into, bundle);
        File.Delete(bundle);
        // The files are there already. What wasn't in a snapshot when the copy was made still isn't.
        Saves.Must(Saves.Git(into, "reset", "--quiet"));
        return true;
    }

    /// <summary>
    /// Claude Code's own conversations stay with the campaign the copy was made from, or both would write in the same one. A chat goes on
    /// from the messages the app kept.
    /// </summary>
    private static void Forget(string folder)
    {
        var chats = Path.Combine(folder, ".studio", "chats");
        if (!Directory.Exists(chats)) return;
        foreach (var name in Directory.GetFiles(chats, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)))
            if (Chat.ChatLog.Load(folder, name) is { SessionId: not null } chat)
            {
                chat.SessionId = null;
                chat.Save(folder, name);
            }
    }

    /// <summary>Puts every snapshot that led to the campaign as it is now in one file. Returns the latest one's id, or null if there is none.</summary>
    private static string? Bundle(Campaign c, string file)
    {
        // Without a repository of its own, Git would answer for one around it.
        if (!Path.Exists(Path.Combine(c.Folder, ".git"))) return null;
        Saves.Must(Saves.Git(c, "rev-parse", "--git-dir"));
        if (Saves.Id(c, "HEAD") is not { } head) return null;
        Saves.Must(Saves.Git(c, Patience, "bundle", "create", "--quiet", file, "HEAD"));
        return head;
    }

    /// <summary>Makes a repository in a folder, with the history from a bundle on its main branch. Returns the latest snapshot's id.</summary>
    private static string Unbundle(Campaign into, string file)
    {
        Saves.Must(Saves.Git(into, "init", "--quiet", "-b", "main"));
        // A copy can come from someone else, and a link in it could lead to any file on this PC.
        Saves.Must(Saves.Git(into, "config", "core.symlinks", "false"));
        Saves.Must(Saves.Git(into, Patience, "fetch", "--quiet", "--no-tags", file, "HEAD"));
        var head = Saves.Id(into, "FETCH_HEAD") ?? throw new Saves.GitException("The history in the copy can't be read.");
        Saves.Must(Saves.Git(into, "update-ref", "refs/heads/main", head));
        return head;
    }

    private static IEnumerable<FileInfo> Files(DirectoryInfo folder)
    {
        foreach (var x in folder.EnumerateFileSystemInfos())
        {
            // Its history is copied as a bundle.
            if (x.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            if (x.LinkTarget is not null) throw new IOException($"{x.FullName} is a link to another place, so it can't be copied safely.");
            if (x is DirectoryInfo d) { foreach (var f in Files(d)) yield return f; }
            else if (x is FileInfo f && !x.Name.EndsWith(".tmp")) yield return f;
        }
    }

    /// <summary>Adds a file, and returns the checksum of what was read.</summary>
    private static byte[] Put(ZipArchive zip, string name, FileInfo file)
    {
        // Pictures and history are packed already.
        var entry = zip.CreateEntry(name, name.EndsWith(".md") || name.EndsWith(".json") ? CompressionLevel.Optimal : CompressionLevel.Fastest);
        // A zip file can't hold an earlier date.
        if (file.LastWriteTime.Year is >= 1980 and < 2108) entry.LastWriteTime = file.LastWriteTime;
        using var from = file.OpenRead();
        using var to = entry.Open();
        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        for (int n; (n = from.Read(buffer)) > 0; to.Write(buffer, 0, n)) sum.AppendData(buffer, 0, n);
        return sum.GetHashAndReset();
    }

    private static void Clear(string folder)
    {
        try
        {
            // Git marks its files as read-only, and Windows won't delete those.
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Windows clears it out with the other temporary files. */ }
    }
}

public static class CopyRoutes
{
    /// <summary>Hands the browser a copy, which saves it where the GM chooses.</summary>
    public static void MapCopies(this WebApplication app) => app.MapGet("/copy/{slug}", (string slug, HttpRequest request, CampaignStore store, Copies copies) =>
    {
        // Another site can't send this header without asking first, and the app never says yes.
        if (request.Headers["X-Gm-Studio"] != "1" || store.Load(slug) is not { } c) return Results.NotFound();
        var made = copies.Make(c);
        return made.File is null ? Results.Text(made.Problem, statusCode: StatusCodes.Status409Conflict)
            : Results.File(new FileStream(made.File, FileMode.Open, FileAccess.Read, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous), "application/zip");
    });
}
