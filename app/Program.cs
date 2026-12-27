using CampaignLoom.Campaigns;
using CampaignLoom.Chat;
using CampaignLoom.Components;
using CampaignLoom.GitHub;
using CampaignLoom.ServiceDefaults;
using Microsoft.AspNetCore.DataProtection;
using MudBlazor.Services;

// The app starts over in the same process when the GM chooses another campaigns folder, so it can move them while none is open.
NextFolder? next = null;
do next = await Start(next); while (next is not null);

async Task<NextFolder?> Start(NextFolder? change)
{
    // Started from a shortcut or another folder, the app's own files are beside the program.
    var here = Directory.GetCurrentDirectory();
    var home = File.Exists(Path.Combine(here, "appsettings.json")) && Directory.Exists(Path.Combine(here, "Steps")) ? here : AppContext.BaseDirectory;
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = home });
    // The browser keeps unsaved notes by address, so it has to be the same however the app is started.
    if (string.IsNullOrEmpty(builder.Configuration["urls"])) builder.WebHost.UseUrls("http://localhost:5210");
    builder.AddServiceDefaults();
    // An open page would otherwise hold up stopping for half a minute.
    builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(3));
    // Without this, MudBlazor's styles are only found in Development or once the app is published.
    builder.WebHost.UseStaticWebAssets();
    builder.Services.AddRazorComponents().AddInteractiveServerComponents();
    builder.Services.AddMudServices();
    // "TryCopyOf" runs the app on a throwaway copy of one campaign, and leaves the real ones alone.
    var copy = builder.Configuration["TryCopyOf"] is { Length: > 0 } original ? new Throwaway(Path.Combine(builder.Environment.ContentRootPath, original)) : null;
    var data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create);
    var settings = copy?.Library ?? Places.BringSettings(Path.Combine(data, "FractalStories"), Path.Combine(data, "CampaignLoom"));
    // "CampaignsPath" makes the app use one folder, whatever the GM chose.
    var places = copy is not null ? Places.Fixed(copy.Library, settings, home)
        : builder.Configuration["CampaignsPath"] is { Length: > 0 } told ? Places.Fixed(Path.Combine(home, told), settings, home)
        : Places.Find(settings, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Campaign Loom"), home, Path.Combine(home, "..", "library"), change);
    // Without the campaigns folder, the first page only says so. An empty stand-in keeps the rest of the app from making a new one.
    var standIn = places.Missing ? Directory.CreateTempSubdirectory("campaign-loom-none-").FullName : null;
    var library = standIn ?? places.Library;
    using var store = new CampaignStore(library);
    builder.Services.AddSingleton(places);
    builder.Services.AddSingleton(store);
    builder.Services.AddSingleton(new ThemeStore(settings, old: library));
    builder.Services.AddSingleton<ClaudeCode>();
    // On Windows only this account can decrypt the sign-in.
    builder.Services.AddDataProtection().SetApplicationName("CampaignLoom");
    builder.Services.AddSingleton(s => new GitHubAccount(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, s.GetRequiredService<IDataProtectionProvider>(),
        copy is null ? builder.Configuration["GitHub:ClientId"] : null, Path.Combine(settings, "github-sign-in"), appName: builder.Configuration["GitHub:AppName"],
        // Where the sign-in was while the app was called Fractal Stories, and GM Studio before that.
        old: copy is null ? [Path.Combine(data, "FractalStories", "github-sign-in"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GmStudio", "github-sign-in")] : null));
    builder.Services.AddSingleton<Sync>();
    builder.Services.AddSingleton<Copies>();
    builder.Services.AddSingleton(s => new NewCampaigns(s.GetRequiredService<CampaignStore>(), s.GetRequiredService<Sync>(), library,
        builder.Configuration["ExampleCampaign"]!, available: copy is null && !places.Missing));

    var app = builder.Build();
    if (copy is not null) app.Lifetime.ApplicationStopped.Register(copy.Dispose);
    // An entry can hold HTML from someone else. Markup.cs already keeps it from loading anything, and this makes the browser refuse too.
    app.Use((context, next) =>
    {
        context.Response.Headers.ContentSecurityPolicy =
            "img-src 'self' data: blob:; media-src 'self'; font-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; frame-src 'none'; object-src 'none'; form-action 'self'; base-uri 'self'";
        return next();
    });
    app.UseStaticFiles();
    app.UseAntiforgery();
    app.MapDefaultEndpoints();
    app.MapImages();
    app.MapCopies();
    app.MapGet("/run", () => places.Run);
    app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
    var (sync, campaigns) = (app.Services.GetRequiredService<Sync>(), app.Services.GetRequiredService<NewCampaigns>());
    await app.RunAsync();
    // Git may still be at work for a page that has closed. Nothing may change in a campaign once it is being moved.
    if (places.Next is not null)
    {
        campaigns.Close();
        sync.Close();
    }
    if (standIn is not null) Directory.Delete(standIn, true);
    return places.Next;
}
