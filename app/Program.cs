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
var library = Path.Combine(builder.Environment.ContentRootPath, builder.Configuration["CampaignsPath"]!);
builder.Services.AddSingleton(new CampaignStore(library));
builder.Services.AddSingleton(new ThemeStore(library));
builder.Services.AddSingleton<ClaudeCode>();
builder.Services.AddSingleton<Sync>();

var app = builder.Build();
app.UseStaticFiles();
app.UseAntiforgery();
app.MapDefaultEndpoints();
app.MapImages();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
