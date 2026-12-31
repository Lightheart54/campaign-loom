using System.Text.Json.Nodes;

namespace CampaignLoom.Chat;

/// <summary>A question as a list of messages, for an AI that keeps no conversation and so gets all of it each time.</summary>
public static class Conversation
{
    /// <summary>The instructions, as much of what was said before as fits, and the question with its brief. The oldest messages go first. Room is in tokens.</summary>
    public static JsonArray Messages(ChatQuestion q, string instructions, int room)
    {
        var last = q.Brief.Length == 0 ? q.Text : $"<campaign_brief>\n{q.Brief}</campaign_brief>\n\n{q.Text}";
        // A token is about four characters of English. Three leaves room for names and other languages.
        var left = room * 3L - instructions.Length - last.Length;
        var said = q.Before.Reverse().TakeWhile(m => (left -= m.Text.Length) >= 0).Reverse()
            // A conversation starts with the GM.
            .SkipWhile(m => m.Role != "gm");
        return [Message("system", instructions), .. said.Select(m => Message(m.Role == "gm" ? "user" : "assistant", m.Text)), q.Pictures.Count == 0 ? Message("user", last) : new() { ["role"] = "user", ["content"] = Seen(q, last) }];
    }

    private static JsonArray Seen(ChatQuestion q, string text) =>
    [
        new JsonObject { ["type"] = "text", ["text"] = text },
        .. q.Pictures.Select(p => new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = $"data:{p.Type};base64,{Convert.ToBase64String(p.Bytes)}" } }),
    ];

    public static JsonObject Message(string role, string text) => new() { ["role"] = role, ["content"] = text };
}
