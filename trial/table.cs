#:sdk Microsoft.NET.Sdk.Web
#:property PublishAot=false
// The laptop's side of the offline test at campaignloom.net/trial. It is not part of the app.
// Start it with "dotnet run trial/table.cs", and stop it with Ctrl+C. While it runs, any device on the same network can open its page.
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using System.Diagnostics;

const int port = 5299;
var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
var codes = File.ReadAllText(Path.Combine(Folder(), "..", "site", "trial", "qrcode.js"));
var phones = new ConcurrentDictionary<string, DateTime>();
var taps = 0;

app.MapGet("/", (HttpContext c) => Results.Content(Page(c.Connection.RemoteIpAddress is { } from && System.Net.IPAddress.IsLoopback(from) ? Laptop : Phone), "text/html; charset=utf-8"));
app.MapGet("/qrcode.js", () => Results.Content(codes, "text/javascript; charset=utf-8"));
app.MapGet("/addresses", () => Addresses());
app.MapGet("/firewall", () => new { said = Firewall() });
app.MapGet("/state", (HttpContext c) =>
{
    if (c.Connection.RemoteIpAddress is { } from && !System.Net.IPAddress.IsLoopback(from)) phones[from.ToString()] = DateTime.UtcNow;
    return new { taps, now = phones.Values.Count(t => DateTime.UtcNow - t < TimeSpan.FromSeconds(5)), all = phones.Count };
});
app.MapPost("/tap", () => { Interlocked.Increment(ref taps); return Results.NoContent(); });

try { await app.StartAsync(); }
catch (IOException) { Console.WriteLine($"Port {port} is in use. Is this already running?"); return 1; }
Console.WriteLine($"Open http://localhost:{port} on this laptop. It shows a code for the phones to scan.\nIf Windows asks about network access, allow it. Press Ctrl+C to stop.");
await app.WaitForShutdownAsync();
return 0;

static string Folder([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

// Every network this laptop is on. Only a real one has a way out, so those of virtual machines and the like come last and are marked.
static object[] Addresses() => [.. NetworkInterface.GetAllNetworkInterfaces()
    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
    .OrderByDescending(Real).ThenByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
    .SelectMany(n => n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
        .Select(a => new { name = n.Name, real = Real(n), url = $"http://{a.Address}:{port}/" }))];

static bool Real(NetworkInterface n) => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any));

// Reads what Windows Firewall does with this program on the networks in use now. It changes nothing. Null if it can't tell, or isn't Windows.
static string? Firewall()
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
        var start = new ProcessStartInfo("powershell") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) start.ArgumentList.Add(a);
        start.Environment["LOOM_PROGRAM"] = program;
        using var p = Process.Start(start)!;
        var said = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(20000)) { p.Kill(); return null; }
        return said.Result.Trim() switch
        {
            "blocked" => $"Windows Firewall is blocking this program, so no phone can reach it. In Windows Security, open Firewall & network protection, then Allow an app through firewall, and tick Private and Public for {Path.GetFileNameWithoutExtension(program)}.",
            "none" => $"Windows Firewall has no rule for this program on this network, so phones probably can't reach it. In Windows Security, open Firewall & network protection, then Allow an app through firewall. Add this program and tick Private and Public: {program}",
            "all" => "Windows Firewall blocks all incoming connections on this network. In Windows Security, open Firewall & network protection, then the network in use, and untick Blocks all incoming connections.",
            "allowed" => "Windows Firewall allows this program on this network.",
            "off" => "Windows Firewall is off on this network. Another security program may still block phones.",
            _ => null,
        };
    }
    catch (Exception) { return null; }
}

static string Page(string body) => $$"""
    <!DOCTYPE html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Laptop test</title>
    <style>:root{color-scheme:dark}body{margin:auto;max-width:640px;padding:28px 20px;background:#101516;color:#e3e9e8;font:18px/1.5 system-ui,sans-serif}
    button{font:inherit;font-weight:700;min-height:56px;padding:12px 24px;border:0;border-radius:10px;background:#4dd5d5;color:#062324}
    .code{width:min(100%,320px)}.code svg{display:block;width:100%;height:auto}#state{font-size:22px;font-weight:700}</style>{{body}}</html>
    """;

partial class Program
{
    const string Laptop = """
        <h1>Reach this laptop</h1><p>Join the same hotspot with the phones, then scan a code with a phone's camera.</p>
        <p id="state" role="status"></p><p id="firewall"></p><div id="codes"></div><p>If a phone says the connection was aborted, turn off its VPN, also one that is part of the phone plan.</p><p>Joined another network since? Reload this page.</p>
        <script src="/qrcode.js"></script><script>
        const show = async () => { try { const s = await (await fetch('/state')).json();
          state.textContent = `Phones here now: ${s.now}. Phones since the start: ${s.all}. Taps: ${s.taps}.`; } catch { state.textContent = 'The program has stopped.'; } };
        const state = document.getElementById('state');
        fetch('/addresses').then(r => r.json()).then(all => {
          if (!all.length) document.getElementById('codes').textContent = "This laptop isn't on a network yet.";
          for (const a of all) {
            const qr = qrcode(0, 'M'); qr.addData(a.url, 'Byte'); qr.make();
            const title = document.createElement('h2'), box = document.createElement('div');
            title.textContent = `${a.name}: ${a.url}${a.real ? '' : ' (probably not the hotspot)'}`; box.className = 'code'; box.innerHTML = qr.createSvgTag({ cellSize: 6, margin: 24, scalable: true });
            document.getElementById('codes').append(title, box);
          }
        });
        fetch('/firewall').then(r => r.json()).then(f => document.getElementById('firewall').textContent = f.said || '');
        show(); setInterval(show, 1000);
        </script>
        """;
    const string Phone = """
        <h1>You reached the laptop</h1><p id="state" role="status">Connecting…</p><button id="tap">Tap</button>
        <p>The number should go up on every phone and on the laptop. Then choose Yes in part 4 of the offline test.</p><script>
        const state = document.getElementById('state');
        const show = async () => { try { const s = await (await fetch('/state', { cache: 'no-store' })).json(); state.textContent = `Taps: ${s.taps}. Phones here now: ${s.now}.`; }
          catch { state.textContent = "This phone can't reach the laptop any more."; } };
        document.getElementById('tap').onclick = () => fetch('/tap', { method: 'POST' }).then(show, show);
        show(); setInterval(show, 1000);
        </script>
        """;
}
