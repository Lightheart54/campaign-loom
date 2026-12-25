using GmStudio.Campaigns;
using Microsoft.AspNetCore.Components;

namespace GmStudio.Components;

/// <summary>A page for one step of one session.</summary>
public abstract class SessionPage : CampaignPage
{
    [Parameter] public string SessionId { get; set; } = "";

    protected Session? session;
    protected string? notice;

    protected override void Reload()
    {
        base.Reload();
        session = campaign?.Sessions.FirstOrDefault(s => s.Id == SessionId);
    }

    protected void Save()
    {
        notice = null;
        Store.Save(campaign!, session!);
    }

    protected void GoTo(string step) => Nav.NavigateTo($"/c/{campaign!.Slug}/{session!.Id}/{step}");
    protected string? ThreadTitle(string? key) => campaign!.Threads.FirstOrDefault(t => t.Key == key)?.Title;
}
