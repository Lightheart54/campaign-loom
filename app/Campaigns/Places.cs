using System.Text.Json;

namespace CampaignLoom.Campaigns;

/// <summary>What to do when the app starts over: use another folder for the campaigns, or only look again if Path is null. Bring moves the campaigns there.</summary>
public sealed record NextFolder(string? Path, bool Bring);

/// <summary>
/// Where things are kept on this PC. Settings holds what belongs to the app: the colors, the GitHub sign-in and which campaigns
/// folder to use. The campaigns have a folder of their own. Neither is in the app's folder, because an update replaces that one.
/// The campaigns folder is settled while the app starts, before anything has a campaign open.
/// </summary>
public sealed class Places
{
    private sealed record Saved(string? Campaigns);

    private readonly string app;
    private string File => Path.Combine(Settings, "settings.json");

    public string Settings { get; }

    /// <summary>The campaigns folder in use.</summary>
    public string Library { get; private set; } = "";

    /// <summary>The folder a new GM gets. Not Documents, because OneDrive often syncs that, and it can damage a Git repository.</summary>
    public string Usual { get; }

    /// <summary>True if the campaigns are still in the app's own folder, as they were until December 2026.</summary>
    public bool InApp { get; private set; }

    /// <summary>True if the campaigns folder isn't there, such as on a drive that isn't plugged in. Nothing is made in its place.</summary>
    public bool Missing { get; private set; }

    /// <summary>False if this start was told which folder to use, so the GM can't change it from the app.</summary>
    public bool CanChange { get; private set; } = true;

    /// <summary>What came of a move or change just before this start.</summary>
    public string? Done { get; private set; }
    public string? Problem { get; private set; }

