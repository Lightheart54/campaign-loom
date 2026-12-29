using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CampaignLoom.Campaigns;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;

namespace CampaignLoom;

/// <summary>A newer version of the app. Format is the campaign format it uses, or null if its notes don't say.</summary>
public sealed record NewVersion(string Version, long Size, string Notes, int? Format)
{
    /// <summary>True if the campaigns get a new format, so an app that wasn't updated can't open them any more.</summary>
    public bool ChangesCampaigns => Format > CampaignStore.Format;
}

/// <summary>
/// Updating the app from inside the app: see "Updating" in DESIGN.md. It looks for a newer release on GitHub, downloads it when the GM asks for it,
/// and hands it to Velopack once the app has stopped. Not to be confused with Updates, which is about the campaigns' files.
/// </summary>
public sealed partial class AppUpdates
{
    private sealed record Saved(bool Automatic = true, string? Trying = null, bool? Previews = null);

    private static readonly TimeSpan Often = TimeSpan.FromHours(12);
    private static readonly MarkdownPipeline Plain = new MarkdownPipelineBuilder().DisableHtml().Build();

    private readonly string file, releases;
    private readonly UpdateManager? manager;
    private readonly Lock gate = new();
    private Saved saved = new();
    private UpdateInfo? found;
    private DateTime looked;
    private CancellationTokenSource? download;

