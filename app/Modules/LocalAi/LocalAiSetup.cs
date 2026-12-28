using System.Net;
using System.Text.Json;

namespace CampaignLoom.Modules.LocalAi;

/// <summary>
/// Which model on this PC the GM wants to use, for every campaign, in local-ai.json with the app's own settings. Only addresses on
/// this PC are used, because the app promises that nothing leaves it.
/// </summary>
public sealed class LocalAiSetup
{
    private sealed record Saved(bool Use, string? Server, string? Model, Dictionary<string, string>? Addresses);

    private readonly string file;
    private Saved saved = new(false, null, null, null);

    public LocalAiSetup(string folder)
    {
        file = Path.Combine(Path.GetFullPath(folder), "local-ai.json");
        try { if (File.Exists(file)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? saved; }
        // It is then off, and the file is only replaced when the GM chooses something.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
    }

    public bool Use => saved.Use;
    public LocalServer? Server => LocalServer.All.FirstOrDefault(s => s.Id == saved.Server);
    public string? Model => saved.Model;
    /// <summary>True if it can be asked something.</summary>
    public bool Ready => Use && Server is not null && !string.IsNullOrEmpty(Model);

    public Uri Address(LocalServer server) => (saved.Addresses?.GetValueOrDefault(server.Id) is { } a ? Local(a) : null) ?? server.Usual;

    public void Turn(bool on) => Save(saved with { Use = on });
    public void Choose(LocalServer server, string model) => Save(saved with { Use = true, Server = server.Id, Model = model });

    /// <summary>Uses this address for a server, or the usual one if it is empty. Returns a problem, if there is one.</summary>
    public string? UseAddress(LocalServer server, string? typed)
    {
        var next = new Dictionary<string, string>(saved.Addresses ?? []);
        if (string.IsNullOrWhiteSpace(typed)) next.Remove(server.Id);
        else if (Local(typed) is { } address) next[server.Id] = address.ToString();
        else return $"That isn't an address on this PC. It looks like {server.Usual}";
        Save(saved with { Addresses = next });
        return null;
    }

    /// <summary>The address if it is on this PC, and otherwise null. Only the server and the port are kept.</summary>
    public static Uri? Local(string typed)
    {
        typed = typed.Trim();
        if (!typed.Contains("://")) typed = "http://" + typed;
        if (!Uri.TryCreate(typed, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttp) return null;
        // By number, because Windows tries the other kind of address first for a name, and that takes a moment each time.
        var host = u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : u.Host;
        return IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip) ? new Uri($"http://{host}:{u.Port}/") : null;
    }

    private void Save(Saved next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, overwrite: true);
        saved = next;
    }
}
