using System.Security.Cryptography;

namespace FractalStories.Campaigns;

/// <summary>
/// Copies every campaign to another folder, with its history, chats and backups, and checks each file. The originals are only
/// read. Nothing has its real name in the new folder until every copy has been checked. Every problem is an IOException or
/// UnauthorizedAccessException, with a message for the GM.
/// </summary>
public sealed class MoveLibrary(string from, string to)
{
    public const string Unfinished = ".moving-";

    private sealed record Item(string Path, long Size, DateTime Changed);
    private readonly List<string> placed = [];

    /// <summary>Returns how many campaigns are in the new folder because of this.</summary>
    public int Run()
    {
        // Left behind if the app was closed in the middle of a move.
        foreach (var old in Directory.GetDirectories(to, Unfinished + "*")) Remove(old);

        var campaigns = Directory.GetDirectories(from).Where(d => !Path.GetFileName(d).StartsWith('.')).Order().ToList();
        var before = campaigns.ToDictionary(c => c, Look);
        var todo = new List<string>();
        foreach (var c in campaigns)
        {
            var there = Path.Combine(to, Path.GetFileName(c));
            if (!Path.Exists(there)) todo.Add(c);
            // An earlier move that stopped at the very end leaves complete copies.
            else if (!Directory.Exists(there) || !Alike(c, before[c], there))
                throw new IOException($"There is already a different folder named {Path.GetFileName(c)} in {to}.");
        }

        var size = todo.Sum(c => before[c].Sum(i => i.Size));
        if (Free(to) is { } free && free < size + 50_000_000) throw new IOException($"There isn't enough space on that drive. The campaigns need {size / 1_000_000 + 50} MB.");

        var drafts = new List<(string Draft, string Name)>();
        try
        {
            foreach (var c in todo)
            {
                var draft = Path.Combine(to, Unfinished + Guid.NewGuid().ToString("N"));
                drafts.Add((draft, Path.GetFileName(c)));
                Copy(new(c), draft);
                if (!Alike(c, before[c], draft)) throw new IOException($"The copy of {Path.GetFileName(c)} isn't the same as the original.");
            }
            // Something outside the app, such as a text editor, can write in them meanwhile.
            foreach (var c in campaigns)
                if (!Look(c).SequenceEqual(before[c])) throw new IOException($"Something changed in {Path.GetFileName(c)} while it was being copied. Close other programs that use it, and try again.");
            foreach (var (draft, name) in drafts)
            {
                var place = Path.Combine(to, name);
                Place(draft, place);
                placed.Add(place);
            }
        }
        catch
        {
            foreach (var (draft, _) in drafts) TryRemove(draft);
            TakeBack();
            throw;
        }
        return campaigns.Count;
    }

    /// <summary>Removes the copies this move made, if it can't be finished after all.</summary>
    public void TakeBack()
    {
        foreach (var copy in placed) TryRemove(copy);
        placed.Clear();
    }

    /// <summary>Every file and folder in a campaign. Folders count, because Git needs some that are empty.</summary>
    private static List<Item> Look(string folder)
    {
        var top = new DirectoryInfo(folder);
        if (top.LinkTarget is not null) throw Linked(top);
        var found = new List<Item>();
        Add(top);
        return found.OrderBy(i => i.Path, StringComparer.Ordinal).ToList();

        void Add(DirectoryInfo d)
        {
            foreach (var x in d.EnumerateFileSystemInfos())
            {
                if (x.LinkTarget is not null) throw Linked(x);
                var path = Path.GetRelativePath(folder, x.FullName);
                if (x is FileInfo f) found.Add(new(path, f.Length, f.LastWriteTimeUtc));
                else { found.Add(new(path + "/", 0, default)); Add((DirectoryInfo)x); }
            }
        }
    }

    private static IOException Linked(FileSystemInfo x) => new($"{x.FullName} is a link to another place, so it can't be moved safely.");

    private static bool Alike(string original, List<Item> before, string copy)
    {
        var after = Look(copy);
        return after.Select(i => (i.Path, i.Size)).SequenceEqual(before.Select(i => (i.Path, i.Size)))
            && before.Where(i => !i.Path.EndsWith('/')).All(i => Sum(Path.Combine(original, i.Path)).SequenceEqual(Sum(Path.Combine(copy, i.Path))));
    }

    private static byte[] Sum(string file)
    {
        using var stream = File.OpenRead(file);
        return SHA256.HashData(stream);
    }

    private static void Copy(DirectoryInfo from, string to)
    {
        var made = Directory.CreateDirectory(to);
        foreach (var file in from.EnumerateFiles()) file.CopyTo(Path.Combine(to, file.Name));
        foreach (var folder in from.EnumerateDirectories()) Copy(folder, Path.Combine(to, folder.Name));
        // Git hides its folder on Windows.
        if (OperatingSystem.IsWindows() && from.Attributes.HasFlag(FileAttributes.Hidden)) made.Attributes |= FileAttributes.Hidden;
    }

    /// <summary>Windows refuses to move a folder while something, such as a virus scanner, is still reading in it.</summary>
    private static void Place(string draft, string place)
    {
        for (var attempt = 1; ; attempt++)
            try { Directory.Move(draft, place); return; }
            catch (Exception e) when (attempt < 10 && !Path.Exists(place) && e is IOException or UnauthorizedAccessException) { Thread.Sleep(100 * attempt); }
    }

    private static long? Free(string folder)
    {
        try { return new DriveInfo(folder).AvailableFreeSpace; }
        // A network folder without a drive letter can't be asked.
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static void Remove(string folder)
    {
        // Git marks its files as read-only, and Windows won't delete those.
        foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, true);
    }

    private static void TryRemove(string folder)
    {
        try { if (Directory.Exists(folder)) Remove(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The next move tries again. */ }
    }
}
