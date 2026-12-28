using CampaignLoom.Campaigns;

namespace CampaignLoom.Components;

/// <summary>What a module's part of the form for a new campaign has to know, and what it can do once the campaign is made.</summary>
public sealed class NewCampaignForm
{
    public string Name { get; set; } = "";
    public bool Busy { get; set; }
    /// <summary>Runs when the campaign is ready. Returns something the GM should know, if there is anything.</summary>
    public Func<Campaign, Task<string?>>? Then { get; set; }
    /// <summary>Shows what is being done on the button.</summary>
    public Action<string> Say { get; set; } = _ => { };
}
