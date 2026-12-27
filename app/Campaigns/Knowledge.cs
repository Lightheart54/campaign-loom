namespace FractalStories.Campaigns;

/// <summary>
/// Who knows an entry: only the GM, chosen characters, or all the players. It is separate from how certain the entry is,
/// so it can be changed at any time, in any direction, even for what play established.
/// </summary>
public static class Knowledge
{
    public const string Party = "party";

    /// <summary>All the players know it. Nothing else may go in something written for them, such as a recap.</summary>
    public static bool IsPublic(Entry e) => e.KnownBy.Contains(Party, StringComparer.OrdinalIgnoreCase);

    /// <summary>The characters named in the file. A name the campaign has no page for is kept as it is written.</summary>
    public static IReadOnlyList<(string Value, CampaignThread? Page)> Characters(Campaign c, Entry e) =>
        e.KnownBy.Where(k => !IsParty(k)).Select(k => (k, c.Threads.FirstOrDefault(t => Means(k, t)))).ToList();

    public static bool Knows(Entry e, CampaignThread t) => e.KnownBy.Any(k => Means(k, t));

    /// <summary>The GM's choices: the player characters in play, and any other character that already knows it.</summary>
    public static IReadOnlyList<CampaignThread> Choices(Campaign c, Entry e) =>
        c.Threads.Where(t => t is { Type: ThreadType.Pc, IsLive: true } || Knows(e, t)).OrderBy(t => t.Title).ToList();

    /// <summary>Characters who already knew it stay in the file, so taking this back doesn't lose them.</summary>
    public static void TellEveryone(Entry e)
    {
        if (!IsPublic(e)) e.KnownBy.Add(Party);
    }

    /// <summary>Leaves only the chosen characters, or only the GM if there are none.</summary>
    public static void HideFromParty(Entry e) => e.KnownBy.RemoveAll(IsParty);

    public static void HideFromAll(Entry e) => e.KnownBy.Clear();

    /// <summary>Tells one character, or takes that back. Either way the party as a whole no longer knows.</summary>
    public static void Toggle(Entry e, CampaignThread t)
    {
        HideFromParty(e);
        if (e.KnownBy.RemoveAll(k => Means(k, t)) == 0) e.KnownBy.Add(t.Key);
    }

    /// <summary>For the GM: "All players", "GM only" or the characters' names.</summary>
    public static string Label(Campaign c, Entry e) =>
        IsPublic(e) ? "All players" : Characters(c, e) is { Count: > 0 } who ? Join(who.Select(w => w.Page?.Title ?? w.Value).Distinct().ToList()) : "GM only";

    public static string ForClaude(Campaign c, Entry e) =>
        IsPublic(e) ? "all the players know" : e.KnownBy.Count == 0 ? "only the GM knows" : $"known only to {Label(c, e)}, not to the rest of the party";

    private static string Join(IReadOnlyList<string> names) => names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    private static bool IsParty(string who) => who.Equals(Party, StringComparison.OrdinalIgnoreCase);

    private static bool Means(string who, CampaignThread t) =>
        t.Names.Append(t.Key).Append(t.Name).Contains(who, StringComparer.OrdinalIgnoreCase);
}
