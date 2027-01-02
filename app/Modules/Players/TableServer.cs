using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using CampaignLoom.Campaigns;

namespace CampaignLoom.Modules.Players;

/// <summary>
/// The players' page on the network at the table, only while the GM has it on. It is a server of its own with four addresses, so nothing else of the
/// app can be reached from a phone. A player needs the key in the address that the GM shows.
/// </summary>
public sealed class TableServer : IAsyncDisposable
{
    private readonly CampaignStore store;
    private readonly int port;
    private readonly Features? features;

    public TableServer(CampaignStore store, int port, Features? features = null)
    {
        (this.store, this.port, this.features) = (store, port, features);
        if (features is not null) features.Changed += Switched;
    }

    /// <summary>Turned off under Features, there is no button left to stop it with.</summary>
    private void Switched() { if (On && !features!.On<PlayersModule>()) _ = Stop(); }

    private sealed record Sent(string Id, string Version, string Title, byte[] Bytes);
    public sealed record Note(string Id, string Text, List<byte[]>? Photos = null);
    private sealed record Pictures(string? Phone, string? Note, List<byte[]>? Photos);
    private sealed record Posted(string? Name, List<Note>? Notes);

    public const int Most = 400_000;
    private readonly object gate = new();
    private readonly SemaphoreSlim switching = new(1);
    private readonly List<Sent> sent = [];
    private readonly HashSet<string> had = [];
    private readonly ConcurrentDictionary<string, (string Name, DateTime Seen)> phones = new();
    private WebApplication? app;

    /// <summary>A copy of the notes on the phones, in case one loses them.</summary>
    public KeptNotes Kept { get; } = new();

    public string? Slug { get; private set; }
    public string? Session { get; private set; }
    public string Key { get; private set; } = "";
    public bool On => app is not null;
    /// <summary>A handout was sent, or a player came, left or sent notes.</summary>
    public event Action? Changed;

    public IReadOnlyList<string> Titles { get { lock (gate) return [.. sent.Select(s => s.Title)]; } }
    public bool Has(string id) { lock (gate) return sent.Any(s => s.Id == id); }

    /// <summary>The phones that asked in the last seconds. One without a name yet is "Someone".</summary>
    public IReadOnlyList<string> Here => [.. phones.Values.Where(p => DateTime.UtcNow - p.Seen < TimeSpan.FromSeconds(10)).Select(p => p.Name.Length > 0 ? p.Name : "Someone").Order()];

