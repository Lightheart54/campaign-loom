using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace CampaignLoom;

/// <summary>
/// Starting from an icon: only one copy runs, the browser opens by itself, and the GM can quit from the first page.
/// None of it happens while developing, where the terminal does these things: see "Desktop" in appsettings.Development.json.
/// </summary>
public sealed partial class Launch(bool desktop)
{
    private const string Title = "Campaign Loom";
    // Windows forgets the name when the program ends, however it ends. It is kept while the app starts over, such as during a move.
    private static Mutex? only;
    private volatile bool quitting, updating;

    /// <summary>True if the app was started from an icon, so there is no terminal to stop it in.</summary>
    public bool Desktop => desktop;

    /// <summary>False if there is already a copy at this address, which is shown instead, or if another program is in the way.</summary>
    public static async Task<bool> First(string address, Action<string> open, Action<string> tell, TimeSpan patience)
    {
        var port = new Uri(address).Port;
        // Elsewhere, a plain name only counts within one session, and on a Mac every start is a session of its own: see Detach.
        var first = false;
        var name = OperatingSystem.IsWindows() ? new Mutex(false, $"CampaignLoom-{port}", out first)
            : new Mutex(false, $"CampaignLoom-{port}", new NamedWaitHandleOptions { CurrentSessionOnly = false, CurrentUserOnly = true }, out first);
        if (first)
        {
            only = name;
            // Asking a port where nothing listens takes Windows seconds, so look first.
            if (!Taken(port)) return true;
            if (await Answers(address)) open(address);
            else tell($"Another program is using the address Campaign Loom needs, {address}. Close that program, or restart your PC, then try again.");
            return false;
        }
        name.Dispose();
        // The other copy may still be starting, or be moving the campaigns to another folder.
        for (var wait = Stopwatch.StartNew(); wait.Elapsed < patience; await Task.Delay(300))
            if (Taken(port) && await Answers(address))
            {
                open(address);
                return false;
            }
        tell("Campaign Loom is already running, but it is busy and doesn't answer. Wait a moment, then try again.");
        return false;
    }

    /// <summary>
    /// On a Mac, clicking the icon of an app that is running only tells that app, and starts nothing. So the app that was clicked starts a
    /// second process, which does the work, and ends. The next click then starts the app again, and First shows the copy that is running.
    /// Returns true if this is the process that has to end.
    /// </summary>
    public static bool Detach(string[] args)
    {
        const string mark = "CAMPAIGN_LOOM_DETACHED";
        if (!OperatingSystem.IsMacOS() || Environment.ProcessPath is not { } program || !program.Contains(".app/Contents/MacOS/")) return false;
        if (Environment.GetEnvironmentVariable(mark) is not null)
        {
            // Without a session of its own, macOS would end it together with the first process.
            _ = NewSession();
            Environment.SetEnvironmentVariable(mark, null);
            return false;
        }
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment[mark] = "1";
        using var second = Process.Start(start)!;
        for (var wait = Stopwatch.StartNew(); !second.HasExited && SessionOf(second.Id) != second.Id && wait.Elapsed < TimeSpan.FromSeconds(30);) Thread.Sleep(50);
        return true;
    }

    [LibraryImport("libc", EntryPoint = "setsid")]
    private static partial int NewSession();

    [LibraryImport("libc", EntryPoint = "getsid")]
    private static partial int SessionOf(int process);

    private static bool Taken(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port);

    /// <summary>Whether it is Campaign Loom that answers there. Its /run gives 32 letters and digits: see Places.Run.</summary>
    private static async Task<bool> Answers(string address)
    {
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
            return Guid.TryParseExact(await http.GetStringAsync(new Uri(new Uri(address), "/run")), "N", out _);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException) { return false; }
    }

    public static void OpenBrowser(string address)
    {
        // A browser started from the app's folder would keep an update from replacing that folder.
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or PlatformNotSupportedException)
        {
            Tell($"Campaign Loom is running, but your browser couldn't be opened. Open it yourself and go to {address}.");
        }
    }

    /// <summary>Says something when there is no page to say it on.</summary>
    public static void Tell(string message)
    {
        const uint warning = 0x30, inFront = 0x10000;
        if (OperatingSystem.IsWindows()) MessageBox(0, message, Title, warning | inFront);
        else if (OperatingSystem.IsMacOS())
        {
            // The message is an argument of the script, so nothing in it can be taken for a part of the script.
            string[] script = ["-e", "on run {message, name}", "-e", "activate", "-e", "display dialog message with title name buttons {\"OK\"} default button 1 with icon caution", "-e", "end run", message, Title];
            try { using var box = Process.Start("/usr/bin/osascript", script); box.WaitForExit(); }
            catch (System.ComponentModel.Win32Exception) { Console.Error.WriteLine(message); }
        }
        else Console.Error.WriteLine(message);
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);

    /// <summary>The GM chose to quit. The app stops once the browser has the page that says so.</summary>
    public void Quit() => quitting = true;

    /// <summary>The GM chose to restart into a new version. The same goes for this, and that page waits until the app is back.</summary>
    public void Update() => updating = true;

    public void Map(WebApplication app, string run)
    {
        app.MapGet("/stopped", (HttpContext context) => quitting ? Last(app, context, "Campaign Loom has stopped", "<p>You can close this tab. To start again, open Campaign Loom from its icon.</p>") : Results.Redirect("/"));
        app.MapGet("/updating", (HttpContext context) => updating ? Last(app, context, "Updating Campaign Loom", $$"""
            <p>This usually takes less than a minute, and can take a few on an older computer. Then Campaign Loom opens here by itself. If a window asks for permission, allow it.</p>
            <p>If nothing has happened after five minutes, open Campaign Loom from its icon.</p>
            <script>
                (async () => {
                    for (;;) {
                        await new Promise(r => setTimeout(r, 1000));
                        try { const r = await fetch("/run", { cache: "no-store" }); if (r.ok && await r.text() !== "{{run}}") break; } catch { }
                    }
                    location.replace("/");
                })();
            </script>
            """) : Results.Redirect("/"));
    }

    /// <summary>
    /// The last page before the app stops, which then stops it. Another website can send the browser here, but only the GM's button makes the page available.
    /// </summary>
    private static IResult Last(WebApplication app, HttpContext context, string title, string body)
    {
        context.Response.OnCompleted(() => { app.Lifetime.StopApplication(); return Task.CompletedTask; });
        // The icon is part of the page, because the app may be gone before the browser could ask for it.
        var icon = app.Environment.WebRootFileProvider.GetFileInfo("icon.svg");
        var picture = "";
        if (icon.Exists) { using var reader = new StreamReader(icon.CreateReadStream()); picture = reader.ReadToEnd(); }
        return Results.Content($$"""
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" /><title>{{title}}</title>
            <style>body { margin: 15vh auto; max-width: 480px; padding: 0 20px; background: #101516; color: #e3e9e8; font: 16px/1.5 "Segoe UI", system-ui, sans-serif; } h1 { font-size: 24px; } svg { width: 56px; height: 56px; }</style></head>
            <body>{{picture}}<h1>{{title}}</h1>{{body}}</body>
            </html>
            """, "text/html");
    }
}
