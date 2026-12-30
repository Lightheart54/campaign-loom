using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace CampaignLoom.Modules.OpenRouter;

/// <summary>A model at OpenRouter. Context is how much it can read and write at once, in tokens. The prices are in dollars for a million tokens, and null if they change.</summary>
public sealed record RouterModel(string Id, string Name, int? Context = null, decimal? Read = null, decimal? Write = null)
{
    /// <summary>What a million tokens cost to read, and to write.</summary>
    [JsonIgnore] public string? Price => this switch
    {
        { Read: 0, Write: 0 } => "free",
        { Read: { } r, Write: { } w } => $"{Dollars(r)} / {Dollars(w)}",
        _ => null,
    };
    public static string Dollars(decimal amount) => "$" + amount.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The company that made it: "Anthropic" for "Anthropic: Claude Opus 5.6".</summary>
    [JsonIgnore] public string Maker => Name.IndexOf(": ", StringComparison.Ordinal) is > 0 and var i ? Name[..i] : "Other";

    /// <summary>What the screens call it: "Claude Opus 5.6" for "Anthropic: Claude Opus 5.6".</summary>
    public string Short => Name[(Name.IndexOf(": ", StringComparison.Ordinal) is >= 0 and var i ? i + 2 : 0)..].Trim() is { Length: > 0 } s ? s : Id;
}

/// <summary>What was spent with the key so far, and how much more it may spend, in dollars. Left is null if the key has no limit.</summary>
public sealed record RouterSpending(decimal Used, decimal? Left);

/// <summary>
/// The GM's OpenRouter key, and the model they chose, for every campaign. The key is kept encrypted in one file with the app's own
/// settings. It is sent to OpenRouter and nowhere else, and is never shown, logged or put in an error.
/// </summary>
public sealed class OpenRouterAccount
{
    private sealed record Saved(RouterModel? Model, IReadOnlyList<RouterModel>? Mine = null);

    private static readonly Uri Home = new("https://openrouter.ai/");
    private const string Offline = "OpenRouter couldn't be reached. Check your connection.";

    private readonly HttpClient http;
    // Changing this would make every saved key unreadable.
    private readonly IDataProtector protector;
    private readonly string file, keyFile;
    private Saved saved = new(null);
    private string? key, verifier;

