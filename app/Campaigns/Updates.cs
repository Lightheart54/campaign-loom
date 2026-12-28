using System.Text;

namespace CampaignLoom.Campaigns;

/// <summary>
/// Brings a campaign's files from an older format to the one this app uses, one format at a time. It runs by itself when a campaign is read.
/// </summary>
public static class Updates
{
    /// <summary>
    /// What each format needs: the first step goes from format 0, which is a campaign without a number, to format 1, and so on. A step gets
    /// the campaign's folder. It may only write markdown files, because only those are in the backup. It has to be safe to run again on files that
    /// it has already changed, because the PC can be switched off halfway. The number in campaign.md is written after it.
    /// </summary>
    internal static readonly IReadOnlyList<Action<string>> Steps =
    [
        // Format 1 only added the number itself.
        _ => { },
        // Format 2 made stat blocks, maps, handouts and rules kinds of entry.
        f => { KindsOfEntry.FreeNames(f); KindsOfEntry.Convert(f); },
        // Format 3 added brainstorms. An older campaign has none, so only the number changes.
        _ => { },
    ];

    /// <summary>
    /// Updates a campaign. Returns a problem, or null once it is in the newest format. After a problem, the files are as they were.
    /// </summary>
    internal static string? Run(string folder, int from, IReadOnlyList<Action<string>> steps)
    {
        var backup = Path.Combine(folder, ".studio", "backups", $"format-{from}-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
        try
        {
            foreach (var file in Files(folder)) Copy(folder, file, backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Its files couldn't be backed up first, so nothing was changed. {e.Message}"; }

        try
        {
            for (var n = from; n < steps.Count; n++)
            {
                steps[n](folder);
                Number(Path.Combine(folder, "campaign.md"), n + 1);
            }
            return null;
        }
        // Whatever goes wrong in a step, the campaign has to be put back.
        catch (Exception e)
        {
            try
            {
                foreach (var file in Files(folder).Where(f => !File.Exists(Path.Combine(backup, f)))) File.Delete(Path.Combine(folder, file));
                foreach (var file in Files(backup)) Copy(backup, file, folder);
                return $"Its files were put back as they were. {e.Message}";
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return $"{e.Message} Its files couldn't be put back either: {x.Message} They are safe in {backup}."; }
        }
    }

    /// <summary>The markdown files of a campaign. Nothing in .git or .studio is part of it.</summary>
    private static List<string> Files(string folder)
    {
        // What a link leads to isn't part of the campaign.
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.GetDirectories(folder).Where(d => !Path.GetFileName(d).StartsWith('.')).SelectMany(d => Directory.GetFiles(d, "*.md", all))
            .Concat(Directory.GetFiles(folder, "*.md")).Select(f => Path.GetRelativePath(folder, f)).ToList();
    }

    private static void Copy(string from, string file, string to)
    {
        var target = Path.Combine(to, file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(from, file), target, true);
    }

    /// <summary>Writes the number in campaign.md, and leaves every other line as it is.</summary>
    private static void Number(string file, int format)
    {
        var text = File.ReadAllText(file);
        var end = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Split('\n').ToList();
        var line = $"format: {format}{end[..^1]}";
        if (lines[0].TrimEnd('\r') != "---") text = $"---{end}format: {format}{end}---{end}{text}";
        else
        {
            var close = lines.FindIndex(1, l => l.TrimEnd('\r') == "---");
            var old = lines.FindIndex(1, l => l.StartsWith("format:"));
            if (old > 0 && old < close) lines[old] = line; else lines.Insert(1, line);
            text = string.Join('\n', lines);
        }
        if (CampaignStore.Head(text) is var head && (head.Format != format || head.Problem is not null)) throw new InvalidDataException("The format number couldn't be written in campaign.md.");
        var temp = file + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, file, overwrite: true);
    }
}
