using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CampaignLoom.Modules.LocalAi;

/// <summary>
/// Reads an answer that was held to a form while it comes in. The GM sees the reply grow as usual, and the rest of the app gets the
/// reply with its block, the same as from Claude.
/// </summary>
public sealed class FormReader
{
    private const string Fence = "```propose";
    private readonly StringBuilder all = new();
    private int at = -1;
    private bool ended;

    /// <summary>Adds what came in, and gives what is new in the reply.</summary>
    public string Add(string piece)
    {
        all.Append(piece);
        if (ended) return "";
        if (at < 0)
        {
            var start = System.Text.RegularExpressions.Regex.Match(all.ToString(), "^\\s*\\{\\s*\"answer\"\\s*:\\s*\"");
            if (!start.Success) return "";
            at = start.Length;
        }
        var text = new StringBuilder();
        while (at < all.Length)
        {
            var c = all[at];
            if (c == '"') { ended = true; break; }
            if (c != '\\') { text.Append(c); at++; continue; }
            // The rest of an escaped character can still be on its way.
            if (at + 1 >= all.Length) break;
            if (all[at + 1] == 'u')
            {
                if (at + 6 > all.Length) break;
                if (int.TryParse(all.ToString(at + 2, 4), NumberStyles.HexNumber, null, out var code)) text.Append((char)code);
                at += 6;
                continue;
            }
            text.Append(all[at + 1] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', var other => other });
            at += 2;
        }
        return text.ToString();
    }

    /// <summary>The whole answer in the form that the app reads from every AI. Null if the model didn't keep to it.</summary>
    public string? Answer()
    {
        try
        {
            if (JsonNode.Parse(all.ToString()) is not JsonObject answer || answer["answer"] is not JsonValue v || !v.TryGetValue<string>(out var reply)) return null;
            // The instructions show the block, so a model can write it here as well.
            if (reply.IndexOf(Fence, StringComparison.Ordinal) is >= 0 and var second) reply = reply[..second];
            // This way of writing JSON never leaves a ` in it, which could end the block too early.
            return answer["block"] is { } block ? $"{reply.Trim()}\n\n{Fence}\n{block.ToJsonString()}\n```" : reply.Trim();
        }
        catch (JsonException) { return null; }
    }
}
