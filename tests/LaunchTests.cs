using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CampaignLoom.Tests;

[Trait(Also.On, Also.Windows), Trait(Also.On, Also.Mac)]
public sealed class LaunchTests
{
    private readonly List<string> opened = [], said = [];
    private Task<bool> First(string address) => Launch.First(address, opened.Add, said.Add, TimeSpan.FromSeconds(3));

    private static string Free()
    {
        int port;
        using (var l = new TcpListener(IPAddress.Loopback, 0))
        {
            l.Start();
            port = ((IPEndPoint)l.LocalEndpoint).Port;
        }
        // A process that another test starts at this moment holds on to the port until it runs, for a few milliseconds.
        SpinWait.SpinUntil(() => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().All(l => l.Port != port), TimeSpan.FromSeconds(5));
        return $"http://localhost:{port}";
    }

    private static async Task<WebApplication> Serve(string address, string run)
    {
        var app = WebApplication.CreateSlimBuilder().Build();
        app.Urls.Add(address);
        app.MapGet("/run", () => run);
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task The_first_start_goes_on_and_a_second_one_shows_the_first()
    {
        var address = Free();
        Assert.True(await First(address));
        Assert.Empty(opened);
        await using var app = await Serve(address, Guid.NewGuid().ToString("N"));
        Assert.False(await First(address));
        Assert.Equal([address], opened);
        Assert.Empty(said);
    }

    [Fact]
    public async Task A_second_start_waits_for_one_that_is_still_busy_and_never_starts_beside_it()
    {
        var address = Free();
        Assert.True(await First(address));
        Assert.False(await First(address));
        Assert.Empty(opened);
        Assert.Contains("already running", Assert.Single(said));

        said.Clear();
        var second = First(address);
        await Task.Delay(500);
        await using var app = await Serve(address, Guid.NewGuid().ToString("N"));
        Assert.False(await second);
        Assert.Equal([address], opened);
        Assert.Empty(said);
    }

    [Fact]
    public async Task A_copy_started_from_a_terminal_is_shown_too()
    {
        var address = Free();
        await using var app = await Serve(address, Guid.NewGuid().ToString("N"));
        Assert.False(await First(address));
        Assert.Equal([address], opened);
    }

    [Fact]
    public async Task Another_program_at_the_address_is_reported_and_not_opened()
    {
        var address = Free();
        await using var app = await Serve(address, "<html>Something else</html>");
        Assert.False(await First(address));
        Assert.Empty(opened);
        Assert.Contains(address, Assert.Single(said));
    }

    [Fact]
    public async Task Only_the_button_makes_the_stopped_page_stop_the_app()
    {
        var address = Free();
        await using var app = WebApplication.CreateSlimBuilder().Build();
        app.Urls.Add(address);
        var launch = new Launch(true);
        launch.Map(app, "");
        await app.StartAsync();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Redirect, (await http.GetAsync($"{address}/stopped")).StatusCode);
        Assert.False(app.Lifetime.ApplicationStopping.IsCancellationRequested);

        launch.Quit();
        Assert.Contains("has stopped", await http.GetStringAsync($"{address}/stopped"));
        await app.WaitForShutdownAsync().WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task The_updating_page_stops_the_app_and_waits_for_the_next_one()
    {
        var address = Free();
        await using var app = WebApplication.CreateSlimBuilder().Build();
        app.Urls.Add(address);
        var launch = new Launch(true);
        launch.Map(app, "this-run");
        await app.StartAsync();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Redirect, (await http.GetAsync($"{address}/updating")).StatusCode);
        launch.Update();
        Assert.Contains("\"this-run\"", await http.GetStringAsync($"{address}/updating"));
        await app.WaitForShutdownAsync().WaitAsync(TimeSpan.FromSeconds(20));
    }
}
