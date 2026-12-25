using System.Text.Json;

namespace GmStudio.Chat;

public record Proposal(string Text, string? Thread);

/// <summary>Pulls the machine-readable proposal block out of a reply.</summary>
public static class Proposals
{
    private const string Open = "```propose";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static (string Text, IReadOnlyList<Proposal> Items) Split(string reply)
    {
        var start = reply.IndexOf(Open, StringComparison.Ordinal);
        if (start < 0) return (reply.Trim(), []);
        var from = start + Open.Length;
        var end = reply.IndexOf("```", from, StringComparison.Ordinal);
        var body = end < 0 ? reply[from..] : reply[from..end];
        var text = (reply[..start] + (end < 0 ? "" : reply[(end + 3)..])).Trim();
        try
        {
            var items = JsonSerializer.Deserialize<List<Proposal>>(body, Json) ?? [];
            return (text, items.Where(i => !string.IsNullOrWhiteSpace(i?.Text)).ToList());
        }
        catch (JsonException) { return (text, []); }
    }
}
