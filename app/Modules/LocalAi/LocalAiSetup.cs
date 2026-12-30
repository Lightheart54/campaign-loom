using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CampaignLoom.Modules.LocalAi;

/// <summary>
/// Which model on this PC the GM wants to use, for every campaign, in local-ai.json with the app's own settings. Only addresses on
/// this PC are used, because the app promises that nothing leaves it.
/// </summary>
public sealed partial class LocalAiSetup
{
    private sealed record Saved(string? Server, string? Model, Dictionary<string, string>? Addresses, string? Name = null);

    private readonly string file;
    private Saved saved = new(null, null, null);

    public LocalAiSetup(string folder)
    {
        file = Path.Combine(Path.GetFullPath(folder), "local-ai.json");
        try { if (File.Exists(file)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? saved; }
        // No model is chosen then, and the file is only replaced when the GM chooses something.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
    }

    public LocalServer? Server => LocalServer.All.FirstOrDefault(s => s.Id == saved.Server);
    public string? Model => saved.Model;
    /// <summary>What the screens call that model. It was chosen so that no other model on this PC had the same name.</summary>
    public string? Name => saved.Name ?? (saved.Model is { } m ? Sized(m) : null);

    /// <summary>
    /// What to call each of these models. Two that differ only in how they are packed, or in the program that has them, get that too.
    /// </summary>
    public static Dictionary<(string Server, string Model), string> Names(IEnumerable<(LocalServer Server, LocalModel Model)> all)
    {
        var names = new Dictionary<(string, string), string>();
        foreach (var same in all.DistinctBy(x => (x.Server.Id, x.Model.Name)).GroupBy(x => Sized(x.Model.Name), StringComparer.OrdinalIgnoreCase))
        {
            string Packed((LocalServer, LocalModel Model) x) => Packing().Match(x.Model.Name) is { Success: true } m ? m.Value.ToUpperInvariant() : x.Model.Packed ?? "";
            string With(string more) => $"{same.Key} {more}".TrimEnd();
            Func<(LocalServer Server, LocalModel Model), string>[] ways = [_ => same.Key, x => With(Packed(x).Split('_')[0]), x => With(Packed(x)),
                x => $"{same.Key}, {x.Server.Name}", x => $"{With(Packed(x).Split('_')[0])}, {x.Server.Name}", x => $"{With(Packed(x))}, {x.Server.Name}", x => x.Model.Name, x => $"{x.Model.Name}, {x.Server.Name}"];
            var way = ways.First(w => same.Select(w).Distinct(StringComparer.OrdinalIgnoreCase).Count() == same.Count());
            foreach (var x in same) names[(x.Server.Id, x.Model.Name)] = way(x);
        }
        return names;
    }

    /// <summary>With its size, which says most about how good and how fast it is: "Gemma 4 12B" for gemma4:12b or google/gemma-4-12b-it.</summary>
    public static string Sized(string model) =>
        model.Split('/')[^1].Split(['-', '_', ' ', ':', '@']).FirstOrDefault(w => Billions().IsMatch(w)) is { } size ? $"{Short(model)} {size.ToUpperInvariant()}" : Short(model);

    /// <summary>The name without its size and who packed it: "Gemma 4".</summary>
    private static string Short(string model)
    {
        var last = model.TrimEnd('/').Split('/')[^1].Split(':', '@')[0];
        var words = last.Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries).TakeWhile((w, n) => n == 0 || !Size().IsMatch(w)).ToList();
        if (words.Count == 0) return model;
        words[0] = words[0].Equals("gpt", StringComparison.OrdinalIgnoreCase) ? "GPT" : char.ToUpperInvariant(words[0][0]) + Version().Replace(words[0][1..], " $0");
        return string.Join(' ', words);
    }

    [GeneratedRegex(@"^[a-z]?\d+(\.\d+)?b$", RegexOptions.IgnoreCase)]
    private static partial Regex Billions();
    [GeneratedRegex(@"(?<=[-_:@.])(i?q\d\w*|b?f16|\d+bit)$", RegexOptions.IgnoreCase)]
    private static partial Regex Packing();
    [GeneratedRegex(@"^([a-z]?\d+(\.\d+)?b|gguf|it|qat|instruct|latest)$", RegexOptions.IgnoreCase)]
    private static partial Regex Size();
    [GeneratedRegex(@"(?<=[a-z]{2})\d+(\.\d+)*$", RegexOptions.IgnoreCase)]
    private static partial Regex Version();

    /// <summary>True if it can be asked something.</summary>
    public bool Ready => Server is not null && !string.IsNullOrEmpty(Model);

    public Uri Address(LocalServer server) => (saved.Addresses?.GetValueOrDefault(server.Id) is { } a ? Local(a) : null) ?? server.Usual;

    public void Choose(LocalServer server, string model, string? name = null) => Save(saved with { Server = server.Id, Model = model, Name = name });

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
