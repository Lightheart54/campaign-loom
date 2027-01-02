using CampaignLoom.Campaigns;
using CampaignLoom.Components;
using Microsoft.AspNetCore.Components;

namespace CampaignLoom.Modules.Sessions;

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

    /// <summary>False if it wasn't saved. The top of the page says why.</summary>
    protected bool Save()
    {
        notice = null;
        return Saver.Save(campaign!, session!);
    }

    /// <summary>
    /// Makes a change to the session as it is in the files now, and saves it. Use this for anything the GM typed or tapped, or Claude sent:
    /// the page can be a moment behind, and then a plain save would be refused. The change has to look up what it needs in <see cref="session"/>.
    /// </summary>
    protected bool Change(Action change)
    {
        // Nothing else in the app can save in between, so two tabs can both add a note at the same moment.
        return Store.Locked(() =>
        {
            Reload();
            if (session is null) return false;
            change();
            return Save();
        });
    }

    /// <summary>The same for a change that reaches other pages too. It returns those, and they are saved with the session.</summary>
    protected bool Change(Func<Campaign, Session, IEnumerable<IPage>> change) => Store.Locked(() =>
    {
        Reload();
        if (session is null) return false;
        notice = null;
        return Saver.Try(() => Planning.SessionThings.Save(Store, campaign!, session, change));
    });

    protected void GoTo(string step) => Nav.NavigateTo(session!.StepUrl(campaign!, step));
    /// <summary>A page, or a stat block and such, that the session uses.</summary>
    protected IPage? Thread(string? key) => campaign!.Find(key);
    protected string? ThreadTitle(string? key) => Thread(key)?.Title;
}
