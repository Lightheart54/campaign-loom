using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CampaignLoom.Campaigns;
using Velopack.Locators;
using Velopack.Sources;
using Xunit;

namespace CampaignLoom.Tests;

public sealed class AppUpdatesTests : IDisposable
{
    private const string Channel = "win-x64";
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private string Settings => Path.Combine(root, "settings");
    private string Releases => Directory.CreateDirectory(Path.Combine(root, "releases")).FullName;

    public void Dispose() => Directory.Delete(root, true);

    /// <summary>The app as if a version of it were installed. What it downloads goes beside its settings.</summary>
    internal static AppUpdates Installed(string settings, string releases, string version, IUpdateSource? source = null, string channel = Channel)
    {
        var packages = Directory.CreateDirectory(Path.Combine(settings, "packages")).FullName;
        return new(settings, releases, source, new TestVelopackLocator("CampaignLoom", version, packages, settings, settings, Path.Combine(settings, "Update.exe"), channel));
    }

    /// <summary>Puts one release in a folder, in place of the one that was there.</summary>
    internal static void Release(string folder, string version, string notes = "", string channel = Channel)
    {
        var name = $"CampaignLoom-{version}-{channel}-full.nupkg";
        File.WriteAllText(Path.Combine(folder, name), "a package");
        File.WriteAllText(Path.Combine(folder, $"releases.{channel}.json"), List(version, notes, channel, File.ReadAllBytes(Path.Combine(folder, name))));
    }

    private static string List(string version, string notes, string channel, byte[] package) => new JsonObject
    {
        ["Assets"] = new JsonArray(new JsonObject
        {
            ["PackageId"] = "CampaignLoom", ["Version"] = version, ["Type"] = "Full", ["FileName"] = $"CampaignLoom-{version}-{channel}-full.nupkg",
            ["SHA1"] = Convert.ToHexString(SHA1.HashData(package)), ["SHA256"] = Convert.ToHexString(SHA256.HashData(package)), ["Size"] = package.Length, ["NotesMarkdown"] = notes,
        }),
    }.ToJsonString();

    [Fact]
    [Trait(Also.On, Also.Windows), Trait(Also.On, Also.Mac)]
    public async Task A_newer_version_is_found_downloaded_and_named_after_the_restart()
    {
        Release(Releases, "0.3.0", $"What's **new**, and [more](https://example.com).\n\n<!-- campaign-format: {CampaignStore.Format} -->");
        var updates = Installed(Settings, Releases, "0.2.9");
        await updates.Look();
        Assert.Null(updates.Problem);
        Assert.Equal(("0.3.0", CampaignStore.Format, false), (updates.Next!.Version, updates.Next.Format, updates.Next.ChangesCampaigns));
        Assert.Contains("<strong>new</strong>", updates.Next.Notes);
        Assert.Contains("target=\"_blank\"", updates.Next.Notes);
        Assert.DoesNotContain("campaign-format", updates.Next.Notes);

        // Nothing can be installed before it is here.
        updates.Restart();
        Assert.False(updates.Restarting);
        await updates.Download();
        Assert.Null(updates.Problem);
        Assert.True(updates.Ready);
        Assert.Null(updates.Progress);
        updates.Restart();
        Assert.True(updates.Restarting);

        Assert.Contains("updated to version 0.3.0", Installed(Settings, Releases, "0.3.0").Done);
        // It is said once.
        Assert.Null(Installed(Settings, Releases, "0.3.0").Done);
    }

    [Fact]
    public async Task An_update_that_went_wrong_is_reported_by_the_old_version()
    {
        Release(Releases, "0.3.0");
        var updates = Installed(Settings, Releases, "0.2.9");
        await updates.Look();
        await updates.Download();
        updates.Restart();
        var after = Installed(Settings, Releases, "0.2.9");
        Assert.Null(after.Done);
        Assert.Contains("0.3.0 didn't work", after.Failed);
    }

    [Fact]
    public async Task The_same_or_an_older_version_is_not_an_update()
    {
        foreach (var version in new[] { "0.2.9", "0.2.8" })
        {
            Release(Releases, version);
            var updates = Installed(Settings, Releases, "0.2.9");
            await updates.Look();
            Assert.True(updates.Looked);
            Assert.Null(updates.Next);
        }
    }

    [Fact]
    public async Task A_damaged_download_is_not_used()
    {
        Release(Releases, "0.3.0");
        File.WriteAllText(Path.Combine(Releases, $"CampaignLoom-0.3.0-{Channel}-full.nupkg"), "b package");
        var updates = Installed(Settings, Releases, "0.2.9");
        await updates.Look();
        await updates.Download();
        Assert.False(updates.Ready);
        Assert.Contains("damaged", updates.Problem);
    }

    [Fact]
    public async Task It_looks_by_itself_only_if_the_GM_lets_it_and_is_quiet_about_failing()
    {
        File.WriteAllText(Path.Combine(Releases, $"releases.{Channel}.json"), "<html>Sign in to this network</html>");
        var updates = Installed(Settings, Releases, "0.2.9");
        await updates.Glance();
        Assert.Null(updates.Problem);
        await updates.Look();
        Assert.NotNull(updates.Problem);

        Release(Releases, "0.3.0");
        Installed(Settings, Releases, "0.2.9").LookByItself(false);
        updates = Installed(Settings, Releases, "0.2.9");
        await updates.Glance();
        Assert.False(updates.Looked);
        updates.LookByItself(true);
        await updates.Glance();
        Assert.Equal("0.3.0", updates.Next!.Version);
    }

