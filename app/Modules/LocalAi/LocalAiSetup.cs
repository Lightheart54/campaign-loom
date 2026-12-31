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
    /// <summary>A model the GM picked for the chats, with what tells it apart from another like it.</summary>
    private sealed record Own(string Server, string Model, string? Packed = null, long? Size = null);
    private sealed record Saved(string? Server, string? Model, Dictionary<string, string>? Addresses, IReadOnlyList<Own>? Mine = null);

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
    /// <summary>What the screens call that model. No other one the GM picked has the same name.</summary>
    public string? Name => Server is { } s && saved.Model is { } m ? Names(Mine).GetValueOrDefault((s.Id, m)) ?? Sized(m) : null;

    /// <summary>In a file from before the GM could pick several, that is the one that answered.</summary>
    private IReadOnlyList<Own> Owned => saved.Mine ?? (saved is { Server: { } s, Model: { } m } ? [new(s, m)] : []);
    /// <summary>The models the GM picked for the chats. They stay, also while their program isn't running.</summary>
    public IReadOnlyList<(LocalServer Server, LocalModel Model)> Mine =>
        [.. Owned.SelectMany(o => LocalServer.All.Where(s => s.Id == o.Server).Select(s => (s, new LocalModel(o.Model, Packed: o.Packed, Size: o.Size))))];
    public bool Has(LocalServer server, string model) => Owned.Any(o => o.Server == server.Id && o.Model == model);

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

    /// <summary>Answers with this one from now on.</summary>
    public void Choose(LocalServer server, string model) =>
        Save(saved with { Server = server.Id, Model = model, Mine = Has(server, model) ? Owned : [.. Owned, new(server.Id, model)] });

    /// <summary>Offers this one in the chats. The first one answers right away.</summary>
    public void Add(LocalServer server, LocalModel model)
    {
        if (Has(server, model.Name)) return;
        var next = saved with { Mine = [.. Owned, new(server.Id, model.Name, model.Packed, model.Size)] };
        Save(Ready ? next : next with { Server = server.Id, Model = model.Name });
    }

    /// <summary>Takes one out. If it was the one that answers, the first that is left does.</summary>
    public void Remove(LocalServer server, string model)
    {
        var left = Owned.Where(o => o.Server != server.Id || o.Model != model).ToList();
        var next = saved with { Mine = left };
        Save(saved.Server == server.Id && saved.Model == model ? next with { Server = left.FirstOrDefault()?.Server, Model = left.FirstOrDefault()?.Model } : next);
    }

    /// <summary>Keeps what a server says about the ones the GM picked, because their names can need it.</summary>
    public void Learn(LocalServer server, IReadOnlyList<LocalModel> found)
    {
        var next = Owned.Select(o => o.Server == server.Id && found.FirstOrDefault(m => m.Name == o.Model) is { } m ? o with { Packed = m.Packed, Size = m.Size } : o).ToList();
        if (!next.SequenceEqual(Owned)) Save(saved with { Mine = next });
    }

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
