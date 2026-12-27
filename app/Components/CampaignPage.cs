using GmStudio.Campaigns;
using Microsoft.AspNetCore.Components;

namespace GmStudio.Components;

/// <summary>A page inside a campaign. It always works from the files, and follows changes to them.</summary>
public abstract class CampaignPage : ComponentBase, IDisposable
{
    [Inject] protected CampaignStore Store { get; set; } = null!;
    [Inject] protected NavigationManager Nav { get; set; } = null!;
    [Parameter] public string Slug { get; set; } = "";

    protected Campaign? campaign;

    protected override void OnInitialized() => Store.Changed += Refresh;
    protected override void OnParametersSet() => Reload();
    protected virtual void Reload() => campaign = Store.Load(Slug);

    private void Refresh() => _ = InvokeAsync(() => { Reload(); StateHasChanged(); });

    public void Dispose() => Store.Changed -= Refresh;
}

public static class Urls
{
    public static string Url(this IPage page, Campaign c) => page switch
    {
        CampaignThread t => $"/t/{Uri.EscapeDataString(c.Slug)}/{Uri.EscapeDataString(t.Name)}",
        Session s => $"/c/{Uri.EscapeDataString(c.Slug)}/{Uri.EscapeDataString(s.Id)}/notes",
        _ => $"/c/{Uri.EscapeDataString(c.Slug)}",
    };

    /// <summary>Where a [[link]] goes. One that leads nowhere, or to several pages, opens a page that asks.</summary>
    public static string LinkUrl(Campaign c, string target, IReadOnlyList<IPage> found, IPage? from) =>
        found.Count == 1 ? found[0].Url(c)
            : $"/link/{Uri.EscapeDataString(c.Slug)}?name={Uri.EscapeDataString(target)}{(from is null ? "" : $"&from={Uri.EscapeDataString(from.Key)}")}";

    /// <summary>The place on its thread's page where an entry is shown.</summary>
    public static string EntryUrl(Campaign c, Entry e) =>
        (c.Threads.FirstOrDefault(t => t.Entries.Contains(e))?.Url(c) ?? "") + "#" + e.Name;

    public static string Kind(this IPage page) => page is CampaignThread t ? ThreadType.Label(t.Type) : "Session";
}
