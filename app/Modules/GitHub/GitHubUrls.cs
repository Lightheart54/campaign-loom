using CampaignLoom.Campaigns;
using CampaignLoom.Components;

namespace CampaignLoom.Modules.GitHub;

public static class GitHubUrls
{
    public static string Sync(Campaign c) => $"{c.Url()}/sync";
}
