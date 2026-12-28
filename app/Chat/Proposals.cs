using System.Text.Json;
using CampaignLoom.Campaigns;

namespace CampaignLoom.Chat;

public record Proposal(string Text, string? Thread);
public record DirectionProposal(string? Tone, List<string>? Goals, List<string>? MustHaves, List<string>? Spotlight, List<string>? Undecided);
public record ThreadProposal(string? Thread, string? Reason);
public record PieceProposal(string? Text, string? Thread, string? Replaces);
public record CastProposal(string? Thread, string? Note);
public record SceneProposal(string? Title, string? ReadAloud, List<string>? Beats, List<CastProposal>? Cast, List<string>? Secrets);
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

    /// <summary>Takes the verdict line off a reply: whether something fits, fits with an explanation, or breaks something.</summary>
    public static (string? Fit, string Text) Fit(string reply)
    {
        var text = reply.TrimStart(' ', '\n', '\r', '`', '*');
        if (!text.StartsWith("FIT:", StringComparison.OrdinalIgnoreCase)) return (null, reply);
        var end = text.IndexOf('\n');
        var word = (end < 0 ? text[4..] : text[4..end]).Trim(' ', '`', '*', '.', '\r').ToLowerInvariant();
        return word is "fits" or "explain" or "breaks" ? (word, end < 0 ? "" : text[(end + 1)..].Trim()) : (null, reply);
    }

    public static string FitLabel(string fit) => fit switch { "fits" => "Fits", "explain" => "Fits with an explanation", _ => "Breaks something" };

    /// <summary>Scenes the app can use: only pages and secrets the campaign has.</summary>
    public static List<Scene> Scenes(Campaign c, string? block) => (Read<List<SceneProposal>>(block) ?? [])
        .Where(p => !string.IsNullOrWhiteSpace(p?.Title)).Select(p => new Scene
        {
            Title = p.Title!.Trim(), ReadAloud = p.ReadAloud?.Trim(),
            Beats = Lines(p.Beats).Select(b => new SceneBeat { Text = b }).ToList(),
            Cast = (p.Cast ?? []).Where(x => x is not null && c.Find(x.Thread) is CampaignThread or Entry { Title: not null }).DistinctBy(x => x.Thread)
                .Select(x => new SceneCast { Thread = x.Thread!, Note = x.Note?.Trim() }).ToList(),
            Secrets = (p.Secrets ?? []).Where(id => c.Entries.Any(e => e.Id == id && Table.IsSecret(e))).Distinct().ToList(),
        }).ToList();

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
