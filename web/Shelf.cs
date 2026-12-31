using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CampaignLoom.Campaigns;
using CampaignLoom.Components;
using CampaignLoom.Modules.GitHub;
using Microsoft.JSInterop;

namespace CampaignLoom.Web;

/// <summary>A folder on this PC that also has the campaign.</summary>
public sealed record InFolder(string Name, IReadOnlyList<Stamped> Files)
{
    /// <summary>What it had in common with this device the last time. Usually that is all of Files.</summary>
    public IReadOnlyList<RepoFile> Common { get; init; } = [];
}

/// <summary>
/// A campaign that is kept on this device. Repo is where it is on GitHub, if it is there. Commit and Files are what both had in common the last time they were synced.
/// </summary>
public sealed record Kept(string Slug, string Name, string? Repo, string? Commit, DateTime Got, IReadOnlyList<RepoFile> Files)
{
    /// <summary>The pictures on this device. Null in what older versions wrote, which only had those from GitHub.</summary>
    public IReadOnlyList<RepoFile>? Pictures { get; init; }
    public InFolder? Folder { get; init; }
    /// <summary>What the next commit is called, such as after a debrief.</summary>
    public string? Note { get; init; }
    /// <summary>Goes up with every change, so that a tab notices what another one did.</summary>
    public int Rev { get; init; }

    [JsonIgnore] public IReadOnlyList<RepoFile> Shown => Pictures ?? [.. Files.Where(f => f.Path.StartsWith("images/"))];
}

/// <summary>One text to keep. Was is what this tab knows is there, and null stands for no file.</summary>
public sealed record Text(string Path, string? Was, string? Now);

/// <summary>What to write in an entry to show a picture, or why it wasn't saved.</summary>
public sealed record Shown(string? Text, string? Problem);

public sealed record Answer(int Rev, string[] Clashes);

