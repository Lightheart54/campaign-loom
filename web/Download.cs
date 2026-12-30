using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CampaignLoom.Campaigns;

namespace CampaignLoom.Web;

/// <summary>A file of a campaign as GitHub lists it. Sha is Git's own name for exactly these bytes.</summary>
public sealed record RepoFile(string Path, string Sha);

/// <summary>What a repository holds at one moment.</summary>
public sealed record RepoState(string Commit, IReadOnlyList<RepoFile> Files);

/// <summary>Something went wrong with a download. The message is for the GM.</summary>
public sealed class DownloadException(string message) : Exception(message);

/// <summary>Reads a public campaign from GitHub without Git, by asking for its list of files and then for each file.</summary>
public sealed class Download(HttpClient http)
{
    private const int AtOnce = 8;

    /// <summary>The newest commit and its campaign files. It is asked once, so files that change meanwhile don't get mixed.</summary>
    public async Task<RepoState> Look(string repo)
    {
        var commit = (await Ask($"https://api.github.com/repos/{repo}/commits/HEAD", "application/vnd.github.sha")).Trim();
        using var tree = JsonDocument.Parse(await Ask($"https://api.github.com/repos/{repo}/git/trees/{commit}?recursive=1", "application/vnd.github+json"));
        if (tree.RootElement.GetProperty("truncated").GetBoolean()) throw new DownloadException("This campaign has too many files to download this way.");
        var files = tree.RootElement.GetProperty("tree").EnumerateArray().Where(f => f.GetProperty("type").GetString() == "blob")
            .Select(f => new RepoFile(f.GetProperty("path").GetString()!, f.GetProperty("sha").GetString()!)).Where(f => Belongs(f.Path)).ToList();
        if (files.All(f => f.Path != "campaign.md")) throw new DownloadException("There is no campaign in that repository.");
        return new(commit, files);
    }

    /// <summary>Gets the files, and hands over each one as it arrives. A file that isn't complete stops it.</summary>
    public async Task Get(string repo, string commit, IReadOnlyList<RepoFile> files, Func<RepoFile, byte[], Task> got)
    {
        using var turns = new SemaphoreSlim(AtOnce);
        await Task.WhenAll(files.Select(async f =>
        {
            await turns.WaitAsync();
            try
            {
                var path = string.Join('/', f.Path.Split('/').Select(Uri.EscapeDataString));
                using var answer = await Send(new(HttpMethod.Get, $"https://raw.githubusercontent.com/{repo}/{commit}/{path}"));
                var bytes = await answer.Content.ReadAsByteArrayAsync();
                if (Sha(bytes) != f.Sha) throw new DownloadException($"{f.Path} didn't arrive complete. Try again.");
                await got(f, bytes);
            }
            finally { turns.Release(); }
        }));
    }

    /// <summary>True for what the app reads. The rest, such as a README, stays at GitHub.</summary>
    public static bool Belongs(string path) => path.Split('/') switch
    {
        ["campaign.md" or "topics.md"] => true,
        ["images", var name] => name.Length > 0,
        [var folder, var name] => CampaignStore.Kinds.Contains(folder) && name.EndsWith(".md", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Git's name for a file with these bytes.</summary>
    public static string Sha(byte[] bytes) =>
        Convert.ToHexStringLower(SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {bytes.Length}\0"), .. bytes]));

    private async Task<string> Ask(string url, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        using var answer = await Send(request);
        return await answer.Content.ReadAsStringAsync();
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request)
    {
        HttpResponseMessage answer;
        try { answer = await http.SendAsync(request); }
        catch (HttpRequestException) { throw new DownloadException("GitHub couldn't be reached. This part needs the internet."); }
        if (answer.IsSuccessStatusCode) return answer;
        var status = answer.StatusCode;
        answer.Dispose();
        throw new DownloadException(status switch
        {
            HttpStatusCode.NotFound => "GitHub doesn't have that campaign, or it is private.",
            HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => "GitHub is refusing more downloads for now. Try again in an hour.",
            _ => $"GitHub answered with an error ({(int)status}). Try again later.",
        });
    }
}
