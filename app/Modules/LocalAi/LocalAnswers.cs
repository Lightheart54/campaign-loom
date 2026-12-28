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
        // These hold what the GM said, and not what the reply offers. Without the first part, a question alone brought suggestions too.
        "debrief" => "First look at the GM's last message. If they only asked or wondered about something, `propose` is empty. If they told you that something happened, put in what happened, "
            + "in their words. Leave out what is on the debrief list or in the campaign brief already. Leave out what the GM says is undecided, and your own guesses.",
        "interview" => "First look at the GM's last message. If they only answered your question or asked you one, `propose` is null. If they asked you to write the direction down or to change it, "
            + "put in the whole direction, with only what the GM told you. `undecided` has only what the GM said is open, and never a question that you asked.",
        _ => "Put in everything new that your reply offers, each on its own, and nothing that it doesn't offer. If it only answers a question or repeats what is known, there is nothing to put in.",
    };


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

        var by = LocalAiSetup.Short(name);
        var form = q.Form is null ? null : JsonNode.Parse(q.Form);
        var messages = Messages(q, server.Room(model));
        if (form is not null && q.OnlyBlock)
        {
            var (block, problem) = await Whole(server, model, messages, form, cancel);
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
        if (Wrong(server, error, stop, text.Length) is { } wrong) { yield return new ChatFailed(wrong); yield break; }
        var reply = (form is null ? text.ToString() : text.ToString().Split(Fence)[0]).Trim();
        // Asked to write something down, a model can do only that. The GM still needs to see that it answered.
        var wordless = reply.Length == 0;
        if (wordless) reply = Wordless;
        if (form is not null)
        {
            messages.Add(Message("assistant", reply));
            messages.Add(Message("user", NowBlock(q.Step)));
            // The GM has read the reply by now, so it stays, whatever comes of this.
            var (block, _) = await Whole(server, model, messages, form, cancel);
            if (cancel.IsCancellationRequested) yield break;
            if (wordless && block is null or JsonArray { Count: 0 }) { yield return new ChatFailed($"{Name} stopped without an answer. Try again."); yield break; }
            if (block is not null) reply = Fenced(reply, block);
        }
        yield return new ChatDone(reply, By: by);
    }

    /// <summary>What a step reads from any AI. This way of writing JSON never leaves a ` in it, which could end the block too early.</summary>
    private static string Fenced(string reply, JsonNode block) => $"{reply}\n\n{Fence}\n{block.ToJsonString()}\n```".TrimStart();

    /// <summary>What a model puts in the block, or what went wrong.</summary>
    private async Task<(JsonNode? Block, string? Problem)> Whole(LocalServer server, LocalModel model, JsonArray messages, JsonNode form, CancellationToken cancel)
    {
        var text = new StringBuilder();
        string? stop = null, error = null;
        await foreach (var piece in Pieces(server, model, messages, form, cancel))
        {
            (error, stop) = (piece.Error ?? error, piece.Stop ?? stop);
            text.Append(piece.Text);
        }
        if (Wrong(server, error, stop, text.Length) is { } wrong) return (null, wrong);
        try { if (JsonNode.Parse(text.ToString()) is JsonObject answer && answer.TryGetPropertyValue("propose", out var block)) return (block?.DeepClone(), $"{Name} had nothing to say to this."); }
        catch (JsonException) { }
        return (null, $"{Name}'s answer couldn't be read. Try again.");
    }

    private string? Wrong(LocalServer server, string? error, string? stop, int length) =>
        error is not null ? Plainly(error, server, Name)
        : stop == "length" ? "The answer got too long for this model and was cut off. Ask for less at once, or start a new chat."
        : stop is null || length == 0 ? $"{Name} stopped without an answer. Try again." : null;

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

    /// <summary>The instructions, as much of the conversation as fits, and the question with its brief. The oldest messages go first.</summary>
    public static JsonArray Messages(ChatQuestion q, int room)
    {
        var instructions = q.Instructions + (q.Form is null ? "" : q.OnlyBlock ? OnlyBlock : Later);
        var last = q.Brief.Length == 0 ? q.Text : $"<campaign_brief>\n{q.Brief}</campaign_brief>\n\n{q.Text}";
        // The block comes after the reply, so both have to fit. A token is about four characters of English. Three leaves room for names and other languages.
        var left = (room - 2 * LocalServer.Longest) * 3 - instructions.Length - last.Length;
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
