using System.Globalization;
using CampaignLoom.Campaigns;
using CampaignLoom.Chat;

namespace CampaignLoom.Modules.Brainstorming;

/// <summary>What happens in a brainstorm: starting one, adding to it, and what came out of it. None of this uses Claude.</summary>
public static class Brainstorms
{
    private const string Stamp = "yyyy-MM-ddTHH:mm:ss";

    /// <summary>A new one, which has no file until something is written in it.</summary>
    public static Brainstorm New(Campaign c, string? startedOn = null, string? title = null)
    {
        var now = DateTime.Now;
        var key = $"brainstorms/{now:yyyy-MM-dd-HHmm}";
        // One that couldn't be read still has its file.
        bool Taken(string k) => c.Brainstorms.Any(b => b.Key == k) || c.Errors.Any(e => e.StartsWith(k + ".md:"));
        var free = key;
        for (var n = 2; Taken(free); n++) free = $"{key}-{n}";
        return new() { Key = free, Title = title ?? Brainstorm.Unnamed, Started = now.ToString(Stamp, CultureInfo.InvariantCulture), StartedOn = c.Find(startedOn)?.Key };
    }

    /// <summary>Its parts in the order they were said, without what was dropped.</summary>
    public static IReadOnlyList<Entry> Parts(Brainstorm b) => b.Entries.Where(e => e.State != FactState.Retired)
        .OrderBy(e => e.Written, StringComparer.Ordinal).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();

    /// <summary>Adds a part, and names the brainstorm after its first one. Null if there is nothing to add.</summary>
    public static Entry? Say(Campaign c, Brainstorm b, string? text, string source)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var last = b.Entries.Select(e => e.Written).Max(StringComparer.Ordinal);
        var part = Entry.New(c, b, text.ReplaceLineEndings("\n"), source, null);
        // Two parts from the same second would have no order.
        if (last is not null && string.CompareOrdinal(part.Written, last) <= 0 && DateTime.TryParse(last, CultureInfo.InvariantCulture, out var then))
            part.Written = then.AddSeconds(1).ToString(Stamp, CultureInfo.InvariantCulture);
        // Whoever adds to it is working on it again.
        b.Archived = false;
        if (b.Title == Brainstorm.Unnamed && Links.Said(text).Trim() is { Length: > 0 } said) b.Title = ChatLog.ShortTitle(said, 48);
        return part;
    }

    /// <summary>The file on this PC that remembers what the GM changed about what Claude can see.</summary>
    public static string Log(Brainstorm b) => $"brainstorm-{b.Name}";

    /// <summary>Makes a chat a brainstorm. The chat itself stays as it is.</summary>
    public static Brainstorm From(Campaign c, ChatLog chat, string? startedOn)
    {
        var b = New(c, startedOn, chat.Title is { Length: > 0 } and not "New chat" ? chat.Title : c.Find(startedOn) is { } page ? $"A chat about {page.Title}" : null);
        c.Brainstorms.Add(b);
        foreach (var m in chat.Messages)
        {
            var (fit, text) = m.Role == "gm" ? (null, m.Text) : Proposals.Fit(m.Text);
            Say(c, b, fit is null ? text : $"**{Proposals.FitLabel(fit)}.** {text}", m.Role == "gm" ? "gm" : "claude");
        }
        return b;
    }

    /// <summary>What was said so far, for Claude. Words that became something else are left out, because that is listed on its own.</summary>
    public static List<ChatMessage> Said(Brainstorm b) => Parts(b)
        .Select(e => new ChatMessage(e.Source == "claude" ? "claude" : "gm", (e.Title is null ? "" : $"{e.Title}: ") + Links.Plain(Links.Remaining(e.Text)))).Where(m => m.Text.Length > 0).ToList();

    /// <summary>The pages the GM links to or names in it, in that order. It compares names only.</summary>
    public static IReadOnlyList<IPage> Named(Campaign c, Brainstorm b) => NamedIn(c, Parts(b).Where(e => e.Source != "claude")).Where(p => p != b).ToList();

    /// <summary>The pages these parts link to or name, in that order.</summary>
    public static IEnumerable<IPage> NamedIn(Campaign c, IEnumerable<Entry> parts) => parts.SelectMany(e =>
    {
        var parts = Links.Parts(Links.Remaining(e.Text)).ToList();
        return parts.SelectMany(p => p.Target is null ? Mentions.In(c, p.Text).Where(m => m.Pages.Count == 1).Select(m => m.Pages[0]) : Links.Resolve(c, p.Target) is [var only] ? [only] : []);
    }).Distinct();

    /// <summary>What its parts became, in order.</summary>
    public static IReadOnlyList<Entry> CameOut(Campaign c, Brainstorm b) => Parts(b).SelectMany(e => Journal.Became(c, e)).Distinct().ToList();
}
