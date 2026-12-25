using GmStudio.Campaigns;
using Microsoft.AspNetCore.Components;

namespace GmStudio.Components;

/// <summary>A page for one step of one session. It always works from the files, and follows changes to them.</summary>
public abstract class SessionPage : ComponentBase, IDisposable
{
    [Inject] protected CampaignStore Store { get; set; } = null!;
    [Inject] protected NavigationManager Nav { get; set; } = null!;
    [Parameter] public string Slug { get; set; } = "";
    [Parameter] public string SessionId { get; set; } = "";

    protected Campaign? campaign;
    protected Session? session;
    protected string? notice;

    protected override void OnInitialized() => Store.Changed += Refresh;
    protected override void OnParametersSet() => Reload();

    protected void Reload()
    {
        campaign = Store.Load(Slug);
        session = campaign?.Sessions.FirstOrDefault(s => s.Id == SessionId);
    }

    private void Refresh() => _ = InvokeAsync(() => { Reload(); StateHasChanged(); });

    protected void Save()
    {
        notice = null;
        Store.Save(campaign!, session!);
    }

    protected void GoTo(string step) => Nav.NavigateTo($"/c/{campaign!.Slug}/{session!.Id}/{step}");
    protected string? ThreadTitle(string? key) => campaign!.Threads.FirstOrDefault(t => t.Key == key)?.Title;

    public void Dispose() => Store.Changed -= Refresh;
}
