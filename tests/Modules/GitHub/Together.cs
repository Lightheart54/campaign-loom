using CampaignLoom.Campaigns;
using CampaignLoom.Modules.GitHub;

namespace CampaignLoom.Tests.Modules.GitHub;

internal static class Together
{
    /// <summary>Saves and syncing that know each other, as in the app.</summary>
    public static (Saves, Sync) With(CampaignStore store, GitHubAccount? account = null)
    {
        Sync? sync = null;
        var saves = new Saves(store, () => sync);
        return (saves, sync = new Sync(store, saves, account));
    }
}
