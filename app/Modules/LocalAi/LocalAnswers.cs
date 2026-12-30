using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CampaignLoom.Chat;

namespace CampaignLoom.Modules.LocalAi;

/// <summary>
/// Asks the model the GM chose. A server on this PC keeps no conversation, so all of it goes along each time.
/// </summary>
public sealed class LocalAnswers(LocalAiSetup setup, HttpClient http) : IAi
{
    // One request for both gave replies that broke off, and ideas that were only in the reply.
    private const string Later = "\n\nHere you write your reply first, without the block. You are asked for the block after it.";
    private const string OnlyBlock = "\n\nHere you write only the block, as one JSON object: `propose` has what the ```propose block would hold. Nobody reads anything else.";
    private const string Wordless = "Here is my suggestion.";
    private const string Fence = "```propose";
    private const string Now = "Now write the block that belongs to your last reply, as one JSON object: `propose` has what the ```propose block would hold. ";

    /// <summary>How to ask for the block after a reply. Each wording was tried on the steps it is for, and did worse on the others.</summary>
    private static string NowBlock(string step) => Now + step switch
    {
        // Most messages here are only talk. Without the first two sentences, known facts came back as ideas.
        "ideate" => "First look at what the GM asked for. If they asked what is known, `propose` is empty. If they asked for something new, or your reply suggests something that isn't "
            + "in the campaign brief, put in each suggestion on its own, in the words of your reply. Add nothing that your reply doesn't say.",
        // These hold what the GM said, and not what the reply offers. Stricter wordings also left out what the GM had asked for.
        "debrief" => "First look at the GM's last message. If it tells you that something happened, or that somebody said or promised something, put that in, in the GM's words, even if your reply asks more about it. "
            + "If it is only a question or a thought about what may come, `propose` is empty. Never put in what is undecided, or what only the brief says.",
        "interview" => "Put in the whole direction as it is now, with only what the GM told you. Leave empty what they told you nothing about. "
            + "`undecided` has only what the GM said is open, and never a question that you asked. Only if the GM's last message says nothing about the next session, `propose` is null.",
        _ => "Put in everything new that your reply offers, each on its own, and nothing that it doesn't offer. If it only answers a question or repeats what is known, there is nothing to put in.",
    };


    /// <summary>Goes straight to this PC. A proxy or a redirect would take the question somewhere else.</summary>
    public static HttpClient Direct() => new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>One answer at a time. Two models at once may not fit on the graphics card, and two questions could load the same one twice.</summary>
    private readonly SemaphoreSlim turn = new(1);
    /// <summary>The models each server had when it was last asked.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<LocalModel>> known = [];

    public bool Chosen => setup.Ready;
    public string Name => setup.Name ?? "Local AI";
    public string Source => setup.Server?.Name ?? Title;
    public string Settings => LocalAiPage.Address;
    public string Id => "local-ai";
    public string Title => "On this PC";
    public bool Offered => true;
    public string? Model => setup is { Server: { } s, Model: { } m } ? Key(s, m) : null;

    public static string Key(LocalServer server, string model) => $"{server.Id}/{model}";

