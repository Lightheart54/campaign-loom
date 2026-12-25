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

public static class Links
{
    public static string Url(this CampaignThread t, Campaign c) =>
        $"/t/{Uri.EscapeDataString(c.Slug)}/{Uri.EscapeDataString(t.Name)}";
}
