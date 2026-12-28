using System.Text.Json;
using System.Text.RegularExpressions;
using CampaignLoom.Campaigns;

namespace CampaignLoom.Chat;

/// <summary>By is the name of the AI that had the idea, unless it is Claude.</summary>
public record Proposal(string Text, string? Thread, string? By = null);
public record ThreadProposal(string? Thread, string? Reason);

/// <summary>Pulls the machine-readable proposal block out of a reply.</summary>
public static partial class Proposals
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
        // Some models go on with the reply on the same line.
        var line = FitLine().Match(reply);
        return line.Success ? (line.Groups[1].Value.ToLowerInvariant(), reply[line.Length..].Trim()) : (null, reply);
    }

    [GeneratedRegex(@"^[\s`*]*FIT:[ `*]*(fits|explain|breaks)(?=[`*.,;:]|\s*(\n|$))[`*.,;:]*", RegexOptions.IgnoreCase)]
    private static partial Regex FitLine();

    public static string FitLabel(string fit) => fit switch { "fits" => "Fits", "explain" => "Fits with an explanation", _ => "Breaks something" };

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
