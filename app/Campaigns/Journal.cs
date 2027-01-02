using System.Globalization;
using System.Text.RegularExpressions;

namespace CampaignLoom.Campaigns;

/// <summary>What came of promoting text. Existing is set when the campaign already says nearly the same thing.</summary>
public record PromoteResult(Entry? Made = null, string? Problem = null, Entry? Existing = null);

/// <summary>
/// What the GM writes about a thread as it comes to them. An entry without a state is only a note. Any part of it
/// can become an idea or prep; the entry keeps all its words, and the part that was taken is crossed out.
/// </summary>
public static partial class Journal
{
    /// <summary>What a note can become here. Canon made here is flagged, because it hasn't come up in play.</summary>
    public static readonly (string State, string Label)[] Targets =
        [(FactState.Idea, "Idea"), (FactState.Prepped, "Prep"), (FactState.Working, "Working canon"), (FactState.Canon, "Canon")];

    /// <summary>The notes a page shows, newest first.</summary>
    public static IEnumerable<Entry> Notes(Campaign c, IPage t) =>
        EntryPages.On(c, t).Where(e => e.State is null).OrderByDescending(e => e.Written, StringComparer.Ordinal).ThenByDescending(e => e.Id, StringComparer.Ordinal);

    public static string Now(Entry e) => e.State switch
    {
        FactState.Idea => "Now an idea", FactState.Prepped => "Now prep", FactState.Working => "Now working canon", FactState.Canon => "Now canon",
        FactState.Retired => "Since dropped", _ => "Now a note",
    };

