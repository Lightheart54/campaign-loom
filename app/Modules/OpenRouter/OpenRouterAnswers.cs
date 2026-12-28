using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CampaignLoom.Chat;

namespace CampaignLoom.Modules.OpenRouter;

/// <summary>Asks the model that the GM chose at OpenRouter. It keeps no conversation, so all of it goes along each time.</summary>
public sealed class OpenRouterAnswers(OpenRouterAccount account) : IOtherAi
{
    /// <summary>The longest answer, with what the model thinks before it. OpenRouter refuses a question if the GM's credits couldn't pay for all of it.</summary>
    private const int Longest = 16000;
    /// <summary>The most to send at once. Many models could read far more, but the GM pays for all of it with every message.</summary>
    private const int Most = 100_000;

    public bool Chosen => account.Ready;
    public string Name => account.Model?.Short ?? "OpenRouter";
    public string Settings => OpenRouterPage.Address;

    public async IAsyncEnumerable<ChatEvent> Send(ChatQuestion q, [EnumeratorCancellation] CancellationToken cancel)
    {
        if (account is not { Ready: true, Model: { } model }) { yield return new ChatFailed("No model at OpenRouter is chosen."); yield break; }
        var room = Math.Min(model.Context is > 2 * Longest and var c ? c - Longest : Most, Most);
        var body = new JsonObject
        {
            ["model"] = model.Id, ["messages"] = Conversation.Messages(q, q.Instructions, room), ["stream"] = true, ["max_tokens"] = Longest,
            // It may think first, but the GM only reads the answer.
            ["reasoning"] = new JsonObject { ["exclude"] = true },
            // Only companies that don't keep what they are sent to train on it.
            ["provider"] = new JsonObject { ["data_collection"] = "deny" },
        };
        var text = new StringBuilder();
        string? stop = null, error = null;
        await foreach (var (words, end, wrong) in Pieces(body, model.Short, cancel))
        {
            (stop, error) = (end ?? stop, wrong);
            if (error is not null) break;
            if (words is not { Length: > 0 }) continue;
            text.Append(words);
            yield return new ChatText(words);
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

    /// <summary>The answer as it comes: some of its words, why it stopped, or what went wrong.</summary>
    private async IAsyncEnumerable<(string? Words, string? Stop, string? Error)> Pieces(JsonObject body, string name, [EnumeratorCancellation] CancellationToken cancel)
    {
        const string Lost = "The connection to OpenRouter was lost. Check your connection, then try again.";
        HttpResponseMessage? response = null;
        string? error = null;
        try
        {
            response = await account.Send(body, cancel);
            if (!response.IsSuccessStatusCode) error = Plainly((int)response.StatusCode, Message(await response.Content.ReadAsStringAsync(cancel)), name);
        }
        catch (OperationCanceledException) { yield break; }
        catch (Exception e) when (e is HttpRequestException or IOException) { error = Lost; }
        using (response)
        {
            if (error is not null) { yield return (null, null, error); yield break; }
            using var lines = new StreamReader(await response!.Content.ReadAsStreamAsync(CancellationToken.None));
            while (true)
            {
                (string?, string?, string?)? piece = null;
                try
                {
                    if (await lines.ReadLineAsync(cancel) is not { } line) yield break;
                    // The lines between say that OpenRouter is still at it.
                    if (!line.StartsWith("data:", StringComparison.Ordinal) || line[5..].Trim() is not ['{', ..] data) continue;
                    piece = Read(data, name);
                }
                catch (OperationCanceledException) { yield break; }
                catch (Exception e) when (e is HttpRequestException or IOException) { piece = (null, null, Lost); }
                catch (Exception e) when (e is JsonException or InvalidOperationException) { piece = (null, null, "OpenRouter's answer couldn't be read. Try again."); }
                yield return piece.Value;
                if (piece.Value.Item3 is not null) yield break;
            }
        }
    }

    private (string?, string?, string?) Read(string data, string name)
    {
        var part = JsonNode.Parse(data)!;
        // What goes wrong after the start comes in the answer itself.
        if (part["error"] is { } wrong) return (null, null, Plainly(wrong is JsonObject o && o["code"] is JsonValue v && v.TryGetValue(out int code) ? code : 0, Message(data), name));
        var choice = part["choices"] is JsonArray { Count: > 0 } c ? c[0] : null;
        return ((string?)choice?["delta"]?["content"], (string?)choice?["finish_reason"], null);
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
        _ => $"OpenRouter couldn't answer{(message.Length > 0 ? $": {account.Clean(message)}" : $" ({code}). Try again in a moment.")}",
    };
}
