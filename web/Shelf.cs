using System.Text.Json;
using System.Text.Json.Serialization;
using CampaignLoom.Campaigns;
using CampaignLoom.Modules.GitHub;
using Microsoft.JSInterop;

namespace CampaignLoom.Web;

/// <summary>A campaign that is kept on this device, and which version of it.</summary>
public sealed record Kept(string Slug, string Name, string Repo, string Commit, DateTime Got, IReadOnlyList<RepoFile> Files);

[JsonSerializable(typeof(Kept))]
[JsonSerializable(typeof(List<Kept>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
public sealed partial class ShelfJson : JsonSerializerContext;

/// <summary>
/// The campaigns on this device. The browser's own database holds the files (device.js). To read a campaign, they are put into the folder in
/// memory that the campaign store looks at, so everything after that works as on a PC. Pictures stay in the database, and the service worker shows them.
/// </summary>
public sealed class Shelf(IJSRuntime js, Download download, CampaignStore store, GitHubAccount account)
{
    public const string Example = "Lightheart54/campaign-loom-example";

    private readonly Dictionary<string, Campaign> open = new(StringComparer.OrdinalIgnoreCase);

    public async Task<List<Kept>> List() =>
        JsonSerializer.Deserialize(await js.InvokeAsync<string>("device.list"), ShelfJson.Default.ListKept)!;

    private readonly Dictionary<Campaign, IReadOnlyList<LinkRef>> links = [];

    /// <summary>All the links in a campaign. They are only worked out once, because nothing here changes a campaign.</summary>
    public IReadOnlyList<LinkRef> LinksIn(Campaign c) => links.TryGetValue(c, out var known) ? known : links[c] = Links.All(c);

    /// <summary>The campaign, or null if it isn't on this device.</summary>
    public async Task<Campaign?> Open(string slug)
    {
        if (open.TryGetValue(slug, out var known)) return known;
        var files = JsonSerializer.Deserialize(await js.InvokeAsync<string>("device.texts", slug), ShelfJson.Default.DictionaryStringString)!;
        if (files.Count == 0) return null;
        var folder = Path.Combine("/campaigns", slug);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        foreach (var (path, text) in files)
        {
            var file = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        return store.Load(slug) is { } c ? open[slug] = c : null;
    }

    /// <summary>
    /// Downloads a campaign, or only what changed since the last time. The copy on the device is replaced in one step at the end, so one that is
    /// interrupted leaves it as it was. Returns the number of files that were new.
    /// </summary>
    public async Task<int> Get(string repo, Action<int, int> progress)
    {
        var all = await List();
        var before = all.FirstOrDefault(k => k.Repo == repo);
        var slug = before?.Slug ?? repo[(repo.IndexOf('/') + 1)..];
        // Two people can both have a repository with this name.
        if (before is null && all.Any(k => k.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase))) slug = repo.Replace('/', '-');
        string? token = null;
        if (repo != Example)
        {
            (token, var problem) = await account.Token();
            if (token is null) throw new DownloadException(problem!);
        }
        var now = await download.Look(repo, token);
        var have = before?.Files.ToHashSet() ?? [];
        var missing = now.Files.Where(f => !have.Contains(f)).ToList();
        var done = 0;
        var name = before?.Name ?? slug;
        await js.InvokeVoidAsync("device.begin");
        progress(0, missing.Count);
        await download.Get(repo, now.Commit, missing, async (f, bytes) =>
        {
            if (f.Path == "campaign.md") name = CampaignStore.Head(System.Text.Encoding.UTF8.GetString(bytes)).Name ?? slug;
            await js.InvokeVoidAsync("device.add", f.Path, bytes);
            progress(++done, missing.Count);
        }, token);
        await js.InvokeVoidAsync("device.keep", JsonSerializer.Serialize(new Kept(slug, name, repo, now.Commit, DateTime.UtcNow, now.Files), ShelfJson.Default.Kept));
        Forget(slug);
        return missing.Count;
    }

    public async Task Remove(string slug)
    {
        await js.InvokeVoidAsync("device.remove", slug);
        Forget(slug);
    }

    private void Forget(string slug)
    {
        if (open.Remove(slug, out var c)) links.Remove(c);
    }
}
