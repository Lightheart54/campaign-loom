using GmStudio.Campaigns;
using GmStudio.Chat;
using GmStudio.Components;
using GmStudio.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.JSInterop;
using MudBlazor.Services;
using Xunit;

namespace GmStudio.Tests;

/// <summary>
/// Renders each page of a session in every planning state. A page that fails to render takes the
/// connection down with it, which leaves every link on the screen dead.
/// </summary>
public sealed class PageTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("gmstudio").FullName;
    private readonly CampaignStore store;

    public PageTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "my game", "threads"));
        File.WriteAllText(Path.Combine(root, "my game", "threads", "a.md"), "---\ntitle: A\n---\n");
        store = new CampaignStore(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    public static TheoryData<Type, string> Pages()
    {
        var data = new TheoryData<Type, string>();
        foreach (var page in new[] { typeof(InterviewStep), typeof(ThreadsStep), typeof(ConceptStep), typeof(PrepStep), typeof(Debrief), typeof(TablePage) })
        foreach (var state in new[] { "new", "unconfirmed", "confirmed", "picked", "approved" })
            data.Add(page, state);
        return data;
    }

    [Theory, MemberData(nameof(Pages))]
    public async Task Every_page_renders_with_a_way_back_in_every_planning_state(Type page, string state)
    {
        var c = store.Load("my game")!;
        var s = Planner.Next(c)!;
        if (state != "new") s.Direction!.Tone = "Tense";
        if (state is "confirmed" or "picked" or "approved") s.Direction!.Confirmed = true;
        if (state is "picked" or "approved") Planner.Choose(s, "threads/a", PickState.Picked);
        if (state == "approved")
        {
            Planner.AddPiece(c, s, "Piece", "threads/a", "gm");
            s.Concept!.Pieces[0].Decision = Decision.Accepted;
            s.Concept.Summary = "Summary";
            Planner.Approve(c, s);
        }
        Assert.True(store.Create(c, s));

        var html = await Render(page, new() { ["Slug"] = "my game", ["SessionId"] = "s1" });
        Assert.Contains("href=\"/\"", html);
        Assert.Contains("At the table", html);
        Assert.DoesNotContain("wasn't found", html);
    }

    [Theory, InlineData(ThreadType.Story), InlineData(ThreadType.Pc), InlineData(ThreadType.Npc)]
    public async Task A_thread_page_opens_with_no_session_and_shows_every_entry_but_the_dropped_ones(string type)
    {
        var c = store.Load("my game")!;
        var t = ThreadEditor.New(c, type, "Someone");
        if (type == ThreadType.Pc) t.Player = "Sam";
        t.Links = ["threads/a"];
        foreach (var state in FactState.All) t.Entries.Add(new() { Id = $"entries/{state}", Text = $"A {state} fact", State = state });
        Assert.True(store.Create(c, t));

        var html = await Render(typeof(ThreadPage), new() { ["Slug"] = "my game", ["Name"] = "someone" });
        foreach (var state in FactState.All) Assert.Equal(state != FactState.Retired, html.Contains($"A {state} fact"));
        Assert.Contains("Show 1 dropped", html);
        Assert.Contains("href=\"/\"", html);
        Assert.Contains("href=\"/t/my%20game/a\"", html);
        Assert.Equal(type == ThreadType.Pc, html.Contains("<dt>Player<"));
        Assert.Contains("wasn&#x27;t found", (await Render(typeof(ThreadPage), new() { ["Slug"] = "my game", ["Name"] = "nobody" })).Replace("wasn't", "wasn&#x27;t"));
    }

    [Theory]
    [InlineData("Nobody", null, "What should it be?"), InlineData("Twin", "threads/a", "Always use this one"), InlineData("", null, "no name")]
    [InlineData("A", "threads/gone", "This page has that name")]
    public async Task A_link_that_leads_nowhere_or_to_several_pages_asks(string name, string? from, string expected)
    {
        foreach (var file in new[] { "x", "y" }) File.WriteAllText(Path.Combine(root, "my game", "threads", file + ".md"), "---\ntitle: Twin\n---\n");
        var html = await Render(typeof(LinkPage), new() { ["Slug"] = "my game" },
            $"link/my%20game?name={Uri.EscapeDataString(name)}{(from is null ? "" : $"&from={Uri.EscapeDataString(from)}")}");
        Assert.Contains(expected, html);
        Assert.Contains("href=\"/", html);
    }

    private async Task<string> Render(Type page, Dictionary<string, object?> parameters, string url = "")
    {
        var services = new ServiceCollection().AddLogging().AddMudServices()
            .AddSingleton(store)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton<ClaudeCode>().AddSingleton<Sync>()
            .AddSingleton<NavigationManager>(new FakeNavigation(url))
            .AddSupplyValueFromQueryProvider()
            .AddSingleton<IJSRuntime, FakeJs>()
            .AddSingleton<IWebHostEnvironment, FakeHost>()
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync(page, ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    private sealed class FakeNavigation : NavigationManager
    {
        public FakeNavigation(string url) => Initialize("http://localhost/", "http://localhost/" + url);
        protected override void SetNavigationLockState(bool value) { }
    }

    private sealed class FakeJs : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => default;
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => default;
    }

    private sealed class FakeHost : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "";
    }
}