    /// <summary>Releases is the app's page on GitHub, or for a test a folder with packages.</summary>
    public AppUpdates(string settings, string? releases, IUpdateSource? source = null, IVelopackLocator? locator = null)
    {
        (file, this.releases) = (Path.Combine(settings, "updates.json"), releases?.TrimEnd('/') ?? "");
        locator ??= VelopackLocator.IsCurrentSet ? VelopackLocator.Current : null;
        if (locator is not null && this.releases.Length > 0)
        {
            source ??= this.releases.StartsWith("https://github.com/") ? new GitHubReleases(this.releases, () => Previews) : new SimpleFileSource(new(this.releases));
            var m = new UpdateManager(source, locator: locator);
            if (m.IsInstalled) manager = m;
            HasPreviews = locator.Channel == "win-x64";
        }
        try { if (File.Exists(file)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        if (manager is null || saved.Trying is not { } tried) return;
        // This is the first start after an update, or after one that went wrong. Velopack then starts the old version again.
        if (tried == Current) Done = $"Campaign Loom was updated to version {Current}.";
        else Failed = $"The update to version {tried} didn't work, so this is still version {Current}. Nothing is lost. {(OperatingSystem.IsMacOS() ? "Try again, and allow the change if your Mac asks for permission." : "Restart your computer, then try again.")}";
        try { Save(saved with { Trying = null }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* It is said once more at the next start. */ }
    }

    /// <summary>False if the app wasn't installed but runs from its source code, where Git brings the updates.</summary>
    public bool Available => manager is not null;
    public string Current => manager?.CurrentVersion?.ToString() ?? typeof(AppUpdates).Assembly.GetName().Version!.ToString(3);

    /// <summary>What came of an update just before this start.</summary>
    public string? Done { get; }
    public string? Failed { get; }

    public NewVersion? Next { get; private set; }
    public bool Looking { get; private set; }
    /// <summary>True once the app has looked and got an answer.</summary>
    public bool Looked => looked != default;
    /// <summary>How much of the new version is here, in percent. Null if it isn't being downloaded.</summary>
    public int? Progress { get; private set; }
    /// <summary>True if the new version is downloaded and checked, so that only a restart is missing.</summary>
    public bool Ready { get; private set; }
    public string? Problem { get; private set; }

    public event Action? Changed;

    /// <summary>Whether the app looks by itself, when the first page is opened.</summary>
    public bool Automatic => saved.Automatic;
    public void LookByItself(bool on) => Save(saved with { Automatic = on });

    /// <summary>Whether previews are made for this kind of computer: see "Previews" in DESIGN.md.</summary>
    public bool HasPreviews { get; }

    /// <summary>Whether previews are offered too. Until the GM chooses, that is so if they installed one.</summary>
    public bool Previews => HasPreviews && (saved.Previews ?? manager?.CurrentVersion?.IsPrerelease ?? false);

    /// <summary>Looks again right away, because what was found before may not be on offer any more.</summary>
    public Task OfferPreviews(bool on)
    {
        Save(saved with { Previews = on });
        return Look();
    }

    /// <summary>The page with what is new in a version.</summary>
    public string? NotesUrl(string version) => releases.StartsWith("https://") ? $"{releases}/releases/tag/v{version}" : null;

    /// <summary>Looks by itself, unless the GM turned that off or it did so not long ago. If it can't, nobody is bothered with it.</summary>
    public Task Glance() => Automatic && DateTime.UtcNow - looked > Often ? Look(quiet: true) : Task.CompletedTask;

    public async Task Look(bool quiet = false)
    {
        lock (gate)
        {
            if (manager is null || Looking || Progress is not null) return;
            Looking = true;
        }
        if (!quiet) Problem = null;
        Changed?.Invoke();
        try
        {
            var info = await manager.CheckForUpdatesAsync();
            var version = info?.TargetFullRelease.Version.ToString();
            // One that is already downloaded stays ready, also when the app was restarted since.
            Ready = info is not null && manager.UpdatePendingRestart?.Version == info.TargetFullRelease.Version;
            (found, looked) = (info, DateTime.UtcNow);
            Next = info is null ? null : new(version!, info.TargetFullRelease.Size, Shown(info.TargetFullRelease.NotesMarkdown ?? ""), FormatIn(info.TargetFullRelease.NotesMarkdown));
        }
        // Whatever goes wrong here, the app itself has to go on.
        catch (Exception e) { if (!quiet) Problem = $"Campaign Loom couldn't look for a new version. Check your internet connection and try again. {e.Message}"; }
        finally { Looking = false; }
        Changed?.Invoke();
    }

    public async Task Download()
    {
        CancellationToken cancel;
        UpdateInfo info;
        lock (gate)
        {
            if (manager is null || found is null || Ready || Looking || Progress is not null) return;
            (info, Progress, Problem) = (found, 0, null);
            cancel = (download = new()).Token;
        }
        Changed?.Invoke();
        try
        {
            await manager.DownloadUpdatesAsync(info, p => { Progress = p; Changed?.Invoke(); }, cancel);
            Ready = true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (ChecksumFailedException) { Problem = "The download arrived damaged, so it wasn't used. Try again."; }
        // A full disk, no connection, or anything else: the version that runs isn't touched yet.
        catch (Exception e) { Problem = $"The new version couldn't be downloaded. {e.Message}"; }
        finally { lock (gate) { Progress = null; download.Dispose(); download = null; } }
        Changed?.Invoke();
    }

    public void StopDownload() { lock (gate) download?.Cancel(); }

    /// <summary>True once the GM chose to restart into the new version.</summary>
    public bool Restarting { get; private set; }

    /// <summary>Call this just before the app stops, so that the next start knows what was tried.</summary>
    public void Restart()
    {
        if (!Ready || Next is null) return;
        Save(saved with { Trying = Next.Version });
        Restarting = true;
    }

    /// <summary>
    /// Starts Velopack's own program, which waits for this one to end, replaces the app's folder and starts the app again. It waits a minute at most, so this has
    /// to be the last thing the app does, when Git is finished too.
    /// </summary>
    public void Install(string[] args) =>
        manager!.WaitExitThenApplyUpdates(found!.TargetFullRelease, restart: true, restartArgs: [.. args.Where(a => a != Updated), Updated]);

    /// <summary>Tells the app that it was started by an update, so a page is already waiting for it.</summary>
    public const string Updated = "--Updated=true";

    /// <summary>The builds add the format to the notes: see installer/build.ps1 and build-mac.sh.</summary>
    [GeneratedRegex(@"<!-- campaign-format: (\d+) -->")]
    private static partial Regex FormatMark();

    internal static int? FormatIn(string? notes) => FormatMark().Match(notes ?? "") is { Success: true } m && int.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The notes as HTML. A link opens in a tab of its own, so the GM doesn't lose the app.</summary>
    internal static string Shown(string notes)
    {
        var doc = Markdown.Parse(FormatMark().Replace(notes, "").Trim(), Plain);
        foreach (var link in doc.Descendants<LinkInline>())
        {
            var html = link.GetAttributes();
            html.AddProperty("target", "_blank");
            html.AddProperty("rel", "noopener");
        }
        return doc.ToHtml(Plain);
    }

    private void Save(Saved next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(next));
        File.Move(file + ".tmp", file, overwrite: true);
        saved = next;
    }
}