    /// <summary>What went wrong, or null.</summary>
    public async Task<string?> Start(string slug, string session)
    {
        await switching.WaitAsync();
        try
        {
            if (app is not null) await Close();
            if (slug != Slug) lock (gate) { sent.Clear(); had.Clear(); Kept.Clear(); Key = ""; }
            (Slug, Session) = (slug, session);
            if (Key.Length == 0) Key = RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 10);
            var made = Build();
            try { await made.StartAsync(); }
            catch (Exception e) when (e is IOException or SocketException)
            {
                await made.DisposeAsync();
                return $"Another program uses port {port}, so phones can't connect. Showing codes still works.";
            }
            app = made;
            return null;
        }
        finally { switching.Release(); Changed?.Invoke(); }
    }

    public async Task Stop()
    {
        await switching.WaitAsync();
        try { await Close(); } finally { switching.Release(); Changed?.Invoke(); }
    }

    private async Task Close()
    {
        if (app is not { } old) return;
        app = null;
        phones.Clear();
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await old.StopAsync(soon.Token);
        await old.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (features is not null) features.Changed -= Switched;
        await Stop();
    }

    /// <summary>Puts a handout on every phone that is connected, now or later. It takes the place of an older version.</summary>
    public void Send(string id, string title, byte[] bytes)
    {
        var version = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        lock (gate) { sent.RemoveAll(s => s.Id == id); sent.Add(new(id, version, title, bytes)); }
        Changed?.Invoke();
    }

    private WebApplication Build()
    {
        // It takes nothing from the app's own settings, such as its address.
        var b = WebApplication.CreateEmptyBuilder(new());
        b.WebHost.UseKestrelCore().ConfigureKestrel(o => { o.ListenAnyIP(port); o.Limits.MaxRequestBodySize = 20_000_000; o.AddServerHeader = false; });
        b.Services.AddRoutingCore();
        var made = b.Build();
        made.Use(async (context, next) =>
        {
            // Phones use the number. A name could be another site's, sent here to read along.
            if (!IPAddress.TryParse(context.Request.Host.Host.Trim('[', ']'), out _) && context.Request.Host.Host != "localhost") { context.Response.StatusCode = 403; return; }
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            await next();
        });
        made.UseRouting();
        made.MapGet("/", c => File(c, "index.html"));
        made.MapGet("/live", async c =>
        {
            if (!Allowed(c)) return;
            var name = Uri.UnescapeDataString(c.Request.Headers["X-Name"].ToString()).Trim();
            var from = c.Connection.RemoteIpAddress?.ToString() ?? "";
            var known = phones.TryGetValue(from, out var before) && DateTime.UtcNow - before.Seen < TimeSpan.FromSeconds(10) && before.Name == name;
            if (phones.Count < 100 || phones.ContainsKey(from)) phones[from] = (name.Length > 60 ? name[..60] : name, DateTime.UtcNow);
            if (!known) Changed?.Invoke();
            string[] versions;
            lock (gate) versions = [.. sent.Select(s => s.Version)];
            var phone = c.Request.Headers["X-Phone"].ToString();
            Kept.Seen(phone);
            await c.Response.WriteAsJsonAsync(new { handouts = versions, kept = Kept.Offers(phone) });
        });
        made.MapPost("/keep", async c =>
        {
            if (!Allowed(c)) return;
            KeptNotes.Phone? phone;
            try { phone = await c.Request.ReadFromJsonAsync<KeptNotes.Phone>(); } catch (System.Text.Json.JsonException) { phone = null; }
            if (Kept.Keep(phone) is not { } missing) { c.Response.StatusCode = 400; return; }
            await c.Response.WriteAsJsonAsync(missing);
        });
        made.MapPost("/keep/photos", async c =>
        {
            if (!Allowed(c)) return;
            Pictures? p;
            try { p = await c.Request.ReadFromJsonAsync<Pictures>(); } catch (System.Text.Json.JsonException) { p = null; }
            c.Response.StatusCode = p is { Phone: { } phone, Note: { } note, Photos: { } photos } && photos.All(x => x is not null) && Kept.KeepPhotos(phone, note, photos) ? 204 : 400;
        });
        // A POST, because the phone that asks takes the place of the one that is gone.
        made.MapPost("/kept/{phone}", async c =>
        {
            if (!Allowed(c)) return;
            if (Kept.Give((string)c.Request.RouteValues["phone"]!) is not { } back) { c.Response.StatusCode = 404; return; }
            await c.Response.WriteAsJsonAsync(back);
        });
        made.MapGet("/handouts/{version}", async c =>
        {
            if (!Allowed(c)) return;
            byte[]? bytes;
            lock (gate) bytes = sent.FirstOrDefault(s => s.Version == (string?)c.Request.RouteValues["version"])?.Bytes;
            if (bytes is null) { c.Response.StatusCode = 404; return; }
            c.Response.ContentType = "application/octet-stream";
            await c.Response.Body.WriteAsync(bytes);
        });
        made.MapPost("/notes", async c =>
        {
            if (!Allowed(c)) return;
            Posted? posted;
            try { posted = await c.Request.ReadFromJsonAsync<Posted>(); } catch (System.Text.Json.JsonException) { posted = null; }
            if (posted?.Notes is not { Count: > 0 } notes || posted.Name is not { Length: > 0 and <= 60 } name || notes.Any(n => n is not { Id: not null, Text.Length: < 100_000 } || n.Photos is { Count: > 20 })) { c.Response.StatusCode = 400; return; }
            try { Take(name, notes); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { c.Response.StatusCode = 503; return; }
            Changed?.Invoke();
            c.Response.StatusCode = 204;
        });
        made.MapGet("/{file}", c => File(c, (string)c.Request.RouteValues["file"]!));
        return made;
    }

    // A phone that didn't hear the answer sends its notes again. A note that was changed counts as new.
    private void Take(string name, List<Note> notes)
    {
        lock (had)
        {
            var fresh = notes.Where(n => !had.Contains($"{n.Id} {n.Text}")).ToList();
            if (fresh.Count > 0 && !PlayerNotes.Add(store, Slug!, Session!, name, fresh.Select(n => (n.Text, (IReadOnlyList<byte[]>)(n.Photos ?? []))))) throw new IOException("The session is gone.");
            foreach (var n in fresh) had.Add($"{n.Id} {n.Text}");
        }
    }

    // Another site can't send this header without asking first, and this server never says yes.
    private bool Allowed(HttpContext c)
    {
        if (CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(c.Request.Headers["X-Table"].ToString()), System.Text.Encoding.UTF8.GetBytes(Key))) return true;
        c.Response.StatusCode = 403;
        return false;
    }

    private static async Task File(HttpContext c, string name)
    {
        await using var file = typeof(TableServer).Assembly.GetManifestResourceStream($"play/{name}");
        if (file is null) { c.Response.StatusCode = 404; return; }
        c.Response.ContentType = Path.GetExtension(name) switch { ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8", ".png" => "image/png", ".webmanifest" => "application/manifest+json", _ => "text/plain; charset=utf-8" };
        // Otherwise a phone can go on showing the page of an older version.
        c.Response.Headers.CacheControl = "no-cache";
        await file.CopyToAsync(c.Response.Body);
    }

    /// <summary>The address on every network this computer is on. Those of virtual machines and the like have no way out, and come last.</summary>
    public IReadOnlyList<(string Network, string Url, bool Real)> Addresses() => [.. NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .OrderByDescending(Real).ThenByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => (n.Name, $"http://{a.Address}:{port}/#t={Key}", Real(n))))];

    private static bool Real(NetworkInterface n) => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

    /// <summary>Reads whether Windows Firewall lets phones reach this program on the networks in use now. It changes nothing. Null if all is well, or it can't tell.</summary>
    public static async Task<string?> Firewall()
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } program) return null;
        const string script = """
            $f = New-Object -ComObject HNetCfg.FwPolicy2; $now = $f.CurrentProfileTypes
            if (-not (1, 2, 4 | Where-Object { ($now -band $_) -and $f.FirewallEnabled($_) })) { 'off'; exit }
            if (1, 2, 4 | Where-Object { ($now -band $_) -and $f.BlockAllInboundTraffic($_) }) { 'all'; exit }
            $r = @($f.Rules | Where-Object { $_.Direction -eq 1 -and $_.Enabled -and $_.ApplicationName -eq $env:LOOM_PROGRAM -and $_.Protocol -in 6, 256 })
            if ($r | Where-Object { $_.Action -eq 0 -and ($_.Profiles -band $now) }) { 'blocked' }
            elseif ($r | Where-Object { $_.Action -eq 1 -and ($_.Profiles -band $now) }) { 'allowed' }
            else { 'none' }
            """;
        try
        {
            var start = new ProcessStartInfo("powershell") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) start.ArgumentList.Add(a);
            start.Environment["LOOM_PROGRAM"] = program;
            using var p = Process.Start(start)!;
            using var late = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string said;
            try { said = (await p.StandardOutput.ReadToEndAsync(late.Token)).Trim(); } catch (OperationCanceledException) { p.Kill(); return null; }
            return said switch
            {
                "blocked" => "Windows Firewall is blocking Campaign Loom on this network, so no phone can reach it. In Windows Security, open Firewall & network protection, then Allow an app through firewall, and tick Private and Public for Campaign Loom.",
                "none" => $"Windows Firewall has no rule for Campaign Loom on this network yet. If Windows asks, allow it. If phones can't connect, open Windows Security, Firewall & network protection, Allow an app through firewall, and add this program with Private and Public ticked: {program}",
                "all" => "Windows Firewall blocks all incoming connections on this network. In Windows Security, open Firewall & network protection, then the network in use, and untick Blocks all incoming connections.",
                _ => null,
            };
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }
}
