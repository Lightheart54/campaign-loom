using CampaignLoom.Campaigns;
using Microsoft.AspNetCore.DataProtection;

namespace CampaignLoom.Modules.GitHub;

/// <summary>Keeps a private copy of a campaign on GitHub, and brings campaigns in from there. Saving on this PC doesn't need it.</summary>
public sealed class GitHubModule : Module
{
    public override string Id => "github";
    public override string Name => "GitHub";
    public override string About => "Keep a private copy of a campaign on GitHub, and sync it between PCs. Without it, everything is still saved on this PC, with its history.";
    public override IReadOnlyDictionary<Place, Type> Adds { get; } = new Dictionary<Place, Type>
    {
        [Place.Saving] = typeof(SyncStatus), [Place.History] = typeof(SyncLink), [Place.Deleting] = typeof(BeforeDeleting),
        [Place.StartButtons] = typeof(ImportButton), [Place.Start] = typeof(ConnectGitHub),
        [Place.NewCampaign] = typeof(NewOnGitHub), [Place.NewCampaignBelow] = typeof(ConnectFirst),
    };

    public override void Register(IServiceCollection services, Installed app)
    {
        services.AddSingleton(s => new GitHubAccount(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, new SignInFile(s.GetRequiredService<IDataProtectionProvider>(), Path.Combine(app.Settings, "github-sign-in"),
            // Where the sign-in was while the app was called Fractal Stories, and GM Studio before that.
            old: app.Throwaway ? null : [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FractalStories", "github-sign-in"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GmStudio", "github-sign-in")]),
            app.Throwaway ? null : app.Config["GitHub:ClientId"], appName: app.Config["GitHub:AppName"]));
        services.AddSingleton<Sync>();
        services.AddSingleton<IElsewhere>(s => s.GetRequiredService<Sync>());
        services.AddSingleton<Imports>();
    }
}
