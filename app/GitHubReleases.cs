using System.Text.Json;
using Velopack.Sources;

namespace CampaignLoom;

/// <summary>
/// The app's releases on GitHub. The mark "pre-release" doesn't tell a preview from a release: the installer for Apple chips has it
/// too, and so do releases before 0.3.0. The version does, such as 0.2.3-preview.4. Velopack's own source reads only the newest 10, and a few previews in a row
/// would then hide the newest release from everyone else.
/// </summary>
public sealed class GitHubReleases(string page, Func<bool> previews, IFileDownloader? downloader = null) : GithubSource(page, null, prerelease: true, downloader)
{
    // Velopack downloads a small list from each of these.
    private const int Enough = 10;

    protected override async Task<GithubRelease[]> GetReleases(bool includePrereleases)
    {
        var address = new Uri(GetApiBaseUrl(RepoUri), $"repos{RepoUri.AbsolutePath}/releases?per_page=100");
        var all = JsonSerializer.Deserialize<GithubRelease[]>(await Downloader.DownloadString(address.ToString(), GetRequestHeaders("application/vnd.github.v3+json"))) ?? [];
        return [.. all.Where(r => previews() || !IsPreview(r)).OrderByDescending(r => r.PublishedAt).Take(Enough)];
    }

    private static bool IsPreview(GithubRelease release) => release.Assets.Any(a => a.Name?.Contains("-preview.", StringComparison.Ordinal) == true);
}
