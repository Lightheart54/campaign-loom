using CampaignLoom.Campaigns;
using Microsoft.AspNetCore.Components;

namespace CampaignLoom.Components;

/// <summary>A page for one step of one session.</summary>
public abstract class SessionPage : CampaignPage
{
    [Parameter] public string SessionId { get; set; } = "";

    /// <summary>The file name of the journal entry to show.</summary>
    [SupplyParameterFromQuery(Name = "entry")] public string? Entry { get; set; }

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

    protected void GoTo(string step) => Nav.NavigateTo(session!.StepUrl(campaign!, step));
    /// <summary>A page, or a stat block and such, that the session uses.</summary>
    protected IPage? Thread(string? key) => campaign!.Find(key);
    protected string? ThreadTitle(string? key) => Thread(key)?.Title;
}
