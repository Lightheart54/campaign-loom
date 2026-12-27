using FractalStories.Campaigns;
using Microsoft.AspNetCore.Components;

namespace FractalStories.Components;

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
    protected CampaignThread? Thread(string? key) => campaign!.Threads.FirstOrDefault(t => t.Key == key);
    protected string? ThreadTitle(string? key) => Thread(key)?.Title;
}
