using GmStudio.Campaigns;
using GmStudio.Chat;
using GmStudio.Components;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton(new CampaignStore(
    Path.Combine(builder.Environment.ContentRootPath, builder.Configuration["CampaignsPath"]!)));
builder.Services.AddSingleton<ClaudeCode>();

var app = builder.Build();
app.UseStaticFiles();
app.UseAntiforgery();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
