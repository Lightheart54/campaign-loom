using FractalStories.Campaigns;

namespace FractalStories.Components;

/// <summary>What the boxes in notes.js know while the GM types: the pages to link to, and the names to point out.</summary>
public static class Writing
{
    public static object Names(Campaign c, IPage page, ThemeStore tints) => new
    {
        links = Links.Suggestions(c, page).Select(n => new { name = n.Name, kind = n.Page.Kind(), link = n.Link, style = tints.Style(n.Page) }),
        words = Mentions.Names(c, page).Select(n => new { word = n.Name, page = n.Pages.Count == 1 ? n.Pages[0].Title : $"{n.Name} ({n.Pages.Count} pages)", style = n.Pages.Count == 1 ? tints.Style(n.Pages[0]) : null }),
    };
}
