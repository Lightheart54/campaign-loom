using GmStudio.Campaigns;
using GmStudio.Chat;
using GmStudio.Components;
using GmStudio.ServiceDefaults;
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
builder.Services.AddSingleton<Sync>();

var app = builder.Build();
if (copy is not null) app.Lifetime.ApplicationStopped.Register(copy.Dispose);
app.UseStaticFiles();
app.UseAntiforgery();
app.MapDefaultEndpoints();
app.MapImages();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
