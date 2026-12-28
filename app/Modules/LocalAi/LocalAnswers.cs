using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CampaignLoom.Chat;

namespace CampaignLoom.Modules.LocalAi;

/// <summary>
/// Asks the model the GM chose. A server on this PC keeps no conversation, so all of it goes along each time.
/// </summary>
public sealed class LocalAnswers(LocalAiSetup setup, HttpClient http) : IOtherAi
{
    private const string FormNote = "\n\nHere the whole answer is one JSON object instead: `answer` has what you say to the GM, and `block` has what the block would hold.";

    /// <summary>Goes straight to this PC. A proxy or a redirect would take the question somewhere else.</summary>
    public static HttpClient Direct() => new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    private readonly SemaphoreSlim loading = new(1);

    public bool Chosen => setup.Ready;
    public string Name => LocalAiSetup.Short(setup.Model ?? "Local AI");
    public string Settings => LocalAiPage.Address;

    /// <summary>The models a server has on this PC. Null if it isn't running.</summary>
    public async Task<IReadOnlyList<LocalModel>?> Models(LocalServer server, CancellationToken cancel)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        patience.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var answer = await http.GetAsync(new Uri(setup.Address(server), server.List), patience.Token);
            return answer.IsSuccessStatusCode && JsonNode.Parse(await answer.Content.ReadAsStringAsync(patience.Token)) is { } list ? server.Models(list) : null;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
        // Something else can be at that address.
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException) { return null; }
    }

    public async IAsyncEnumerable<ChatEvent> Send(ChatQuestion q, [EnumeratorCancellation] CancellationToken cancel)
    {
        if (setup is not { Ready: true, Server: { } server, Model: { } name }) { yield return new ChatFailed("No model on this PC is chosen."); yield break; }
        IReadOnlyList<LocalModel>? models = null;
        string? error = null;
        try
        {
            // One at a time, so two questions don't load the model twice.
            await loading.WaitAsync(cancel);
            try
            {
                // Asked every time, so a question only goes to a model that is on this PC now.
                models = await Models(server, cancel);
                if (models?.FirstOrDefault(m => m.Name == name) is { } found) error = await Load(server, found, cancel);
            }
            finally { loading.Release(); }
        }
        catch (OperationCanceledException) { }
        if (cancel.IsCancellationRequested) yield break;
        if (models is null) { yield return new ChatFailed($"{server.Name} isn't running on this PC. {server.Start} Then try again."); yield break; }
        if (models.FirstOrDefault(m => m.Name == name) is not { } model) { yield return new ChatFailed($"{server.Name} doesn't have {name} any more. Choose another model."); yield break; }
        if (error is not null) { yield return new ChatFailed(Plainly(error, server, Name)); yield break; }

        var form = q.Form is null ? null : new FormReader();
        var text = new StringBuilder();
        string? stop = null;
        await foreach (var piece in Pieces(server, model, q, cancel))
        {
            if (piece.Error is not null) { error = piece.Error; break; }
            stop = piece.Stop ?? stop;
            if (piece.Text is not { Length: > 0 } words) continue;
            text.Append(words);
            if (form is not null) words = form.Add(words);
            if (words.Length > 0) yield return new ChatText(words);
        }
        if (cancel.IsCancellationRequested) yield break;
        if (error is not null) { yield return new ChatFailed(Plainly(error, server, Name)); yield break; }
        if (stop == "length") { yield return new ChatFailed("The answer got too long for this model and was cut off. Ask for less at once, or start a new chat."); yield break; }
        if (stop is null || text.Length == 0) { yield return new ChatFailed($"{Name} stopped without an answer. Try again."); yield break; }
        yield return (form is null ? text.ToString().Trim() : form.Answer()) is { } whole ? new ChatDone(whole, By: LocalAiSetup.Short(name)) : new ChatFailed($"{Name}'s answer couldn't be read. Try again.");
    }

    /// <summary>Loads the model first if its server needs that. Returns what went wrong, if something did.</summary>
    private async Task<string?> Load(LocalServer server, LocalModel model, CancellationToken cancel)
    {
        if (server.Load(model) is not { } load) return null;
        using var body = new StringContent(load.Body.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var answer = await http.PostAsync(new Uri(setup.Address(server), load.Address), body, cancel);
            // An older version doesn't know this, and loads the model in its own way when it is asked.
            if (answer.IsSuccessStatusCode || answer.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            return await answer.Content.ReadAsStringAsync(cancel) is { Length: > 0 } why ? why : $"error {(int)answer.StatusCode} while loading {model.Name}.";
        }
        catch (Exception e) when (e is HttpRequestException or IOException) { return e.Message; }
    }

    private async IAsyncEnumerable<LocalPiece> Pieces(LocalServer server, LocalModel model, ChatQuestion q, [EnumeratorCancellation] CancellationToken cancel)
    {
        HttpResponseMessage? response = null;
        string? error = null;
        // Some models can't leave thinking out, and then do as little of it as they can.
        foreach (var think in new[] { false, true })
        {
            var body = server.Question(model.Name, Messages(q, server.Room(model)), q.Form is null ? null : JsonNode.Parse(q.Form), think).ToJsonString();
            var request = new HttpRequestMessage(HttpMethod.Post, new Uri(setup.Address(server), server.Ask)) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            error = null;
            try
            {
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
                if (response.IsSuccessStatusCode) break;
                error = await response.Content.ReadAsStringAsync(cancel);
                if (error.Length == 0) error = $"{server.Name} answered with error {(int)response.StatusCode}.";
            }
            catch (OperationCanceledException) { yield break; }
            catch (Exception e) when (e is HttpRequestException or IOException) { error = e.Message; }
            response?.Dispose();
            if (!error.Contains("think", StringComparison.OrdinalIgnoreCase) && !error.Contains("reasoning", StringComparison.OrdinalIgnoreCase)) break;
        }
        if (error is not null) { yield return new(Error: error); yield break; }
        using (response)
        {
            using var lines = new StreamReader(await response!.Content.ReadAsStreamAsync(CancellationToken.None));
            while (true)
            {
                LocalPiece? piece = null;
                try
                {
                    if (await lines.ReadLineAsync(cancel) is not { } line) yield break;
                    piece = server.Read(line);
                }
                catch (OperationCanceledException) { yield break; }
                catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException) { piece = new(Error: e.Message); }
                if (piece is not null) yield return piece;
                if (piece?.Error is not null) yield break;
            }
        }
    }

    /// <summary>The instructions, as much of the conversation as fits, and the question with its brief. The oldest messages go first.</summary>
    public static JsonArray Messages(ChatQuestion q, int room)
    {
        var instructions = q.Form is null ? q.Instructions : q.Instructions + FormNote;
        var last = q.Brief.Length == 0 ? q.Text : $"<campaign_brief>\n{q.Brief}</campaign_brief>\n\n{q.Text}";
        // A token is about four characters of English. Three leaves room for names and other languages.
        var left = (room - LocalServer.Longest) * 3 - instructions.Length - last.Length;
        var said = q.Before.Reverse().TakeWhile(m => (left -= m.Text.Length) >= 0).Reverse()
            // A conversation starts with the GM.
            .SkipWhile(m => m.Role != "gm");
        return [Message("system", instructions), .. said.Select(m => Message(m.Role == "gm" ? "user" : "assistant", m.Text)), Message("user", last)];
    }

    private static JsonObject Message(string role, string text) => new() { ["role"] = role, ["content"] = text };

    private static string Plainly(string error, LocalServer server, string model)
    {
        try { error = JsonNode.Parse(error)?["error"] is { } e ? e is JsonObject o ? o["message"]?.ToString() ?? error : e.ToString() : error; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return error.Contains("context", StringComparison.OrdinalIgnoreCase) || error.Contains("exceed", StringComparison.OrdinalIgnoreCase)
            ? $"This is more than {model} can read at once. Take something out of the list of what it can see, or start a new chat."
            // What LM Studio says when a card gives up, such as an old one beside the one that is meant to do the work.
            : error.Contains("Compute error", StringComparison.OrdinalIgnoreCase)
            ? $"{server.Name} couldn't run {model} on this PC's graphics cards. If there is more than one, turn off the older one in {server.Name}'s hardware settings, then try again."
            : $"{server.Name} couldn't answer: {error}";
    }
}
