using CampaignLoom.Campaigns;

namespace CampaignLoom.Modules.Players;

/// <summary>
/// A part of a page that the GM can give to the players. A page, such as an item's, can hold secrets next to what players may see, so nothing of it goes
/// along before the GM chose it.
/// </summary>
public sealed record Share(string Id, string Label, string Text, Entry? Entry)
{
    private static readonly string[] Types = [ThreadType.Loot, ThreadType.Location, ThreadType.Npc, .. ThreadType.Former];

    /// <summary>Whether this can be shown to players. Of an entry, that is one with a name.</summary>
    public static bool CanShow(IPage? page) => page is Entry { Title: not null, State: not FactState.Retired } || page is CampaignThread t && Types.Contains(t.Type);

    public static string Url(Campaign c, IPage page) =>
        $"{PlayersModule.Url(c)}/show/{(page is Entry e ? Uri.EscapeDataString(e.Name) : $"page/{Uri.EscapeDataString(((CampaignThread)page).Name)}")}";

    /// <summary>All that is written on the page, in the order that it shows there. What was dropped isn't there.</summary>
    public static IReadOnlyList<Share> Of(Campaign c, CampaignThread t)
    {
        var entries = EntryPages.On(c, t).Where(e => e.State != FactState.Retired).OrderBy(e => e.State is null ? 1 : 0);
        return new[] { new Share("summary", "Description", t.Summary ?? "", null) }
            .Concat(entries.Select(e => new Share(e.Id, e.Title ?? (e.State is null ? "Journal" : FactState.Label(e.State)), Links.Remaining(e.Text), e)))
            .Append(new("body", "Notes", t.Body, null)).Where(p => !string.IsNullOrWhiteSpace(p.Text)).ToList();
    }

    /// <summary>What is chosen before the GM did anything: what the players know already.</summary>
    public static HashSet<string> AtFirst(IReadOnlyList<Share> all) => all.Where(p => p.Entry is { } e && Knowledge.IsPublic(e)).Select(p => p.Id).ToHashSet();
}