    public static Entry? Write(Campaign c, IPage t, string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : Entry.New(c, t, text.ReplaceLineEndings("\n"), "gm", null);

    /// <summary>The words on a page that is told like a conversation, in the order they were said, without what was dropped.</summary>
    public static IReadOnlyList<Entry> Parts(IPage page) => page.Entries.Where(e => e.State is null).OrderBy(e => e.Written, StringComparer.Ordinal).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();

    /// <summary>Adds to a conversation, after everything that was said before. Null if there is nothing to add.</summary>
    public static Entry? Say(Campaign c, IPage page, string? text, string source, string? ai = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var last = page.Entries.Select(e => e.Written).Max(StringComparer.Ordinal);
        var part = Entry.New(c, page, text.ReplaceLineEndings("\n"), source, null);
        part.Ai = ai;
        // Two parts from the same second would have no order.
        if (last is not null && string.CompareOrdinal(part.Written, last) <= 0 && DateTime.TryParse(last, CultureInfo.InvariantCulture, out var then))
            part.Written = then.AddSeconds(1).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        return part;
    }

    /// <summary>What the entry's crossed-out text became, in the order it was written.</summary>
    public static IReadOnlyList<Entry> Became(Campaign c, Entry e) => Links.TakenIn(e.Text)
        .Select(t => c.Entries.FirstOrDefault(o => o.Id.Equals(t.Became, StringComparison.OrdinalIgnoreCase)))
        .OfType<Entry>().Concat(c.Entries.Where(o => o.From == e.Id)).Distinct().ToList();

    /// <summary>The words an entry took over from the one it came from. Null if they are no longer marked there.</summary>
    public static string? OldWords(Entry from, Entry e) =>
        Links.TakenIn(from.Text).Where(t => t.Became.Equals(e.Id, StringComparison.OrdinalIgnoreCase)).Select(t => t.Words).ToList() is { Count: > 0 } words
            ? string.Join(" ", words) : null;

    /// <summary>True if a whole note can take a state itself. Not once part of it was taken, because that part would then exist twice.</summary>
    public static bool CanPromoteAll(Entry e) => e.State is null && Links.TakenIn(e.Text).Count == 0;

    /// <summary>Part of a note that can be taken on its own. Words is what the new entry would say. Problem says why it can't be taken.</summary>
    public sealed record Passage(int Start, int End, string Words, Links.Cut? Cut = null, string? Problem = null);

    /// <summary>Works out what a selection takes: without spaces around it, with the stars of bold text, and with whole rows or tags where needed.</summary>
    public static Passage Pick(Entry note, int start, int end)
    {
        (start, end) = (Math.Clamp(start, 0, note.Text.Length), Math.Clamp(end, 0, note.Text.Length));
        while (start < end && char.IsWhiteSpace(note.Text[start])) start++;
        while (end > start && char.IsWhiteSpace(note.Text[end - 1])) end--;
        if (start >= end) return No("Select some text first.");
        var taken = Links.TakenIn(note.Text);
        var cut = Links.CutFor(note.Text, start, end);
        if (cut is not null) (start, end) = (cut.Parts[0].Start, cut.Parts[^1].End);
        if (taken.Any(x => start < x.Start + x.Length && end > x.Start)) return No("Part of that was already taken. Select only text that isn't crossed out.");
        // Tried with a name of the same form first, so that nothing is made if it wouldn't read back.
        if (cut is not null)
            return CrossOut(note.Text, cut, "entries/x", taken.Count) is null ? No("That selection can't be taken on its own. Select a little more or less.") : new(start, end, cut.Words, cut);

        // On the page, bold text is selected without its stars. If only one end is inside, take the stars too.
        var (wideStart, wideEnd) = (start, end);
        while (wideStart > 0 && (note.Text[wideStart - 1] is '*' or '_')) wideStart--;
        while (wideEnd < note.Text.Length && (note.Text[wideEnd] is '*' or '_')) wideEnd++;
        (int Start, int End)[] tries = [(start, end), (wideStart, end), (start, wideEnd), (wideStart, wideEnd)];
        return tries.FirstOrDefault(r => CrossOut(note.Text, r.Start, r.End, "entries/x", taken.Count) is not null) is { End: > 0 } range
            ? new(range.Start, range.End, note.Text[range.Start..range.End]) : No("That selection cuts through formatting or a link. Select a little more or less.");

        Passage No(string problem) => new(start, end, "", Problem: problem);
    }

    /// <summary>Crosses a passage out and points it at the entry it became.</summary>
    public static void Take(Entry note, Passage p, Entry made)
    {
        var taken = Links.TakenIn(note.Text).Count;
        note.Text = (p.Cut is { } cut ? CrossOut(note.Text, cut, made.Id, taken) : CrossOut(note.Text, p.Start, p.End, made.Id, taken))!;
        // Canon is left exactly as the debrief wrote it. The link in the note is enough to find the way.
        if (!made.Settled) made.From ??= note.Id;
    }

    /// <summary>
    /// Makes part of a note an entry of its own and crosses the part out. Stops if the campaign already has something
    /// close, unless the GM said to add it <paramref name="anyway"/> or to <paramref name="use"/> the existing one.
    /// </summary>
    public static PromoteResult Promote(Campaign c, CampaignThread t, Entry note, int start, int end, string state, bool anyway = false, Entry? use = null)
    {
        if (note.State is not null || Targets.All(x => x.State != state)) return new(Problem: "That can't be promoted from here.");
        var passage = Pick(note, start, end);
        if (passage.Problem is not null) return new(Problem: passage.Problem);
        if (use is null && !anyway && Close(c, passage.Words) is { } near) return new(Existing: near);
        var made = use ?? Entry.New(c, t, passage.Words, note.Source, state);
        if (use is null) made.Ai = note.Ai;
        if (use is null && state == FactState.Canon) made.Early = true;
        Take(note, passage, made);
        return new(made);
    }

    /// <summary>Crosses out cells of a table, or a piece of HTML. Null if it wouldn't read back the same.</summary>
    private static string? CrossOut(string text, Links.Cut cut, string id, int already)
    {
        var result = text;
        foreach (var (a, b) in cut.Parts.Reverse())
            result = cut.Block ? $"{result[..a].TrimEnd('\n')}{(a > 0 ? "\n\n" : "")}<del>\n\n{result[a..b].Trim('\n')}\n\n</del>\n\n[[{id}]]\n\n{result[b..].TrimStart('\n')}".TrimEnd('\n')
                : cut.Html ? $"{result[..a]}<del>{result[a..b]}</del> [[{id}]]{(b < text.Length && char.IsLetterOrDigit(text[b]) ? " " : "")}{result[b..]}"
                : $"{result[..a]}~~{result[a..b]}~~ [[{id}]]{result[b..]}";
        var found = Links.TakenIn(result);
        return found.Count == already + cut.Parts.Count && found.Where(x => x.Became == id).Select(x => x.Words).SequenceEqual(cut.Parts.Select(p => text[p.Start..p.End].Trim())) ? result : null;
    }

    /// <summary>Crosses out a range, once for each paragraph in it, or each line of a list. Null if it wouldn't read back the same.</summary>
    private static string? CrossOut(string text, int start, int end, string id, int already)
    {
        foreach (var gap in new[] { Paragraphs(), Lines() })
        {
            var parts = new List<(int Start, int End)>();
            var at = start;
            foreach (Match m in gap.Matches(text[start..end]))
            {
                if (start + m.Index > at) parts.Add((at, start + m.Index));
                at = start + m.Index + m.Length;
            }
            if (at < end) parts.Add((at, end));

            var result = text;
            foreach (var (a, b) in Enumerable.Reverse(parts))
            {
                var after = b < text.Length && !char.IsWhiteSpace(text[b]) && !char.IsPunctuation(text[b]) ? " " : "";
                result = $"{result[..a]}~~{result[a..b]}~~ [[{id}]]{after}{result[b..]}";
            }
            var found = Links.TakenIn(result);
            if (found.Count == already + parts.Count
                && found.Where(x => x.Became == id).Select(x => x.Words).SequenceEqual(parts.Select(p => text[p.Start..p.End]))) return result;
        }
        return null;
    }

    [GeneratedRegex(@"[ \t]*\n[ \t]*\n\s*")] private static partial Regex Paragraphs();
    [GeneratedRegex(@"[ \t]*\n\s*(?:(?:[-*+>]|\d+[.)]|#+)[ \t]+)?")] private static partial Regex Lines();
    [GeneratedRegex(@"[\p{L}\p{N}']+")] private static partial Regex Word();

    /// <summary>How an entry's date reads: "Today", "Yesterday", "December 25", or with the year if it was another one.</summary>
    public static string Day(string? written, DateTime now)
    {
        if (!DateTime.TryParse(written, CultureInfo.InvariantCulture, out var at)) return "No date";
        return (now.Date - at.Date).Days switch
        {
            0 => "Today", 1 => "Yesterday",
            _ => at.ToString(at.Year == now.Year ? "MMMM d" : "MMMM d, yyyy", CultureInfo.InvariantCulture),
        };
    }

    private static readonly HashSet<string> Small = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "but", "by", "can", "for", "from", "has", "have", "he", "her", "his", "in", "is", "it", "its",
        "of", "on", "or", "she", "so", "that", "the", "their", "them", "then", "they", "this", "to", "was", "were", "who", "will", "with",
    };

    /// <summary>The words of a text that say something, for comparing it with another.</summary>
    public static HashSet<string> Words(string text) => Word().Matches(Links.Said(text)).Select(m => m.Value.ToLowerInvariant()).Where(w => !Small.Contains(w)).ToHashSet();

    /// <summary>A live entry that uses nearly the same words. It compares words only, so it misses the same idea said another way.</summary>
    public static Entry? Close(Campaign c, string text)
    {
        var mine = Words(text);
        if (mine.Count == 0) return null;
        return c.Entries.Where(e => e.State is not null and not FactState.Retired)
            .Select(e => (Entry: e, Theirs: Words(e.Text)))
            .Select(x => (x.Entry, Score: (double)mine.Intersect(x.Theirs).Count() / Math.Max(1, mine.Union(x.Theirs).Count())))
            .Where(x => x.Score >= 0.6).OrderByDescending(x => x.Score).Select(x => x.Entry).FirstOrDefault();
    }
}