    [Fact]
    public async Task Run_from_its_source_the_app_never_looks()
    {
        var updates = new AppUpdates(Settings, "https://github.com/someone/app");
        Assert.False(updates.Available);
        await updates.Look();
        Assert.False(updates.Looked);
    }

    /// <summary>As on GitHub: a version with a "-" is a pre-release, and Macs with an Apple chip have a release of their own, which can come later.</summary>
    [Theory]
    [InlineData("win-x64", "0.3.0"), InlineData("osx-x64", "0.3.0"), InlineData("osx-arm64", "0.2.9")]
    public async Task Each_kind_of_computer_finds_its_own_newest_release_on_GitHub(string channel, string expected)
    {
        var github = new FakeGitHub(("v0.3.0", ["win-x64", "osx-x64"]), ("v0.2.9-apple-chip", ["osx-arm64"]), ("v0.2.9", ["win-x64", "osx-x64"]));
        const string page = "https://github.com/someone/app";
        var updates = Installed(Settings, page, "0.2.8", new GitHubReleases(page, () => false, github), channel);
        await updates.Look();
        Assert.Null(updates.Problem);
        Assert.Equal(expected, updates.Next!.Version);
        await updates.Download();
        Assert.True(updates.Ready);
        Assert.EndsWith($"CampaignLoom-{expected}-{channel}-full.nupkg", github.Downloaded);
        Assert.Equal($"{page}/releases/tag/v{expected}", updates.NotesUrl(expected));
    }

    /// <summary>There are more previews than Velopack's own source would read, and all of them are newer than the release.</summary>
    [Theory]
    [InlineData("0.2.9", false, "0.3.0"), InlineData("0.2.9", true, "0.3.1-preview.12"), InlineData("0.3.0", false, null), InlineData("0.3.1-preview.12", false, null)]
    public async Task Previews_are_only_offered_to_who_wants_them(string installed, bool wanted, string? expected)
    {
        var previews = Enumerable.Range(1, 12).Reverse().Select(n => ($"v0.3.1-preview.{n}", new[] { "win-x64" }));
        const string page = "https://github.com/someone/app";
        AppUpdates updates = null!;
        updates = Installed(Settings, page, installed, new GitHubReleases(page, () => updates.Previews, new FakeGitHub([.. previews, ("v0.3.0", ["win-x64"])])));
        await updates.OfferPreviews(wanted);
        Assert.Null(updates.Problem);
        Assert.Equal(expected, updates.Next?.Version);
    }

    [Fact]
    public async Task A_preview_leads_to_its_release_and_goes_on_offering_previews_until_that_is_turned_off()
    {
        const string page = "https://github.com/someone/app";
        AppUpdates updates = null!;
        updates = Installed(Settings, page, "0.3.0-preview.9", new GitHubReleases(page, () => updates.Previews, new FakeGitHub(("v0.3.0-preview.10", ["win-x64"]))));
        Assert.True(updates.Previews);
        await updates.Look();
        Assert.Equal("0.3.0-preview.10", updates.Next!.Version);
        await updates.Download();
        Assert.True(updates.Ready);
        await updates.OfferPreviews(false);
        Assert.Equal((null, false), (updates.Next, updates.Ready));

        updates = Installed(Settings, page, "0.3.0-preview.10", new GitHubReleases(page, () => updates.Previews, new FakeGitHub(("v0.3.0", ["win-x64"]), ("v0.3.0-preview.10", ["win-x64"]))));
        Assert.False(updates.Previews);
        await updates.Look();
        Assert.Equal("0.3.0", updates.Next!.Version);
    }

    [Fact]
    public void Previews_are_only_for_computers_they_are_made_for()
    {
        Assert.False(Installed(Settings, Releases, "0.3.0").Previews);
        Assert.True(Installed(Settings, Releases, "0.3.0").HasPreviews);
        Assert.False(Installed(Settings, Releases, "0.3.0-preview.1", channel: "osx-x64").Previews);
    }

    private sealed class FakeGitHub(params (string Tag, string[] Channels)[] releases) : IFileDownloader
    {
        private static readonly byte[] Package = [1, 2, 3];
        public string? Downloaded { get; private set; }

        private static string Number(string tag) => tag[1..].Replace("-apple-chip", "");

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30) => Task.FromResult(JsonSerializer.Serialize(releases.Select((r, i) => new
        {
            name = r.Tag, prerelease = r.Tag.Contains('-'), published_at = DateTime.UtcNow.AddDays(-i),
            assets = r.Channels.SelectMany(c => new[] { $"releases.{c}.json", $"CampaignLoom-{Number(r.Tag)}-{c}-full.nupkg" })
                .Select(name => new { name, url = "", browser_download_url = $"https://github.com/someone/app/releases/download/{r.Tag}/{name}", content_type = "" }),
        })));

        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            var parts = url.Split('/');
            return Task.FromResult(System.Text.Encoding.UTF8.GetBytes(List(Number(parts[^2]), "", parts[^1].Split('.')[1], Package)));
        }

        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default)
        {
            Downloaded = url;
            return File.WriteAllBytesAsync(targetFile, Package, cancelToken);
        }
    }
}
