namespace CampaignLoom.Campaigns;

/// <summary>One group in the left column. Only the GM's own folders can be renamed or removed.</summary>
public record TopicGroup(string Name, IReadOnlyList<IPage> Pages, bool Own = false);

/// <summary>
/// The left column. A page is in one place: the folder the GM put it in or, until then, the group for its kind.
/// </summary>
public static class Topics
{
    public const string Threads = "Threads", Characters = "Characters", Taste = "What the table enjoys";

    public static IReadOnlyList<TopicGroup> Own(Campaign c) =>
        c.Topics.Select(f => new TopicGroup(f.Name, f.Pages.Select(k => c.Find(k)).OfType<IPage>().Where(p => p is not Entry { State: FactState.Retired }).ToList(), true)).ToList();

    /// <summary>Pages of these kinds that the GM hasn't put in a folder.</summary>
    public static IReadOnlyList<CampaignThread> Loose(Campaign c, params string[] types)
    {
        var placed = c.Topics.SelectMany(f => f.Pages).ToHashSet();
        return c.Threads.Where(t => types.Contains(t.Type) && !placed.Contains(t.Key)).OrderBy(t => t.Title).ToList();
    }

    public static Folder? FolderOf(Campaign c, IPage p) => c.Topics.FirstOrDefault(f => f.Pages.Any(k => k == p.Key || p is Entry e && k == e.Was));

    /// <summary>Moves a page into a folder, before another page or at the end. Without a folder it goes back to the group for its kind.</summary>
    public static bool Move(Campaign c, string page, string? folder, string? before = null)
    {
        var it = c.Find(page);
        if (page == before || it is not (CampaignThread or Entry { Title: not null })) return false;
        var to = folder is null ? null : c.Topics.FirstOrDefault(f => f.Name == folder);
        if (folder is not null && to is null) return false;
        // The folder may still have it by the page it was before.
        var was = (it as Entry)?.Was;
        foreach (var f in c.Topics) f.Pages.RemoveAll(k => k == page || k == was);
        if (to is null) return true;
        var at = before is null ? -1 : to.Pages.FindIndex(k => k == before || c.Find(before) is Entry { Was: { } old } && k == old);
        to.Pages.Insert(at < 0 ? to.Pages.Count : at, page);
        return true;
    }

    /// <summary>What stops a folder from having this name, or null.</summary>
    public static string? NameProblem(Campaign c, string? name, string? now = null)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return "Give the folder a name.";
        return c.Topics.Any(f => f.Name != now && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? "There is already a folder with that name." : null;
    }

    public static void MoveFolder(Campaign c, string name, string before)
    {
        if (name == before || c.Topics.FirstOrDefault(f => f.Name == name) is not { } moved || c.Topics.All(f => f.Name != before)) return;
        c.Topics.Remove(moved);
        c.Topics.Insert(c.Topics.FindIndex(f => f.Name == before), moved);
    }
}
