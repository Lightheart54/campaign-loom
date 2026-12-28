using CampaignLoom.Campaigns;
using Microsoft.AspNetCore.Components;

namespace CampaignLoom.Components;

/// <summary>A page inside a campaign. It always works from the files, and follows changes to them.</summary>
public abstract class CampaignPage : ComponentBase, IDisposable
{
    [Inject] protected CampaignStore Store { get; set; } = null!;
    [Inject] protected Saver Saver { get; set; } = null!;
    [Inject] protected ThemeStore Tints { get; set; } = null!;
    [Inject] protected NavigationManager Nav { get; set; } = null!;
    [Parameter] public string Slug { get; set; } = "";

    protected Campaign? campaign;

    protected override void OnInitialized()
    {
        Store.Changed += Refresh;
        // Names are drawn in colors that depend on the theme.
        Tints.Changed += Refresh;
    }

    protected override void OnParametersSet() => Reload();
    protected virtual void Reload()
    {
        campaign = Store.Load(Slug);
        if (campaign is not { Closed: not null } || TakesClosed) return;
        // The first page says why it can't be opened.
        campaign = null;
        Nav.NavigateTo("/", replace: true);
    }

    /// <summary>True for a page that also works for a campaign that can't be opened.</summary>
    protected virtual bool TakesClosed => false;

    private void Refresh() => _ = InvokeAsync(() => { Reload(); StateHasChanged(); });

    public virtual void Dispose()
    {
        Store.Changed -= Refresh;
        Tints.Changed -= Refresh;
    }
}

public static class Urls
{
    public static string Url(this IPage page, Campaign c) => page switch
    {
        CampaignThread t => $"/t/{Uri.EscapeDataString(c.Slug)}/{Uri.EscapeDataString(t.Name)}",
        Session s => s.StepUrl(c, StepFor(s)),
        Brainstorm b => $"/b/{Uri.EscapeDataString(c.Slug)}/{Uri.EscapeDataString(b.Name)}",
        Entry e => EntryUrl(c, e),
        _ => c.Url(),
    };

    public static string Url(this Campaign c) => $"/c/{Uri.EscapeDataString(c.Slug)}";
    public static string StepUrl(this Session s, Campaign c, string step) => $"{c.Url()}/{Uri.EscapeDataString(s.Id)}/{step}";
    /// <summary>The app's own pages, with a way back to the page the GM is on.</summary>
    public static string ColorsUrl(NavigationManager nav) => $"/colors?back={Here(nav)}";
    public static string ClaudeUrl(NavigationManager nav) => $"/claude?back={Here(nav)}";
    public static string GuideUrl(NavigationManager nav) => $"/guide?back={Here(nav)}";
    public static string FeedbackUrl(NavigationManager nav) => $"/feedback?back={Here(nav)}";
    private static string Here(NavigationManager nav) => Uri.EscapeDataString("/" + nav.ToBaseRelativePath(nav.Uri));

    /// <summary>The page to go back to. Only a place in this app, because anyone can write a link.</summary>
    public static string Back(string? url) => url is { Length: > 1 } b && b[0] == '/' && b[1] is not ('/' or '\\') ? b : "/";

    public static string NewBrainstormUrl(Campaign c, IPage? from = null) => $"/b/{Uri.EscapeDataString(c.Slug)}/new{(from is null ? "" : $"?from={Uri.EscapeDataString(from.Key)}")}";
    /// <summary>Where a brainstorm or a journal entry is put in its place.</summary>
    public static string OrganizeUrl(Campaign c, IPage from) => $"/organize/{Uri.EscapeDataString(c.Slug)}?from={Uri.EscapeDataString(from.Key)}";
    public static string SyncUrl(Campaign c) => $"{c.Url()}/sync";
    public static string HistoryUrl(Campaign c) => $"{c.Url()}/history";
    public static string DeleteUrl(Campaign c) => $"/delete/{Uri.EscapeDataString(c.Slug)}";
    public static string KindUrl(Campaign c, string type) => $"/r/{Uri.EscapeDataString(c.Slug)}/{type}";

    /// <summary>The step a session is on. One that was only imported to be debriefed has no planning steps.</summary>
    public static string StepFor(Session s) => s.Step switch
    {
        "interview" or "threads" or "concept" or "prep" => s.Step, "run" => "prep", _ => "debrief",
    };

    /// <summary>Where a [[link]] goes. One that leads nowhere, or to several pages, opens a page that asks.</summary>
    public static string LinkUrl(Campaign c, string target, IReadOnlyList<IPage> found, IPage? from) =>
        found.Count == 1 ? found[0].Url(c)
            : $"/link/{Uri.EscapeDataString(c.Slug)}?name={Uri.EscapeDataString(target)}{(from is null ? "" : $"&from={Uri.EscapeDataString(from.Key)}")}";

    /// <summary>Its home, or another page that shows it, with the entry opened in the journal.</summary>
    public static string EntryUrl(Campaign c, Entry e, IPage? on = null) =>
        (on is not null and not Unplaced && EntryPages.Shows(on, e) ? on.Url(c) : EntryPages.Home(c, e) switch
        {
            // It is only in the list of its kind.
            Unplaced => KindUrl(c, e.Kind ?? EntryKind.StatBlock), { } home => home.Url(c), _ => "",
        }) + "?entry=" + Uri.EscapeDataString(e.Name);

    public static string Kind(this IPage page) => Links.Label(page);
}