    public OpenRouterAccount(HttpClient http, IDataProtectionProvider protection, string folder)
    {
        (this.http, protector) = (http, protection.CreateProtector("CampaignLoom.OpenRouter.Key"));
        (file, keyFile) = (Path.Combine(Path.GetFullPath(folder), "openrouter.json"), Path.Combine(Path.GetFullPath(folder), "openrouter-key"));
        try { if (File.Exists(file)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? saved; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        try { if (File.Exists(keyFile)) key = protector.Unprotect(File.ReadAllText(keyFile)); }
        // Copied from another PC or damaged, so it can't be used. The GM connects again.
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Doesn't follow a redirect, so a question and the key only go to OpenRouter.</summary>
    public static HttpClient Direct() => new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    public RouterModel? Model => saved.Model;
    /// <summary>The models the GM wants to choose from in a chat, without a search. An older file only has the one that answers.</summary>
    public IReadOnlyList<RouterModel> Mine => saved.Mine ?? (Model is { } m ? [m] : []);
    public bool Connected => key is not null;
    /// <summary>True if it can be asked something.</summary>
    public bool Ready => Connected && Model is not null;

    /// <summary>The page at OpenRouter for this key, where the GM can limit what it may spend. It is named by a fingerprint, not by the key.</summary>
    public string KeyPage => key is null ? "https://openrouter.ai/keys" : $"https://openrouter.ai/keys/{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))}";

    public void Choose(RouterModel model) => Save(new(model, With(model)));
    /// <summary>Adds a model to the GM's own. The first one answers right away.</summary>
    public void Add(RouterModel model) => Save(new(Model ?? model, With(model)));
    /// <summary>Takes a model out. If it was the one that answers, the first that is left does.</summary>
    public void Remove(RouterModel model)
    {
        var left = Mine.Where(m => m.Id != model.Id).ToList();
        Save(new(Model?.Id == model.Id ? left.FirstOrDefault() : Model, left));
    }
    // The same place in the list, but with what it costs now.
    private List<RouterModel> With(RouterModel model) => Mine.Any(m => m.Id == model.Id) ? [.. Mine.Select(m => m.Id == model.Id ? model : m)] : [.. Mine, model];


    /// <summary>
    /// OpenRouter's page where the GM allows the app to use their account. It sends them back to the address with a code. The code
    /// is worth nothing without the secret that stays here, and one that belongs to another secret isn't accepted.
    /// </summary>
    public string SignInPage(string back)
    {
        verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return $"https://openrouter.ai/auth?callback_url={Uri.EscapeDataString(back)}&code_challenge={challenge}&code_challenge_method=S256&key_label={Uri.EscapeDataString("Campaign Loom")}";
    }

    /// <summary>Gets the key for the code that the GM came back with. Returns a problem, or null once they are connected.</summary>
    public async Task<string?> Finish(string code, CancellationToken cancel)
    {
        // A code works once, and only for a sign-in that was started here.
        if (Interlocked.Exchange(ref verifier, null) is not { } secret) return "This sign-in has ended. Connect again.";
        var (answer, status, problem) = await Ask(HttpMethod.Post, "api/v1/auth/keys", null, new JsonObject { ["code"] = code, ["code_verifier"] = secret, ["code_challenge_method"] = "S256" }, cancel);
        if (problem is not null) return problem;
        if (Text(answer, "key") is not { Length: > 0 } made) return $"OpenRouter didn't accept the sign-in ({(int)status}). Connect again.";
        return Keep(made);
    }

    /// <summary>Uses a key that the GM made themselves, once OpenRouter has accepted it. Returns a problem, if there is one.</summary>
    public async Task<string?> UseKey(string typed, CancellationToken cancel)
    {
        typed = typed.Trim();
        // Anything else can't be sent as a key.
        if (typed.Length == 0 || typed.Any(c => c is <= ' ' or > '~')) return "That doesn't look like a key from OpenRouter.";
        var (_, status, problem) = await Ask(HttpMethod.Get, "api/v1/key", typed, null, cancel);
        return problem ?? (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? "OpenRouter doesn't accept this key."
            : status != HttpStatusCode.OK ? $"OpenRouter couldn't check the key ({(int)status}). Try again in a moment." : Keep(typed));
    }

    /// <summary>Removes the key from this PC. It still works until the GM deletes it at OpenRouter.</summary>
    public void Disconnect()
    {
        File.Delete(keyFile);
        key = null;
    }

    /// <summary>Null if OpenRouter didn't say.</summary>
    public async Task<RouterSpending?> Spending(CancellationToken cancel)
    {
        if (key is null) return null;
        var (answer, _, _) = await Ask(HttpMethod.Get, "api/v1/key", key, null, cancel);
        return answer?["data"] is JsonObject d && Number(d["usage"]) is { } used ? new(used, Number(d["limit_remaining"])) : null;
    }

    /// <summary>The models that can hold a chat, as far as the GM's settings at OpenRouter allow them. The newest come first.</summary>
    public async Task<(IReadOnlyList<RouterModel>? Models, string? Problem)> Models(CancellationToken cancel)
    {
        if (key is null) return (null, "Connect OpenRouter first.");
        var (answer, status, problem) = await Ask(HttpMethod.Get, "api/v1/models/user", key, null, cancel);
        if (problem is not null) return (null, problem);
        if (status == HttpStatusCode.Unauthorized) return (null, "OpenRouter doesn't accept the key any more. Connect again.");
        // Not every key may ask for its own list. Then this one has all of them.
        if (status != HttpStatusCode.OK) (answer, status, problem) = await Ask(HttpMethod.Get, "api/v1/models", key, null, cancel);
        if (answer?["data"] is not JsonArray list) return (null, problem ?? $"OpenRouter couldn't list its models ({(int)status}). Try again in a moment.");
        return (list.OfType<JsonObject>().Where(Writes).OrderByDescending(m => Number(m["created"]) ?? 0).Select(Read).OfType<RouterModel>().ToList(), null);
    }

    /// <summary>Sends a question. Whoever asks reads the answer as it comes.</summary>
    public Task<HttpResponseMessage> Send(JsonObject question, CancellationToken cancel) =>
        http.SendAsync(Request(HttpMethod.Post, "api/v1/chat/completions", key, question), HttpCompletionOption.ResponseHeadersRead, cancel);

    /// <summary>A message from OpenRouter, without the key if it should ever be in there.</summary>
    public string Clean(string message) => key is null ? message : message.Replace(key, "…");

    /// <summary>True if it reads and writes text. One that also makes sound or pictures is for that, and can refuse to only write.</summary>
    private static bool Writes(JsonObject m) => Kinds(m, "output_modalities") is null or ["text"] && Kinds(m, "input_modalities") is var reads && (reads is null || reads.Contains("text"));
    private static List<string>? Kinds(JsonObject m, string way) => (m["architecture"]?[way] as JsonArray)?.Select(k => k?.ToString() ?? "").ToList();

    private static RouterModel? Read(JsonObject m)
    {
        if (Text(m, "id") is not { Length: > 0 } id) return null;
        // For one token, as text. Less than nothing means that it depends.
        decimal? Price(string what) => Number(m["pricing"]?[what]) is >= 0 and var p ? p * 1_000_000 : null;
        return new(id, Text(m, "name") ?? id, (int?)Number(m["context_length"]), Price("prompt"), Price("completion"));
    }

    private static string? Text(JsonNode? node, string name) => node is JsonObject o && o[name] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    private static decimal? Number(JsonNode? node) => node is JsonValue && decimal.TryParse(node.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static HttpRequestMessage Request(HttpMethod method, string path, string? key, JsonObject? body)
    {
        // Nothing names the app here. OpenRouter would list it in public, with how much it is used.
        var ask = new HttpRequestMessage(method, new Uri(Home, path)) { Content = body is null ? null : JsonContent.Create(body) };
        if (key is not null) ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return ask;
    }

    private async Task<(JsonNode? Answer, HttpStatusCode Status, string? Problem)> Ask(HttpMethod method, string path, string? key, JsonObject? body, CancellationToken cancel)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var ask = Request(method, path, key, body);
            using var reply = await http.SendAsync(ask, patience.Token);
            var text = await reply.Content.ReadAsStringAsync(patience.Token);
            try { return (JsonNode.Parse(text), reply.StatusCode, null); }
            catch (JsonException) { return (null, reply.StatusCode, null); }
        }
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !cancel.IsCancellationRequested) { return (null, default, Offline); }
    }

    private string? Keep(string made)
    {
        try { Write(keyFile, protector.Protect(made)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"The key wasn't saved: {e.Message}"; }
        key = made;
        return null;
    }

    private void Save(Saved next)
    {
        Write(file, JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        saved = next;
    }

    private static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", text);
        File.Move(file + ".tmp", file, overwrite: true);
    }
}