[JsonSerializable(typeof(Kept))]
[JsonSerializable(typeof(List<Kept>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
public sealed partial class ShelfJson : JsonSerializerContext;

/// <summary>
/// The campaigns on this device. The browser's own database holds the files (device.js). To work on a campaign, they are put into the folder in
/// memory that the campaign store uses, so everything after that works as on a PC. Whatever the app writes there goes to the database at once,
/// and to the folder that the GM chose. Pictures stay in the database, and the service worker shows them.
/// </summary>
public sealed class Shelf : ISaving
{
    public const string Example = "Lightheart54/campaign-loom-example";
    private const string Root = "/campaigns/";

    /// <summary>A campaign that is open in this tab. Known is what the database has, as far as this tab knows.</summary>
    private sealed class Opened(Kept kept, Dictionary<string, string> known)
    {
        public Kept Kept = kept;
        public readonly Dictionary<string, string> Known = known;
        public readonly HashSet<string> Written = [];
        public bool Soon;
        public readonly SemaphoreSlim Turn = new(1, 1), Exchanging = new(1, 1);
        private readonly Dictionary<string, (string Text, string Sha)> shas = [];

        public Dictionary<string, string> Files()
        {
            var all = Kept.Shown.ToDictionary(p => p.Path, p => p.Sha);
            foreach (var (path, text) in Known.Where(k => Download.Belongs(k.Key)))
            {
                if (!shas.TryGetValue(path, out var s) || !ReferenceEquals(s.Text, text)) shas[path] = s = (text, Download.Sha(Encoding.UTF8.GetBytes(text)));
                all[path] = s.Sha;
            }
            return all;
        }
    }

    private readonly Dictionary<string, Opened> open = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim opening = new(1, 1);
    private readonly IJSRuntime js;
    private readonly Download download;
    private readonly CampaignStore store;
    private readonly GitHubAccount account;

    public Shelf(IJSRuntime js, Download download, CampaignStore store, GitHubAccount account)
    {
        (this.js, this.download, this.store, this.account) = (js, download, store, account);
        CampaignStore.Wrote += Wrote;
    }

    /// <summary>Something about how campaigns are kept has changed.</summary>
    public event Action? Changed;

    /// <summary>The device couldn't keep the last change. It is only in memory then, so the GM has to know at once.</summary>
    public string? Problem { get; private set; }

    /// <summary>The campaigns on the device. Older versions tied the example to its own repository, where nobody's changes belong.</summary>
    public async Task<List<Kept>> List() =>
        [.. JsonSerializer.Deserialize(await js.InvokeAsync<string>("device.list"), ShelfJson.Default.ListKept)!.Select(Untied).OrderBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase)];

    private static Kept Untied(Kept k) => k.Repo == Example ? k with { Repo = null, Commit = null, Files = [], Pictures = k.Shown } : k;

    public Kept? Of(string slug) => open.GetValueOrDefault(slug)?.Kept;

    /// <summary>Puts a campaign where the store finds it. False if it isn't on this device.</summary>
    public async Task<bool> Open(string slug)
    {
        if (open.ContainsKey(slug)) return true;
        await opening.WaitAsync();
        try
        {
            if (open.ContainsKey(slug)) return true;
            if ((await List()).FirstOrDefault(k => k.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)) is not { } kept) return false;
            var files = await Texts(kept.Slug);
            var folder = Root + kept.Slug;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            foreach (var (path, text) in files) Put(kept.Slug, path, text);
            var o = open[kept.Slug] = new(kept, files);
            // An older campaign is brought up to date the first time it is read.
            if (CampaignStore.Head(files.GetValueOrDefault("campaign.md") ?? "").Format < CampaignStore.Format && store.Load(kept.Slug) is { Closed: null })
                foreach (var path in InMemory(kept.Slug).Concat(files.Keys)) o.Written.Add(path);
            _ = Settle(o);
            return true;
        }
        finally { opening.Release(); }
    }

    private async Task Settle(Opened o)
    {
        await Flush(o);
        await WithFolder(o);
        await Glance(o);
    }

    private async Task<Dictionary<string, string>> Texts(string slug) =>
        JsonSerializer.Deserialize(await js.InvokeAsync<string>("device.texts", slug), ShelfJson.Default.DictionaryStringString)!;

    private static IEnumerable<string> InMemory(string slug) => Directory.EnumerateFiles(Root + slug, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Root + slug, f)).Where(Keeps);

    // A backup is a copy beside the files, for a GM who can open their folder. Here nobody can.
    private static bool Keeps(string path) => !path.StartsWith(".studio/backups/") && !path.EndsWith(".tmp");

    private static void Put(string slug, string path, string? text)
    {
        var file = Path.Combine(Root + slug, path);
        if (text is null) { File.Delete(file); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, Encoding.UTF8.GetBytes(text));
    }

    private static string? Now(string slug, string path) => Path.Combine(Root + slug, path) is var file && File.Exists(file) ? Encoding.UTF8.GetString(File.ReadAllBytes(file)) : null;

    // ---- What the app writes

    private void Wrote(string file)
    {
        if (!file.StartsWith(Root)) return;
        var parts = file[Root.Length..].Split('/', 2);
        if (parts.Length < 2 || !Keeps(parts[1]) || !open.TryGetValue(parts[0], out var o)) return;
        o.Written.Add(parts[1]);
        if (o.Soon) return;
        o.Soon = true;
        Busy(true);
        _ = Later();

        async Task Later()
        {
            // One save can write several files. They are kept together, once all of them are written.
            await Task.Yield();
            o.Soon = false;
            // On a PC, the pages hear of a change from the folder itself.
            if (o.Written.Any(w => !w.StartsWith(".studio/"))) store.Announce();
            await Flush(o);
            await WithFolder(o);
        }
    }

    private void Busy(bool on) { try { ((IJSInProcessRuntime)js).InvokeVoid("device.busy", on); } catch (JSException) { } }

    /// <summary>Brings the database up to date with what the app wrote.</summary>
    private async Task Flush(Opened o)
    {
        await o.Turn.WaitAsync();
        try
        {
            while (o.Written.Count > 0)
            {
                var slug = o.Kept.Slug;
                var paths = o.Written.ToList();
                o.Written.Clear();
                var texts = paths.Select(p => new Text(p, o.Known.GetValueOrDefault(p), Now(slug, p))).Where(t => t.Was != t.Now).ToList();
                if (texts.Count == 0) continue;
                Answer answer;
                try { answer = await js.InvokeAsync<Answer>("device.save", slug, null, o.Kept.Rev, texts, Array.Empty<string>()); }
                catch (JSException)
                {
                    foreach (var p in paths) o.Written.Add(p);
                    Say("Your last changes aren't saved. This browser couldn't store them, and there may be no room left on this device. Keep this page open, make room, and then change something to try again.");
                    return;
                }
                if (answer.Clashes.Length > 0)
                {
                    await Newer(o);
                    // All of it or nothing, as on a PC.
                    if (open.ContainsKey(slug)) foreach (var t in texts) Put(slug, t.Path, o.Known.GetValueOrDefault(t.Path));
                    store.Announce();
                    Say(answer.Clashes.Contains("*") ? "This campaign was removed from this device in another tab." : "The same page was changed in another tab at the same moment. This tab now shows the other version. Make your last change again.");
                    return;
                }
                foreach (var t in texts) Know(o, t.Path, t.Now);
                // Another tab changed something in between.
                var alone = answer.Rev == o.Kept.Rev + 1;
                o.Kept = o.Kept with { Rev = answer.Rev };
                if (!alone) await Newer(o);
                Say(null);
            }
        }
        finally
        {
            Busy(open.Values.Any(x => x.Written.Count > 0));
            o.Turn.Release();
        }
        Changed?.Invoke();
    }

    private static void Know(Opened o, string path, string? text) { if (text is null) o.Known.Remove(path); else o.Known[path] = text; }

    private void Say(string? problem)
    {
        if (problem == Problem) return;
        Problem = problem;
        Changed?.Invoke();
    }

    public void Understood() => Say(null);

    /// <summary>Takes over what another tab has kept. What this tab has written since stays, and is dealt with when it is kept.</summary>
    private async Task Newer(Opened o)
    {
        var slug = o.Kept.Slug;
        if ((await List()).FirstOrDefault(k => k.Slug == slug) is not { } kept) { Forget(slug); return; }
        var now = await Texts(slug);
        foreach (var path in o.Known.Keys.Union(now.Keys).Where(p => o.Known.GetValueOrDefault(p) != now.GetValueOrDefault(p) && !o.Written.Contains(p)).ToList())
        {
            var text = now.GetValueOrDefault(path);
            Put(slug, path, text);
            Know(o, path, text);
        }
        o.Kept = kept;
        store.Announce();
    }

    /// <summary>Called from the browser when another tab kept something, or when this one comes back into view.</summary>
    [JSInvokable]
    public async Task Elsewhere(string? slug)
    {
        foreach (var o in open.Values.Where(o => slug is null || o.Kept.Slug == slug).ToList())
        {
            await o.Turn.WaitAsync();
            try { if ((await List()).FirstOrDefault(k => k.Slug == o.Kept.Slug) is not { } k || k.Rev != o.Kept.Rev) await Newer(o); }
            finally { o.Turn.Release(); }
            // Another program can have changed the folder while the GM was there.
            if (slug is null) await WithFolder(o);
        }
        Changed?.Invoke();
    }

    /// <summary>Called from the browser with a picture for an entry. Returns what to write there, or why it wasn't saved.</summary>
    [JSInvokable]
    public async Task<Shown> Picture(string slug, byte[] bytes)
    {
        if (!open.TryGetValue(slug, out var o)) return new(null, "The campaign isn't open anymore.");
        if (bytes.Length > Images.Most) return new(null, "That picture is too big. The most is 20 MB.");
        if (Images.Extension(bytes) is not { } type) return new(null, "That isn't a PNG, JPEG, GIF or WebP picture.");
        var file = new RepoFile($"images/{DateTime.Now:yyyy-MM-dd-HHmmss-fff}{type}", Download.Sha(bytes));
        await o.Turn.WaitAsync();
        try
        {
            if (!await Keep(o, o.Kept with { Pictures = [.. o.Kept.Shown, file] }, [], [], [(file.Path, bytes)]))
                return new(null, "The picture wasn't saved, because the campaign was changed in another tab. Try again.");
        }
        catch (DownloadException e) { return new(null, e.Message); }
        finally { o.Turn.Release(); }
        _ = WithFolder(o);
        return new($"![]({file.Path})", null);
    }

    /// <summary>Keeps everything given here or nothing. False if another tab was first. The caller has the turn.</summary>
    private async Task<bool> Keep(Opened o, Kept next, IReadOnlyList<Text> texts, IReadOnlyList<string> gone, IReadOnlyList<(string Path, byte[] Bytes)> pictures)
    {
        try
        {
            await js.InvokeVoidAsync("device.begin");
            foreach (var (path, bytes) in pictures) await js.InvokeVoidAsync("device.add", path, bytes);
            var answer = await js.InvokeAsync<Answer>("device.save", next.Slug, JsonSerializer.Serialize(next, ShelfJson.Default.Kept), o.Kept.Rev, texts, gone);
            if (answer.Clashes.Length > 0) { await Newer(o); return false; }
            foreach (var t in texts) Know(o, t.Path, t.Now);
            o.Kept = next with { Rev = answer.Rev };
            return true;
        }
        catch (JSException) { throw new DownloadException("The browser couldn't store it. There may be no room left on this device."); }
    }

    // ---- Other places

    /// <summary>This device, for an exchange with another place. Next says what to remember about that place afterwards.</summary>
    private sealed class Here(Shelf shelf, Opened o, Func<Kept, IReadOnlyList<RepoFile>, There, Kept> next) : IHere
    {
        public async Task<IReadOnlyDictionary<string, string>> Look()
        {
            await shelf.Flush(o);
            if (o.Written.Count > 0) throw new DownloadException("Your last changes couldn't be kept on this device yet.");
            return o.Files();
        }

        public async Task<byte[]> Read(string path) => path.StartsWith("images/")
            ? await shelf.js.InvokeAsync<byte[]?>("device.picture", o.Kept.Slug, path) ?? throw new DownloadException($"{path} is missing on this device.")
            : Encoding.UTF8.GetBytes(o.Known[path]);

        public async Task<bool> Take(IReadOnlyDictionary<string, byte[]?> files, IReadOnlyDictionary<string, string> was, IReadOnlyDictionary<string, string> common, There there)
        {
            await shelf.Flush(o);
            await o.Turn.WaitAsync();
            try
            {
                var (mine, both) = (o.Files(), common.ToDictionary(StringComparer.Ordinal));
                var (texts, gone, pictures, shown) = (new List<Text>(), new List<string>(), new List<(string, byte[])>(), o.Kept.Shown.ToDictionary(p => p.Path));
                foreach (var (path, bytes) in files)
                {
                    if (mine.GetValueOrDefault(path) != was.GetValueOrDefault(path) || o.Written.Contains(path))
                    {
                        // Changed here since. What was common before stays that, so the next exchange sees both changes.
                        if (was.GetValueOrDefault(path) is { } old) both[path] = old; else both.Remove(path);
                        continue;
                    }
                    if (!path.StartsWith("images/")) texts.Add(new(path, o.Known.GetValueOrDefault(path), bytes is null ? null : Encoding.UTF8.GetString(bytes)));
                    else if (bytes is null) { gone.Add(path); shown.Remove(path); }
                    else { pictures.Add((path, bytes)); shown[path] = new(path, Download.Sha(bytes)); }
                }
                var name = texts.FirstOrDefault(t => t.Path == "campaign.md")?.Now is { } about ? CampaignStore.Head(about).Name ?? o.Kept.Slug : o.Kept.Name;
                var kept = next(o.Kept, [.. both.Select(f => new RepoFile(f.Key, f.Value))], there) with { Name = name, Pictures = [.. shown.Values] };
                if (!await shelf.Keep(o, kept, texts, gone, pictures)) return false;
                foreach (var t in texts.Where(t => !o.Written.Contains(t.Path))) Put(o.Kept.Slug, t.Path, t.Now);
                if (texts.Count > 0) shelf.store.Announce();
                return true;
            }
            finally { o.Turn.Release(); }
        }
    }

    /// <summary>How many files here are different from GitHub, as far as this device knows.</summary>
    public IReadOnlyList<string> Waiting(string slug)
    {
        if (!open.TryGetValue(slug, out var o) || o.Kept.Repo is null) return [];
        var (mine, common) = (o.Files(), o.Kept.Files.ToDictionary(f => f.Path, f => f.Sha));
        return [.. mine.Keys.Union(common.Keys).Where(p => mine.GetValueOrDefault(p) != common.GetValueOrDefault(p)).Order(StringComparer.Ordinal)];
    }

    private readonly Dictionary<string, (DateTime When, bool Newer)> looked = [];
    /// <summary>True if GitHub had something newer the last time this device looked.</summary>
    public bool Arriving(string slug) => looked.GetValueOrDefault(slug).Newer;

    /// <summary>Asks GitHub if there is something new, at most every ten minutes. Nothing is brought in before the GM syncs.</summary>
    private async Task Glance(Opened o)
    {
        if (o.Kept.Repo is not { } repo || account.Login is null || DateTime.UtcNow - looked.GetValueOrDefault(o.Kept.Slug).When < TimeSpan.FromMinutes(10)) return;
        try
        {
            var (token, _) = await account.Token();
            if (token is null) return;
            looked[o.Kept.Slug] = (DateTime.UtcNow, await download.Newest(repo, "HEAD", token) is { } newest && newest != o.Kept.Commit);
            Changed?.Invoke();
        }
        // Without internet, the GM finds out when they sync.
        catch (DownloadException) { }
    }

    /// <summary>Syncs a campaign with its repository on GitHub.</summary>
    public async Task<Exchanged> Sync(string slug, string? note, IReadOnlyDictionary<string, Pick> picks)
    {
        if (!open.TryGetValue(slug, out var o) || o.Kept.Repo is not { } repo) return new("This campaign isn't on GitHub.", []);
        await o.Exchanging.WaitAsync();
        try
        {
            var here = new Here(this, o, (k, files, there) => k with { Commit = there.Moment, Files = files, Got = DateTime.UtcNow, Note = null });
            var done = await Exchange.Run(here, new GitHubPlace(download, account, repo, o.Kept.Commit), o.Kept.Files.ToDictionary(f => f.Path, f => f.Sha), string.IsNullOrWhiteSpace(note) ? o.Kept.Note : note, picks);
            if (done is { Problem: null, Clashes.Count: 0 }) looked[slug] = (DateTime.UtcNow, false);
            return done;
        }
        catch (DownloadException e) { return new(e.Message, []); }
        finally
        {
            o.Exchanging.Release();
            Changed?.Invoke();
            _ = WithFolder(o);
        }
    }

    /// <summary>Puts a campaign in a new private repository, or goes on with that if it stopped halfway.</summary>
    public async Task<Exchanged> PutOnGitHub(string slug, string name)
    {
        if (!open.TryGetValue(slug, out var o)) return new("This campaign isn't open.", []);
        if (o.Kept.Repo is null)
        {
            var made = await account.Create(name);
            if (made.Url is null) return new(made.Problem ?? "GitHub didn't say where the new repository is. Nothing was sent. Try again.", []);
            var repo = new Uri(made.Url).AbsolutePath.Trim('/') is var path && path.EndsWith(".git") ? path[..^4] : path;
            try
            {
                var (token, problem) = await account.Token();
                if (token is null) return new(problem, []);
                if (await download.Newest(repo, "HEAD", token) is not null) return new("The repository on GitHub isn't empty, so nothing was sent to it. Choose another name.", []);
                await o.Turn.WaitAsync();
                try { if (!await Keep(o, o.Kept with { Repo = repo, Commit = null, Files = [] }, [], [], [])) return new("The campaign was changed in another tab at the same moment. Try again.", []); }
                finally { o.Turn.Release(); }
            }
            catch (DownloadException e) { return new(e.Message, []); }
        }
        return await Sync(slug, "Start from the web app", new Dictionary<string, Pick>());
    }

    // ---- The folder

    private readonly Dictionary<string, Exchanged> folders = [];
    private readonly Dictionary<string, string> allowed = [];
    /// <summary>"granted" once the browser lets the app use the folder. After a while it wants the GM to say so again.</summary>
    public string? Allowed(string slug) => allowed.GetValueOrDefault(slug);
    /// <summary>What went wrong with the folder the last time, or what changed both there and here.</summary>
    public Exchanged? FolderTrouble(string slug) => folders.GetValueOrDefault(slug);

    /// <summary>Brings the folder and this device to the same state, if the GM chose one. Nobody has to ask for it.</summary>
    private async Task WithFolder(Opened o, bool asking = false, IReadOnlyDictionary<string, Pick>? picks = null)
    {
        var slug = o.Kept.Slug;
        if (o.Kept.Folder is null) return;
        await o.Exchanging.WaitAsync();
        try
        {
            if (o.Kept.Folder is not { } folder) return;
            allowed[slug] = await js.InvokeAsync<string>("folder.state", slug, asking);
            if (allowed[slug] != "granted") return;
            var place = new FolderPlace(js, slug, folder.Files, folder.Common.Select(f => f.Path).ToHashSet());
            var here = new Here(this, o, (k, files, _) => k with { Folder = folder with { Files = [.. place.Now.Values], Common = files } });
            // Most of the time, both already hold the same, and then nothing has to be written down.
            var common = folder.Common.ToDictionary(f => f.Path, f => f.Sha);
            var (there, mine) = (await place.Look(), await here.Look());
            if (Same(there.Files, mine) && Same(mine, common)) { folders.Remove(slug); return; }
            var done = await Exchange.Run(here, place, common, null, picks);
            if (done.Problem is null && done.Clashes.Count == 0) folders.Remove(slug); else folders[slug] = done;
        }
        catch (Exception e) when (e is DownloadException or JSException) { folders[slug] = new(e is DownloadException ? e.Message : "The folder couldn't be used.", []); }
        finally
        {
            o.Exchanging.Release();
            Changed?.Invoke();
        }
    }

    private static bool Same(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) => a.Count == b.Count && a.All(f => b.GetValueOrDefault(f.Key) == f.Value);

    public ValueTask<bool> CanUseFolders() => js.InvokeAsync<bool>("folder.can");

    public async Task FolderAgain(string slug, IReadOnlyDictionary<string, Pick>? picks = null) { if (open.TryGetValue(slug, out var o)) await WithFolder(o, true, picks); }

    private sealed record Picked(string State, string? Name);

    /// <summary>Lets the GM choose a folder for a campaign. Returns a problem, or null if it is in use or the GM changed their mind.</summary>
    public async Task<string?> ChooseFolder(string slug)
    {
        if (!open.TryGetValue(slug, out var o)) return "This campaign isn't open.";
        var picked = await js.InvokeAsync<Picked>("folder.pick", slug);
        if (Refused(picked) is { } problem) return problem;
        if (picked.State != "ok") return null;
        await o.Exchanging.WaitAsync();
        try
        {
            await js.InvokeVoidAsync("folder.use", slug);
            await o.Turn.WaitAsync();
            try { if (!await Keep(o, o.Kept with { Folder = new(picked.Name!, []) }, [], [], [])) return "The campaign was changed in another tab at the same moment. Try again."; }
            finally { o.Turn.Release(); }
        }
        catch (DownloadException e) { return e.Message; }
        finally { o.Exchanging.Release(); }
        await WithFolder(o);
        return null;
    }

    private static string? Refused(Picked p) => p.State switch
    {
        "refused" => "The browser doesn't let the app use that folder. Choose another one, such as a new folder in Documents.",
        "campaign" => $"There is already a campaign in {p.Name}. Choose an empty folder, or open that campaign from the first page.",
        "taken" => $"{p.Name} already has files in it. Choose another folder.",
        "none" => $"There is no campaign in {p.Name}. Choose the folder that has its campaign.md.",
        "used" => $"That folder is already used for the campaign in {p.Name}.",
        _ => null,
    };

    /// <summary>Stops using the folder. Its files stay as they are.</summary>
    public async Task<string?> LeaveFolder(string slug)
    {
        if (!open.TryGetValue(slug, out var o)) return null;
        await o.Exchanging.WaitAsync();
        await o.Turn.WaitAsync();
        try
        {
            if (!await Keep(o, o.Kept with { Folder = null }, [], [], [])) return "The campaign was changed in another tab at the same moment. Try again.";
            await js.InvokeVoidAsync("folder.forget", slug);
            folders.Remove(slug);
            return null;
        }
        catch (DownloadException e) { return e.Message; }
        finally { o.Turn.Release(); o.Exchanging.Release(); Changed?.Invoke(); }
    }

    /// <summary>Opens a campaign that is already in a folder on this PC, such as one of the PC app. Slug is null if there is none, and the problem says why unless the GM changed their mind.</summary>
    public async Task<(string? Slug, string? Problem)> FromFolder()
    {
        var picked = await js.InvokeAsync<Picked>("folder.pick", (object?)null);
        if (picked.State != "ok") return (null, Refused(picked));
        var slug = await Free(ThreadEditor.FileName(picked.Name!, "campaign"));
        await js.InvokeVoidAsync("folder.use", slug);
        try
        {
            var place = new FolderPlace(js, slug, [], new HashSet<string>());
            var (there, files) = (await place.Look(), new Dictionary<string, byte[]>());
            await place.Get(there, [.. there.Files.Select(f => new RepoFile(f.Key, f.Value))], (f, bytes) => { files[f.Path] = bytes; return Task.CompletedTask; });
            await Add(slug, files, k => k with { Folder = new(picked.Name!, [.. place.Now.Values]) { Common = [.. there.Files.Select(f => new RepoFile(f.Key, f.Value))] } });
            return (slug, null);
        }
        catch (DownloadException e)
        {
            await js.InvokeVoidAsync("folder.forget", slug);
            return (null, e.Message);
        }
    }

    // ---- Coming and going

    /// <summary>A name for a campaign's files that no other campaign on this device has.</summary>
    public async Task<string> Free(string wanted)
    {
        var taken = (await List()).Select(k => k.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var slug = wanted;
        for (var n = 2; taken.Contains(slug); n++) slug = $"{wanted}-{n}";
        return slug;
    }

    /// <summary>Puts a whole campaign on this device, in one step.</summary>
    public async Task Add(string slug, IReadOnlyDictionary<string, byte[]> files, Func<Kept, Kept>? more = null)
    {
        if (files.TryGetValue("campaign.md", out var about) && CampaignStore.Head(Encoding.UTF8.GetString(about)) is var head && head.Format > CampaignStore.Format)
            throw new DownloadException("This campaign was saved by a newer version of Campaign Loom. Get the new version of this app first.");
        var pictures = files.Where(f => f.Key.StartsWith("images/")).ToList();
        var name = about is null ? slug : CampaignStore.Head(Encoding.UTF8.GetString(about)).Name ?? slug;
        var kept = new Kept(slug, name, null, null, DateTime.UtcNow, []) { Pictures = [.. pictures.Select(p => new RepoFile(p.Key, Download.Sha(p.Value)))] };
        var fresh = new Opened(kept, []);
        if (!await Keep(fresh, more?.Invoke(kept) ?? kept, [.. files.Where(f => !f.Key.StartsWith("images/")).Select(f => new Text(f.Key, null, Encoding.UTF8.GetString(f.Value)))], [], [.. pictures.Select(p => (p.Key, p.Value))]))
            throw new DownloadException("There is already a campaign with that name on this device.");
        await js.InvokeVoidAsync("device.persist");
        Changed?.Invoke();
    }

    /// <summary>Gets one of the GM's campaigns from GitHub.</summary>
    public async Task<string> FromGitHub(string repo, Action<int, int> progress)
    {
        var (token, problem) = await account.Token();
        if (token is null) throw new DownloadException(problem!);
        var (commit, files) = await Fetch(repo, await download.Branch(repo, token), token, progress);
        var slug = await Free(repo[(repo.IndexOf('/') + 1)..]);
        await Add(slug, files, k => k with { Repo = repo, Commit = commit, Files = [.. files.Select(f => new RepoFile(f.Key, Download.Sha(f.Value)))] });
        return slug;
    }

    /// <summary>Gets the example, in the version that fits this app.</summary>
    public async Task<Dictionary<string, byte[]>> GetExample(Version app, Action<int, int> progress)
    {
        var tag = MakingCampaigns.For(app, await download.Tags(Example));
        return (await Fetch(Example, tag ?? "HEAD", null, progress)).Files;
    }

    private async Task<(string Commit, Dictionary<string, byte[]> Files)> Fetch(string repo, string branch, string? token, Action<int, int> progress)
    {
        var commit = await download.Newest(repo, branch, token) ?? throw new DownloadException("That repository is still empty.");
        var there = await download.Look(repo, commit, token);
        var files = new Dictionary<string, byte[]>();
        progress(0, there.Files.Count);
        await download.Get(repo, commit, there.Files, (f, bytes) => { files[f.Path] = bytes; progress(files.Count, there.Files.Count); return Task.CompletedTask; }, token);
        return (commit, files);
    }

    /// <summary>Every file of a campaign, to put in one file.</summary>
    public async Task<Dictionary<string, byte[]>> All(string slug)
    {
        if (!open.TryGetValue(slug, out var o)) throw new DownloadException("This campaign isn't open.");
        var here = new Here(this, o, (k, _, _) => k);
        await here.Look();
        var all = new Dictionary<string, byte[]>();
        foreach (var path in o.Known.Keys.Concat(o.Kept.Shown.Select(p => p.Path))) all[path] = await here.Read(path);
        return all;
    }

    public async Task Remove(string slug)
    {
        await js.InvokeVoidAsync("device.remove", slug);
        Forget(slug);
    }

    private void Forget(string slug)
    {
        open.Remove(slug);
        looked.Remove(slug);
        folders.Remove(slug);
        if (Directory.Exists(Root + slug)) Directory.Delete(Root + slug, true);
        store.Announce();
    }

    // ---- What the shared screens ask for

    public void Watch(Campaign c) { if (open.TryGetValue(c.Slug, out var o)) _ = Glance(o); }

    /// <summary>Everything is on the device already. The words go with the next sync.</summary>
    public string? Snapshot(Campaign c, string? note)
    {
        if (!string.IsNullOrWhiteSpace(note) && open.TryGetValue(c.Slug, out var o)) _ = Remember(o, note.Trim());
        return null;
    }

    public string Said => "It is saved on this device.";

    private async Task Remember(Opened o, string note)
    {
        await Flush(o);
        await o.Turn.WaitAsync();
        try { await Keep(o, o.Kept with { Note = note }, [], [], []); }
        catch (DownloadException) { /* Only the words for the commit are lost. */ }
        finally { o.Turn.Release(); }
    }
}
