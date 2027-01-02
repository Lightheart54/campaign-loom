using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CampaignLoom.Chat;

namespace CampaignLoom.Modules.OpenRouter;

/// <summary>Asks the model that the GM chose at OpenRouter. It keeps no conversation, so all of it goes along each time.</summary>
public sealed class OpenRouterAnswers(OpenRouterAccount account) : IAi
{
    /// <summary>The longest answer, with what the model thinks before it. OpenRouter refuses a question if the GM's credits couldn't pay for all of it.</summary>
    private const int Longest = 16000;
    /// <summary>The most to send at once. Many models could read far more, but the GM pays for all of it with every message.</summary>
    private const int Most = 100_000;

    public bool Chosen => account.Ready;
    public string Name => account.Model?.Short ?? "OpenRouter";
    public string Settings => OpenRouterPage.Address;
    public string Id => "openrouter";
    public string Title => "OpenRouter";
    public bool Offered => account.Connected;
    public string? Model => account.Model?.Id;

    // The list is long and seldom changes, and the GM opens it often.
    private (DateTime At, IReadOnlyList<RouterModel> Models)? listed;

    public string Goes => "What you ask goes to OpenRouter, and from there to the company that runs the model.";
    public IReadOnlyList<AiModel> Mine => [.. account.Mine.Select(Shown)];
    public string? Findable => "any other model at OpenRouter, such as Claude, GPT or Gemini";
    private static AiModel Shown(RouterModel m) => new(m.Id, m.Name, m.Price);

    public async Task<AiOffer> Find(CancellationToken cancel)
    {
        string? problem = null;
        if (listed is not { } known || DateTime.UtcNow - known.At > TimeSpan.FromMinutes(10))
        {
            (var models, problem) = await account.Models(cancel);
            if (models is not null) listed = (DateTime.UtcNow, models);
        }
        return new([.. (listed?.Models ?? []).Where(m => account.Mine.All(r => r.Id != m.Id)).Select(Shown)], problem);
    }

    public void Use(string model)
    {
        if ((listed?.Models ?? []).Concat(account.Mine).FirstOrDefault(m => m.Id == model) is { } m) account.Choose(m);
    }

