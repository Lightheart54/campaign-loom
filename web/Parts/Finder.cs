using CampaignLoom.Campaigns;
using CampaignLoom.Components;

namespace CampaignLoom.Web.Parts;

/// <summary>Finds pages by their names, then entries by their words.</summary>
public static class Finder
{
    public sealed record Found(string Name, string About, string Url);

    public static IReadOnlyList<Found> Find(Campaign c, string words)
    {
        bool Has(string text) => text.Contains(words, StringComparison.OrdinalIgnoreCase);
        var pages = c.Pages.Concat(c.Named).Where(p => p.Names.Any(Has)).OrderByDescending(p => p.Title.StartsWith(words, StringComparison.OrdinalIgnoreCase)).ThenBy(p => p.Title)
            .Take(20).Select(p => new Found(p.Title, p.Kind(), p.Url(c)));
        var entries = c.Pages.Append(c.Unplaced).SelectMany(p => p.Entries.Where(e => e.State != FactState.Retired && Has(Links.Said(e.Text)))
            .Select(e => new Found(Links.ShortTitle(Links.Said(e.State is null ? Links.Remaining(e.Text) : e.Text), 90), $"{(e.Kind is null ? FactState.Label(e.State) : EntryKind.Label(e.Kind))}, {p.Title}", Urls.EntryUrl(c, e))))
            .Take(20);
        return [.. pages, .. entries];
    }
}
