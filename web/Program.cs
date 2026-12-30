using CampaignLoom.Campaigns;
using CampaignLoom.Components;
using CampaignLoom.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
Address.Root = new Uri(builder.HostEnvironment.BaseAddress).AbsolutePath.TrimEnd('/');
builder.Services.AddMudServices();
builder.Services.AddSingleton(new HttpClient());
// These folders are in the browser's memory, and gone when the page is closed. Shelf.cs keeps the campaigns on the device.
builder.Services.AddSingleton(new CampaignStore("/campaigns"));
builder.Services.AddSingleton(new ThemeStore("/settings"));
builder.Services.AddSingleton<Download>();
builder.Services.AddSingleton<Shelf>();
await builder.Build().RunAsync();
