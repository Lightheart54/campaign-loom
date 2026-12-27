using System.Globalization;
using System.Text.RegularExpressions;

namespace CampaignLoom.Campaigns;

/// <summary>One save of a campaign: a snapshot, with the files that were different from the save before it.</summary>
public sealed record PastSave(string Id, DateTimeOffset When, string Note, List<(string Path, string Kind)> Files)
{
    /// <summary>True if the campaign is on GitHub, but this save isn't there yet.</summary>
    public bool Waiting { get; init; }
}

public sealed partial class Sync
{
    /// <summary>The note a save gets if the GM doesn't write one.</summary>
    public const string NoNote = "Snapshot";

    [GeneratedRegex("^[0-9a-f]{40,64}$")] private static partial Regex SaveId();

    /// <summary>
    /// The campaign's saves, the latest first. What came in from GitHub at once is one save here, because it changed this campaign at once.
    /// </summary>
    public (List<PastSave> Saves, string? Problem) History(Campaign c, int most)
    {
        lock (For(c).Gate)
            try
            {
                Branch(c);
                if (Id(c, "HEAD") is not { } head) return ([], null);
                // The GM's own Git settings could change what this prints.
                var parts = Must(Git(c, "-c", "log.showSignature=false", "-c", "log.showRoot=true", "-c", "color.ui=false", "log", "--first-parent", "--diff-merges=first-parent",
                    "--no-renames", "--name-status", "-z", $"--max-count={most}", "--format=%x01%H%x1f%aI%x1f%s", head)).Split('\0');
                var synced = Git(c, "remote", "get-url", "origin").Code == 0;
                var waiting = synced ? Must(Git(c, "rev-list", head, "--not", "--remotes=origin")).Split('\n').ToHashSet() : [];
                var saves = new List<PastSave>();
                for (var n = 0; n < parts.Length; n++)
                {
                    var part = parts[n].TrimStart('\n');
                    if (part.StartsWith('\u0001'))
                    {
                        var about = part[1..].Split('\u001f', 3);
                        saves.Add(new(about[0], DateTimeOffset.Parse(about[1], CultureInfo.InvariantCulture), about[2], []) { Waiting = waiting.Contains(about[0]) });
                    }
                    else if (part.Length > 0 && n + 1 < parts.Length) saves[^1].Files.Add((parts[++n], Kind(part)));
                }
                return (saves, null);
            }
            catch (GitException e) { return ([], e.Message); }
    }

    /// <summary>What changed in a save, with the names a GM knows the files by.</summary>
    public List<SyncChange> Changes(Campaign c, PastSave save)
    {
        try { return Titles(c, save.Files, save.Id, Id(c, $"{save.Id}^1")); }
        catch (GitException) { return []; }
    }

    /// <summary>What a save changed in one file. Null if that save isn't in this campaign's history, or didn't change the file.</summary>
    public SyncView? Past(Campaign c, string save, string path)
    {
        try
        {
            if (!SaveId().IsMatch(save) || Git(c, "merge-base", "--is-ancestor", save, "HEAD").Code != 0) return null;
            var before = Id(c, $"{save}^1");
            var kind = Diff(c, before ?? Empty(c), save).FirstOrDefault(x => x.Path == path).Kind;
            if (kind is null) return null;
            var (b, a) = (Blob(c, before, path), Blob(c, save, path));
            return Compared(path, kind, b is null ? null : Read(c, $"- {b}"), a is null ? null : Read(c, $"- {a}"), $"{b}:{a}");
        }
        catch (GitException) { return null; }
    }

    /// <summary>What a list of files is about, in a few words, such as "2 entries and 1 page".</summary>
    public static string Summary(IReadOnlyList<(string Path, string Kind)> files)
    {
        static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
        var parts = files.GroupBy(f => f.Path.Split('/') is [var folder, _, ..] ? folder : "").Select(g => (g.Key, N: g.Count()))
            .GroupBy(g => g.Key switch { "entries" => 0, "threads" => 1, "sessions" => 2, "images" => 3, _ => 4 }, g => g.N).OrderBy(g => g.Key)
            .Select(g => (g.Key, N: g.Sum())).Select(g => g.Key switch
            {
                0 => Count(g.N, "entry", "entries"), 1 => Count(g.N, "page", "pages"), 2 => Count(g.N, "session", "sessions"),
                3 => Count(g.N, "picture", "pictures"), _ => Count(g.N, "other file", "other files"),
            }).ToList();
        return parts.Count switch { 0 => "Nothing changed", 1 => parts[0], _ => $"{string.Join(", ", parts.SkipLast(1))} and {parts[^1]}" };
    }
}
