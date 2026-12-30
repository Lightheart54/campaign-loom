namespace CampaignLoom.Campaigns;

/// <summary>Where the app's own addresses start.</summary>
public static class Address
{
    /// <summary>Empty for the PC app, which has a site to itself. The web app is in a folder of campaignloom.net, and sets this once as it starts.</summary>
    public static string Root { get; set; } = "";
}
