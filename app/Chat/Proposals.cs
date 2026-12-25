using System.Text.Json;

namespace GmStudio.Chat;

public record Proposal(string Text, string? Thread);
public record DirectionProposal(string? Tone, List<string>? Goals, List<string>? MustHaves, List<string>? Spotlight, List<string>? Undecided);
public record ThreadProposal(string? Thread, string? Reason);
public record PieceProposal(string? Text, string? Thread, string? Replaces);
public record ConceptProposal(string? Title, string? Summary, List<PieceProposal>? Pieces);

/// <summary>Pulls the machine-readable proposal block out of a reply.</summary>
public static class Proposals
{
    private const string Open = "```propose";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Separates what the GM reads from the block, if there is one.</summary>
    public static (string Text, string? Block) Cut(string reply)
    {
        var start = reply.IndexOf(Open, StringComparison.Ordinal);
        if (start < 0) return (reply.Trim(), null);
        var from = start + Open.Length;
        var end = reply.IndexOf("```", from, StringComparison.Ordinal);
        var body = end < 0 ? reply[from..] : reply[from..end];
        return ((reply[..start] + (end < 0 ? "" : reply[(end + 3)..])).Trim(), body);
    }

    /// <summary>Reads a block, or gives null if Claude got the form wrong.</summary>
    public static T? Read<T>(string? block) where T : class
    {
        if (block is null) return null;
        try { return JsonSerializer.Deserialize<T>(block, Json); }
        catch (JsonException) { return null; }
    }

    public static IReadOnlyList<Proposal> Items(string? block) =>
        (Read<List<Proposal>>(block) ?? []).Where(i => !string.IsNullOrWhiteSpace(i?.Text)).ToList();

    public static (string Text, IReadOnlyList<Proposal> Items) Split(string reply)
    {
        var (text, block) = Cut(reply);
        return (text, Items(block));
    }

    public static List<string> Lines(IEnumerable<string>? lines) =>
        (lines ?? []).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToList();
}
