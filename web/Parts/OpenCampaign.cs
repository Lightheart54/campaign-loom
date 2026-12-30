using CampaignLoom.Campaigns;
using Microsoft.AspNetCore.Components;

namespace CampaignLoom.Web.Parts;

/// <summary>A page inside a campaign. The campaign is read from the device once, and nothing here changes it.</summary>
public abstract class OpenCampaign : ComponentBase
{
    [Inject] protected Shelf Shelf { get; set; } = null!;
    [Parameter] public string Slug { get; set; } = "";

    protected Campaign? campaign;
    /// <summary>What is shown instead of the page. Null once the campaign is there.</summary>
    protected string? instead = "Opening the campaign…";

    protected override async Task OnParametersSetAsync()
    {
        campaign = await Shelf.Open(Slug);
        instead = campaign is null ? "That campaign isn't on this device." : campaign.Closed is not null ? "This campaign was saved by a newer version of Campaign Loom. Reload this page while you are online to get it." : null;
        if (instead is null) Find();
    }

    /// <summary>Looks up what the address names.</summary>
    protected virtual void Find() { }
}