    public async Task<AiOffer> Offer(CancellationToken cancel)
    {
        var found = await Task.WhenAll(LocalServer.All.Select(async s => (Server: s, Models: await Models(s, cancel))));
        var names = Names;
        var models = found.SelectMany(f => (f.Models ?? []).Select(m => new AiModel(Key(f.Server, m.Name), names[(f.Server.Id, m.Name)], About(f.Server, m)))).ToList();
        // Another one like it was added since the GM chose, so now it needs a longer name. A shorter one can come from a server that is off.
        if (Model is { } now && models.FirstOrDefault(m => m.Id == now) is { } mine && mine.Name.Length > Name.Length)
            try { Use(now); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(models, found.All(f => f.Models is null) ? $"{string.Join(" and ", LocalServer.All.Select(s => s.Name))} aren't answering on this PC. The settings say how to start them."
            : models.Count == 0 ? "There are no models on this PC yet." : null);
    }

    public void Use(string model)
    {
        var at = model.IndexOf('/');
        var (server, name) = (LocalServer.All.First(s => s.Id == model[..at]), model[(at + 1)..]);
        setup.Choose(server, name, Names.GetValueOrDefault((server.Id, name)));
    }

    /// <summary>What to call the models that are on this PC.</summary>
    public Dictionary<(string Server, string Model), string> Names => LocalAiSetup.Names(LocalServer.All.SelectMany(s => known.GetValueOrDefault(s.Id, []).Select(m => (s, m))));

    /// <summary>What helps to choose between them.</summary>
    public static string About(LocalServer server, LocalModel m) => string.Join(", ", new[] { server.Name, m.Packed, m.Size is { } size ? $"{size / 1e9:0.#} GB" : null }.Where(x => !string.IsNullOrEmpty(x)));

    /// <summary>The models a server has on this PC. Null if it isn't running.</summary>
    public async Task<IReadOnlyList<LocalModel>?> Models(LocalServer server, CancellationToken cancel)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        patience.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var answer = await http.GetAsync(new Uri(setup.Address(server), server.List), patience.Token);
            return answer.IsSuccessStatusCode && JsonNode.Parse(await answer.Content.ReadAsStringAsync(patience.Token)) is { } list ? known[server.Id] = server.Models(list) : null;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
        // Something else can be at that address.
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException) { return null; }
    }

    public async IAsyncEnumerable<ChatEvent> Send(ChatQuestion q, [EnumeratorCancellation] CancellationToken cancel)
    {
        if (setup is not { Ready: true, Server: { } server, Model: { } name }) { yield return new ChatFailed("No model on this PC is chosen."); yield break; }
        // Few local models can, and the two servers want pictures in different ways.
        if (q.Pictures.Count > 0) { yield return new ChatFailed("Reading pictures doesn't work with a model on this PC yet. Choose Claude or a model at OpenRouter for this."); yield break; }
        var by = Name;
        try { await turn.WaitAsync(cancel); }
        catch (OperationCanceledException) { yield break; }
        try { await foreach (var e in Send(q, server, name, by, cancel)) yield return e; }
        finally { turn.Release(); }
    }

    private async IAsyncEnumerable<ChatEvent> Send(ChatQuestion q, LocalServer server, string name, string by, [EnumeratorCancellation] CancellationToken cancel)
    {
        IReadOnlyList<LocalModel>? models = null;
        string? error = null;
        try
        {
            // Asked every time, so a question only goes to a model that is on this PC now.
            models = await Models(server, cancel);
            if (models?.FirstOrDefault(m => m.Name == name) is { } found) error = await Load(server, found, cancel);
        }
        catch (OperationCanceledException) { }
        if (cancel.IsCancellationRequested) yield break;
        if (models is null) { yield return new ChatFailed($"{server.Name} isn't answering on this PC. {server.Start} Then try again."); yield break; }
        if (models.FirstOrDefault(m => m.Name == name) is not { } model) { yield return new ChatFailed($"{server.Name} doesn't have {name} any more. Choose another model."); yield break; }
        if (error is not null) { yield return new ChatFailed(Plainly(error, server, by)); yield break; }

        var form = q.Form is null ? null : JsonNode.Parse(q.Form);
        var messages = Messages(q, server.Room(model));
        if (form is not null && q.OnlyBlock)
        {
            var (block, problem) = await Whole(server, model, messages, form, by, cancel);
            if (cancel.IsCancellationRequested) yield break;
            yield return block is null ? new ChatFailed(problem!) : new ChatDone(Fenced("", block), By: by);
            yield break;
        }

        var text = new StringBuilder();
        string? stop = null;
        await foreach (var piece in Pieces(server, model, messages, null, cancel))
        {
            if (piece.Error is not null) { error = piece.Error; break; }
            stop = piece.Stop ?? stop;
            if (piece.Text is not { Length: > 0 } words) continue;
            text.Append(words);
            yield return new ChatText(words);
            // The instructions show the block, so a model can write it here all the same. It is often wrong then, so don't wait for it.
            if (form is not null && text.ToString().Contains(Fence, StringComparison.Ordinal)) { stop = "stop"; break; }
        }
        if (cancel.IsCancellationRequested) yield break;
        if (Wrong(server, error, stop, text.Length, by) is { } wrong) { yield return new ChatFailed(wrong); yield break; }
        var reply = (form is null ? text.ToString() : text.ToString().Split(Fence)[0]).Trim();
        // Asked to write something down, a model can do only that. The GM still needs to see that it answered.
        var wordless = reply.Length == 0;
        if (wordless) reply = Wordless;
        if (form is not null)
        {
            messages.Add(Conversation.Message("assistant", reply));
            messages.Add(Conversation.Message("user", NowBlock(q.Step)));
            // The GM has read the reply by now, so it stays, whatever comes of this.
            var (block, _) = await Whole(server, model, messages, form, by, cancel);
            if (cancel.IsCancellationRequested) yield break;
            if (wordless && block is null or JsonArray { Count: 0 }) { yield return new ChatFailed($"{by} stopped without an answer. Try again."); yield break; }
            if (block is not null) reply = Fenced(reply, block);
        }
        yield return new ChatDone(reply, By: by);
    }

    /// <summary>What a step reads from any AI. This way of writing JSON never leaves a ` in it, which could end the block too early.</summary>
    private static string Fenced(string reply, JsonNode block) => $"{reply}\n\n{Fence}\n{block.ToJsonString()}\n```".TrimStart();

    /// <summary>What a model puts in the block, or what went wrong.</summary>
    private async Task<(JsonNode? Block, string? Problem)> Whole(LocalServer server, LocalModel model, JsonArray messages, JsonNode form, string by, CancellationToken cancel)
    {
        var text = new StringBuilder();
        string? stop = null, error = null;
        await foreach (var piece in Pieces(server, model, messages, form, cancel))
        {
            (error, stop) = (piece.Error ?? error, piece.Stop ?? stop);
            text.Append(piece.Text);
        }
        if (Wrong(server, error, stop, text.Length, by) is { } wrong) return (null, wrong);
        try { if (JsonNode.Parse(text.ToString()) is JsonObject answer && answer.TryGetPropertyValue("propose", out var block)) return (block?.DeepClone(), $"{by} had nothing to say to this."); }
        catch (JsonException) { }
        return (null, $"{by}'s answer couldn't be read. Try again.");
    }

    private static string? Wrong(LocalServer server, string? error, string? stop, int length, string by) =>
        error is not null ? Plainly(error, server, by)
        : stop == "length" ? "The answer got too long for this model and was cut off. Ask for less at once, or start a new chat."
        : stop is null || length == 0 ? $"{by} stopped without an answer. Try again." : null;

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

    private async IAsyncEnumerable<LocalPiece> Pieces(LocalServer server, LocalModel model, JsonArray messages, JsonNode? form, [EnumeratorCancellation] CancellationToken cancel)
    {
        HttpResponseMessage? response = null;
        string? error = null;
        // Some models can't leave thinking out, and then do as little of it as they can.
        foreach (var think in new[] { false, true })
        {
            var body = server.Question(model.Name, (JsonArray)messages.DeepClone(), form?.DeepClone(), think).ToJsonString();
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

    /// <summary>The whole conversation. The block comes after the reply, so both have to fit.</summary>
    public static JsonArray Messages(ChatQuestion q, int room) =>
        Conversation.Messages(q, q.Instructions + (q.Form is null ? "" : q.OnlyBlock ? OnlyBlock : Later), room - 2 * LocalServer.Longest);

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