    /// <summary>Another number each time the app starts, so an open page can tell that it did.</summary>
    public string Run { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Set by the GM, just before the app starts over to use it.</summary>
    public NextFolder? Next { get; set; }

    private Places(string settings, string usual, string app) => (Settings, Usual, this.app) = (settings, Path.GetFullPath(usual), Path.GetFullPath(app));

    /// <summary>
    /// Copies the colors and the choice of campaigns folder from where they were under the app's old name, and returns the folder to
    /// use. If they can't be copied, that is the old one: starting without them would look as if every campaign were lost.
    /// </summary>
    public static string BringSettings(string old, string now)
    {
        try
        {
            foreach (var name in new[] { "theme.json", "settings.json" })
            {
                var (from, to) = (Path.Combine(old, name), Path.Combine(now, name));
                if (!System.IO.File.Exists(from) || System.IO.File.Exists(to)) continue;
                Directory.CreateDirectory(now);
                System.IO.File.Copy(from, to + ".tmp", overwrite: true);
                System.IO.File.Move(to + ".tmp", to);
            }
            return now;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return old; }
    }

    /// <summary>A folder this start was told to use, such as a throwaway copy.</summary>
    public static Places Fixed(string library, string settings, string app) => new(settings, library, app) { Library = Path.GetFullPath(library), CanChange = false };

    /// <summary>Finds the campaigns folder, and changes it first if the GM asked for that. Old is where the campaigns were kept in the app's own folder.</summary>
    public static Places Find(string settings, string usual, string app, string old, NextFolder? next = null)
    {
        var p = new Places(settings, usual, app);
        Directory.CreateDirectory(settings);
        old = Path.GetFullPath(old);
        var chosen = p.Read(out var unreadable);
        if (chosen is not null) p.Library = chosen;
        else if (!unreadable && Campaigns(old).Any()) (p.Library, p.InApp) = (old, true);
        else p.Library = p.Usual;

        if (next?.Path is not null) p.Change(next.Path, next.Bring);
        if (unreadable && next?.Path is null) p.Problem = $"The app's settings couldn't be read, so it is using the usual folder. If your campaigns are in another one, choose it again. {p.File}";
        if (p.InApp) return p;
        // A folder that was in use before and is gone isn't a new start. An empty one would look as if every campaign were lost.
        if (Directory.Exists(p.Library)) { if (chosen is null && !unreadable && next?.Path is null) p.Save(p.Library); }
        else if (chosen is null && !unreadable) { Directory.CreateDirectory(p.Library); p.Save(p.Library); }
        else p.Missing = true;
        return p;
    }

    /// <summary>The folders in here that are campaigns. One that starts with a dot is unfinished.</summary>
    public static IEnumerable<string> Campaigns(string library) => !Directory.Exists(library) ? []
        : Directory.GetDirectories(library).Where(d => !Path.GetFileName(d).StartsWith('.') && System.IO.File.Exists(Path.Combine(d, "campaign.md"))).Order();

    /// <summary>A path as the GM typed or pasted it. Windows puts quotes around a copied one.</summary>
    public static string Clean(string typed) => Environment.ExpandEnvironmentVariables(typed.Trim().Trim('"').Trim());

    /// <summary>Why the campaigns can't be kept there, or null if they can. It writes nothing.</summary>
    public string? Refuse(string typed)
    {
        var path = Clean(typed);
        if (path.Length == 0) return "Give the folder's whole path.";
        if (!Path.IsPathFullyQualified(path)) return OperatingSystem.IsWindows() ? @"Give the whole path, such as C:\Games\Campaign Loom." : "Give the whole path, from the first slash.";
        try { path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return "That isn't a path this PC can use."; }
        if (Path.GetPathRoot(path) is { } root && Same(Path.TrimEndingDirectorySeparator(root), path)) return "Choose a folder on that drive, not the whole drive.";
        if (System.IO.File.Exists(path)) return "That is a file, not a folder.";
        if (!Missing && Same(path, Library)) return "Your campaigns are already kept there.";
        if (Inside(path, app) || Inside(path, AppContext.BaseDirectory)) return "That is in the app's own folder, which an update can replace.";
        if (Inside(path, Library)) return "That is inside the folder you use now. Choose one outside it.";
        if (Inside(Library, path)) return "The folder you use now is inside that one. Choose another.";
        if (System.IO.File.Exists(Path.Combine(path, "campaign.md"))) return "That is a campaign. Choose the folder that it is in.";
        for (var up = path; up is not null; up = Path.GetDirectoryName(up))
            if (Path.Exists(Path.Combine(up, ".git"))) return $"{up} is a Git repository, so your campaigns could end up in it. Choose a folder outside it.";
        return null;
    }

    /// <summary>Why it isn't a good place, although it can be used.</summary>
    public static string? Warn(string typed)
    {
        var path = Clean(typed);
        if (!Path.IsPathFullyQualified(path)) return null;
        var synced = new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable).Any(o => !string.IsNullOrEmpty(o) && Inside(path, o))
            || path.Split('/', '\\').Any(part => new[] { "OneDrive", "Dropbox", "Google Drive", "My Drive", "iCloudDrive", "CloudStorage", "Mobile Documents" }.Any(s => part.Equals(s, StringComparison.OrdinalIgnoreCase) || part.StartsWith(s + " ", StringComparison.OrdinalIgnoreCase)));
        if (synced) return "That folder is synced by another program, such as OneDrive. That can damage a campaign's history. Campaign Loom can keep a copy on GitHub instead.";
        // iCloud can sync these two without a sign of it in the path.
        if (OperatingSystem.IsMacOS() && new[] { "Documents", "Desktop" }.Any(f => Inside(path, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), f))))
            return "iCloud may sync that folder, which can damage a campaign's history. Choose one outside Documents and Desktop, unless you know that iCloud leaves them alone.";
        try { if (path.StartsWith(@"\\") || new DriveInfo(path).DriveType == DriveType.Network) return "That is a network folder. The app may be slow there, and your campaigns are gone whenever the network is."; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    private void Change(string typed, bool bring)
    {
        if (Refuse(typed) is { } no) { Problem = no; return; }
        var to = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Clean(typed)));
        var from = Library;
        var moved = 0;
        MoveLibrary? move = null;
        try
        {
            Directory.CreateDirectory(to);
            var probe = Path.Combine(to, $".write-{Guid.NewGuid():N}");
            System.IO.File.WriteAllText(probe, "");
            System.IO.File.Delete(probe);
            if (bring)
            {
                move = new MoveLibrary(from, to);
                moved = move.Run();
            }
            Save(to);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            move?.TakeBack();
            Problem = $"Nothing was changed, and your campaigns are where they were. {e.Message}";
            return;
        }
        (Library, InApp, Missing) = (to, false, false);
        if (moved == 0) { Done = $"Your campaigns are now kept in {to}."; return; }
        Done = $"{(moved == 1 ? "Your campaign was" : $"Your {moved} campaigns were")} copied to {to} and checked. The old copies are still in {from}. Delete them once you're sure that everything is here.";
        // Only a help for whoever finds the old folder later.
        try { System.IO.File.WriteAllText(Path.Combine(from, "MOVED.txt"), $"Campaign Loom now keeps these campaigns in:\r\n{to}\r\n\r\nThe folders here are the old copies. Changes to them aren't used.\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string? Read(out bool unreadable)
    {
        unreadable = false;
        if (!System.IO.File.Exists(File)) return null;
        try { if (JsonSerializer.Deserialize<Saved>(System.IO.File.ReadAllText(File))?.Campaigns is { } path && Path.IsPathFullyQualified(path)) return Path.GetFullPath(path); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        unreadable = true;
        return null;
    }

    private void Save(string library)
    {
        System.IO.File.WriteAllText(File + ".tmp", JsonSerializer.Serialize(new Saved(library), new JsonSerializerOptions { WriteIndented = true }));
        System.IO.File.Move(File + ".tmp", File, overwrite: true);
    }

    private static readonly StringComparison Case = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), Case);
    private static bool Inside(string path, string folder) => Same(path, folder) || path.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, Case);
}