    public async IAsyncEnumerable<ChatEvent> Send(ChatQuestion q, [EnumeratorCancellation] CancellationToken cancel)
    {
        if (account is not { Ready: true, Model: { } model }) { yield return new ChatFailed(account.Connected ? "No model at OpenRouter is chosen." : "OpenRouter isn't connected."); yield break; }
        // A small model has to share its room between what it reads and what it writes.
        var longest = Math.Min(Longest, (model.Context ?? int.MaxValue) / 2);
        var room = Math.Min((model.Context ?? int.MaxValue) - longest, Most);
        var looks = q.Lookups is not null && !without.ContainsKey(model.Id);
        var messages = Conversation.Messages(q, q.Instructions + (looks ? Lookups.Instructions : ""), room);
        var text = new StringBuilder();
        string? stop = null, error = null;
        for (var round = 0; ; round++)
        {
            var body = new JsonObject
            {
                ["model"] = model.Id, ["messages"] = messages.DeepClone(), ["stream"] = true, ["max_tokens"] = longest,
                // It may think first, but the GM only reads the answer. To go on after a lookup, some models need their own thoughts back.
                ["reasoning"] = new JsonObject { ["exclude"] = !looks },
                // Only companies that don't keep what they are sent to train on it.
                ["provider"] = new JsonObject { ["data_collection"] = "deny" },
            };
            if (looks)
            {
                body["tools"] = new JsonArray([.. Lookups.Tools.Select(t => new JsonObject
                {
                    ["type"] = "function", ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.About, ["parameters"] = t.Schema },
                })]);
                // The GM pays for all of it again with every round.
                if (round == Rounds) body["tool_choice"] = "none";
            }
            (stop, error) = (null, null);
            text.Clear();
            var calls = new SortedDictionary<int, Call>();
            var thoughts = new JsonArray();
            var refused = false;
            await foreach (var p in Pieces(body, model.Short, cancel))
            {
                (stop, error, refused) = (p.Stop ?? stop, p.Error, p.NoTools);
                if (error is not null) break;
                Collect(p.Delta, calls, thoughts);
                if (p.Words is not { Length: > 0 } words) continue;
                text.Append(words);
                yield return new ChatText(words);
            }
            if (cancel.IsCancellationRequested) yield break;
            if (refused && looks && round == 0)
            {
                // Not every model can use tools, or no company runs it with them. It then answers from the brief alone, as before.
                without[model.Id] = true;
                looks = false;
                messages = Conversation.Messages(q, q.Instructions, room);
                continue;
            }
            if (error is not null || !looks || calls.Count == 0 || round >= Rounds) break;

            var asked = new JsonObject
            {
                ["role"] = "assistant", ["content"] = text.Length == 0 ? null : text.ToString(),
                ["tool_calls"] = new JsonArray([.. calls.Values.Select(x => new JsonObject
                {
                    ["id"] = x.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = x.Name, ["arguments"] = x.Input.Length == 0 ? "{}" : x.Input.ToString() },
                })]),
            };
            if (thoughts.Count > 0) asked["reasoning_details"] = thoughts;
            messages.Add(asked);
            foreach (var x in calls.Values)
            {
                JsonNode? input = null;
                try { input = JsonNode.Parse(x.Input.ToString()); }
                catch (JsonException) { /* The lookup says that it got nothing to look for. */ }
                yield return new ChatLooked(q.Lookups!.Say(x.Name, input));
                messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = x.Id, ["content"] = q.Lookups.Run(x.Name, input) });
            }
            if (text.Length > 0) yield return new ChatText("\n\n");
        }
        if (cancel.IsCancellationRequested) yield break;
        error ??= stop switch
        {
            "length" => "The answer got too long and was cut off. Ask for less at once, or start a new chat.",
            "content_filter" => $"{model.Short} declined to answer this. Put it differently, or choose another model.",
            null => $"{model.Short} stopped in the middle. Try again.",
            _ when string.IsNullOrWhiteSpace(text.ToString()) => $"{model.Short} stopped without an answer. Try again.",
            _ => null,
        };
        yield return error is null ? new ChatDone(text.ToString().Trim(), By: model.Short) : new ChatFailed(error);
    }

    /// <summary>How often it can look things up before it has to answer.</summary>
    private const int Rounds = 4;
    /// <summary>The models that turned out not to take any tools, until the app stops.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> without = [];

    /// <summary>One lookup that the model asks for. It comes in pieces.</summary>
    private sealed class Call
    {
        public string Id = "", Name = "";
        public readonly StringBuilder Input = new();
    }

    private static void Collect(JsonNode? delta, SortedDictionary<int, Call> calls, JsonArray thoughts)
    {
        foreach (var part in delta?["reasoning_details"] as JsonArray ?? []) thoughts.Add(part?.DeepClone());
        foreach (var part in (delta?["tool_calls"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var at = (int?)part["index"] ?? calls.Count;
            if (!calls.TryGetValue(at, out var call)) calls[at] = call = new();
            if ((string?)part["id"] is { Length: > 0 } id) call.Id = id;
            if ((string?)part["function"]?["name"] is { Length: > 0 } name) call.Name = name;
            call.Input.Append((string?)part["function"]?["arguments"]);
        }
    }

    /// <summary>Some of the answer: its words, why it stopped, what went wrong, and all of it as OpenRouter sent it. NoTools is true if it may have failed because of the lookups.</summary>
    private sealed record Piece(string? Words = null, string? Stop = null, string? Error = null, JsonNode? Delta = null, bool NoTools = false);

    /// <summary>The answer as it comes.</summary>
    private async IAsyncEnumerable<Piece> Pieces(JsonObject body, string name, [EnumeratorCancellation] CancellationToken cancel)
    {
        const string Lost = "The connection to OpenRouter was lost. Check your connection, then try again.";
        HttpResponseMessage? response = null;
        string? error = null;
        var noTools = false;
        try
        {
            response = await account.Send(body, cancel);
            if (!response.IsSuccessStatusCode)
            {
                var message = Message(await response.Content.ReadAsStringAsync(cancel));
                noTools = response.StatusCode == System.Net.HttpStatusCode.NotFound || message.Contains("tool", StringComparison.OrdinalIgnoreCase);
                error = Plainly((int)response.StatusCode, message, name);
            }
        }
        catch (OperationCanceledException) { yield break; }
        catch (Exception e) when (e is HttpRequestException or IOException) { error = Lost; }
        using (response)
        {
            if (error is not null) { yield return new(Error: error, NoTools: noTools); yield break; }
            using var lines = new StreamReader(await response!.Content.ReadAsStreamAsync(CancellationToken.None));
            while (true)
            {
                Piece? piece = null;
                try
                {
                    if (await lines.ReadLineAsync(cancel) is not { } line) yield break;
                    // The lines between say that OpenRouter is still at it.
                    if (!line.StartsWith("data:", StringComparison.Ordinal) || line[5..].Trim() is not ['{', ..] data) continue;
                    piece = Read(data, name);
                }
                catch (OperationCanceledException) { yield break; }
                catch (Exception e) when (e is HttpRequestException or IOException) { piece = new(Error: Lost); }
                catch (Exception e) when (e is JsonException or InvalidOperationException) { piece = new(Error: "OpenRouter's answer couldn't be read. Try again."); }
                yield return piece;
                if (piece.Error is not null) yield break;
            }
        }
    }

    private Piece Read(string data, string name)
    {
        var part = JsonNode.Parse(data)!;
        // What goes wrong after the start comes in the answer itself.
        if (part["error"] is { } wrong) return new(Error: Plainly(wrong is JsonObject o && o["code"] is JsonValue v && v.TryGetValue(out int code) ? code : 0, Message(data), name));
        var choice = part["choices"] is JsonArray { Count: > 0 } c ? c[0] : null;
        return new((string?)choice?["delta"]?["content"], (string?)choice?["finish_reason"], Delta: choice?["delta"]);
    }

    private static string Message(string answer)
    {
        try { return JsonNode.Parse(answer) is JsonObject o && o["error"] is { } e ? (e is JsonObject d ? d["message"]?.ToString() : e.ToString()) ?? "" : ""; }
        catch (JsonException) { return ""; }
    }

    private string Plainly(int code, string message, string name) => code switch
    {
        401 => "OpenRouter doesn't accept the key any more. Connect again.",
        402 => "There aren't enough credits left at OpenRouter for this, or the key has reached its limit. Add credits or raise the limit there, then try again.",
        429 => $"{name} is busy, or was asked too often. Wait a moment, then try again.",
        404 or 503 => $"No company runs {name} right now without keeping what it is sent for training. Choose another model, or try again later.",
        // Chosen before the list left these out.
        _ when message.Contains("modalities", StringComparison.OrdinalIgnoreCase) => $"{name} makes sound or pictures and can't hold a chat. Choose another model.",
        _ => $"OpenRouter couldn't answer{(message.Length > 0 ? $": {account.Clean(message)}" : $" ({code}). Try again in a moment.")}",
    };
}
