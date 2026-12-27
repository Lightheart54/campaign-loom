using FractalStories.Campaigns;
using FractalStories.Chat;
using FractalStories.Components;
using FractalStories.GitHub;
using FractalStories.ServiceDefaults;
using Microsoft.AspNetCore.DataProtection;
using MudBlazor.Services;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
// Without this, MudBlazor's styles are only found in Development or once the app is published.
builder.WebHost.UseStaticWebAssets();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddMudServices();
// "TryCopyOf" runs the app on a throwaway copy of one campaign, and leaves the real ones alone.
var copy = builder.Configuration["TryCopyOf"] is { Length: > 0 } original ? new Throwaway(Path.Combine(builder.Environment.ContentRootPath, original)) : null;
var library = copy?.Library ?? Path.Combine(builder.Environment.ContentRootPath, builder.Configuration["CampaignsPath"]!);
builder.Services.AddSingleton(new CampaignStore(library));
builder.Services.AddSingleton(new ThemeStore(library));
builder.Services.AddSingleton<ClaudeCode>();
// Kept outside the library and this folder, so it can't end up in a repository. On Windows only this account can decrypt it.
// "GmStudio" is the app's old name. It stays here, because a sign-in that is already saved can't be found or read without it.
builder.Services.AddDataProtection().SetApplicationName("GmStudio");
builder.Services.AddSingleton(s => new GitHubAccount(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, s.GetRequiredService<IDataProtectionProvider>(),
    copy is null ? builder.Configuration["GitHub:ClientId"] : null,
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GmStudio", "github-sign-in"), appName: builder.Configuration["GitHub:AppName"]));
builder.Services.AddSingleton<Sync>();
builder.Services.AddSingleton(s => new NewCampaigns(s.GetRequiredService<CampaignStore>(), s.GetRequiredService<Sync>(), library,
    builder.Configuration["ExampleCampaign"]!, available: copy is null));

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
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
