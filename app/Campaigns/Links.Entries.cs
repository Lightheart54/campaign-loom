using System.Text.RegularExpressions;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using TextTable = Markdig.Extensions.Tables.Table;

namespace CampaignLoom.Campaigns;

/// <summary>
/// Text in a journal entry that something else took over. In the file it is ~~crossed out~~ and followed straight
/// away by a link to the entry it became. Start and Length cover all of that. Words is what was crossed out.
/// </summary>
public record Taken(int Start, int Length, string Words, string Became);

public static partial class Links
{
    /// <summary>The crossed-out passages that link to an entry. Crossing out without a link is only the GM's own.</summary>
    public static IReadOnlyList<Taken> TakenIn(string text) =>
        !text.Contains("~~") && !text.Contains("<del>", StringComparison.OrdinalIgnoreCase) ? [] : TakenIn(text, Read(text));

    private static List<Taken> TakenIn(string text, MarkdownDocument doc)
    {
        var html = CrossedInHtml(text, doc);
        return html.Concat(Crossed(doc).Where(x => !html.Any(h => x.Passage.Span.Start > h.Start && x.Passage.Span.Start < h.Start + h.Length)).Select(x => new Taken(
            x.Passage.Span.Start, x.Link.Span.End + 1 - x.Passage.Span.Start,
            text[(x.Passage.Span.Start + 2)..(x.Passage.Span.End - 1)], x.Link.Target))).OrderBy(t => t.Start).ToList();
    }

    private static IEnumerable<(EmphasisInline Passage, WikiLink Link)> Crossed(MarkdownDocument doc)
    {
        foreach (var e in doc.Descendants<EmphasisInline>().Where(e => e is { DelimiterChar: '~', DelimiterCount: 2 }))
        {
            var next = e.NextSibling;
            while (next is LineBreakInline || next is LiteralInline l && l.Content.IsEmptyOrWhitespace()) next = next.NextSibling;
            if (next is WikiLink link && link.Target.StartsWith("entries/", StringComparison.OrdinalIgnoreCase)) yield return (e, link);
        }
    }

    /// <summary>The entry without what was taken over, so an idea that was already used isn't read as a new one.</summary>
    public static string Remaining(string text)
    {
        foreach (var t in TakenIn(text).OrderByDescending(t => t.Start))
            text = text[..t.Start].TrimEnd(' ') + (t.Start > 0 && text[t.Start - 1] == ' ' ? " " : "") + text[(t.Start + t.Length)..].TrimStart(' ');
        return text.Trim();
    }

    /// <summary>A journal entry as a web page. Each piece of text carries its place in the file, for <see cref="Journal.Promote"/>.</summary>
    public static string JournalHtml(Campaign c, string markdown, Func<string, IReadOnlyList<IPage>, string> url, Func<Entry, string> entryUrl, Func<IPage, string?>? style = null, IPage? from = null, IReadOnlyCollection<string>? behind = null)
    {
        var doc = Read(markdown);
        var taken = TakenIn(markdown, doc);
        foreach (var l in doc.Descendants<WikiLink>().ToList())
        {
            l.Placed = true;
            if (c.Entries.FirstOrDefault(e => e.Id.Equals(l.Target, StringComparison.OrdinalIgnoreCase)) is { } entry)
            {
                (l.Url, l.Class) = (entryUrl(entry), $"became {entry.State}");
                l.Shown = $"→ {Journal.Now(entry)}";
                continue;
            }
            var found = Resolve(c, l.Target);
            Lead(l, found, url, style);
        }
        foreach (var (passage, _) in Crossed(doc)) passage.GetAttributes().AddClass("taken");
        // Rows of a table are crossed out cell by cell. Saying once what they became is enough.
        foreach (var table in doc.Descendants<TextTable>().ToList())
        foreach (var same in table.Descendants<WikiLink>().Where(l => l.Class.StartsWith("became")).GroupBy(l => l.Target).ToList())
        foreach (var l in same.SkipLast(1)) l.Remove();
        Clean(c, doc, behind, taken);
        PointOut(c, doc, url, style, from);
        return Write(doc, true, false);
    }

    /// <summary>A passage to point out in an entry, with the number to show after it.</summary>
    public record Mark(int Start, int End, int Number);

    /// <summary>Points out passages in what <see cref="JournalHtml"/> made. Every piece keeps its place in the file, so text can still be selected.</summary>
    public static string Marked(string html, IReadOnlyList<Mark> marks)
    {
        if (marks.Count == 0) return html;
        var pieces = PlacedPiece().Matches(html).Select(m =>
        {
            var at = int.Parse(m.Groups["at"].Value);
            var text = System.Net.WebUtility.HtmlDecode(m.Groups["text"].Value);
            // A link is pointed out whole, because what it shows isn't what the file says.
            var length = m.Groups["len"].Success ? int.Parse(m.Groups["len"].Value) : text.Length;
            return (Match: m, At: at, Text: text, End: at + length, Whole: m.Groups["len"].Success);
        }).ToList();
        var last = marks.ToDictionary(m => m, m => pieces.FindLastIndex(p => p.At < m.End && p.End > m.Start));
        var b = new System.Text.StringBuilder();
        var from = 0;
        foreach (var (p, n) in pieces.Select((p, n) => (p, n)))
        {
            b.Append(html, from, p.Match.Index - from);
            from = p.Match.Index + p.Match.Length;
            var here = marks.Where(m => p.At < m.End && p.End > m.Start).OrderBy(m => m.Start).ToList();
            if (here.Count == 0) { b.Append(p.Match.Value); continue; }
            if (p.Whole) { b.Append(Open(here[0])).Append(p.Match.Value).Append("</mark>"); continue; }
            var at = p.At;
            foreach (var m in here)
            {
                var (start, end) = (Math.Max(m.Start, at), Math.Min(m.End, p.End));
                if (end <= start) continue;
                if (start > at) b.Append(Piece(at, start));
                b.Append(Open(m)).Append(Piece(start, end)).Append("</mark>");
                at = end;
            }
            if (at < p.End) b.Append(Piece(at, p.End));

            string Piece(int s, int e) => p.Match.Groups["before"].Value + s + p.Match.Groups["after"].Value + System.Net.WebUtility.HtmlEncode(p.Text[(s - p.At)..(e - p.At)]) + p.Match.Groups["close"].Value;
            string Open(Mark m) => last[m] == n ? $"<mark class=\"placing\" data-n=\"{m.Number}\">" : "<mark class=\"placing\">";
        }
        return b.Append(html, from, html.Length - from).ToString();
    }

    [GeneratedRegex("""(?<before><(?<tag>span|a)\b[^<>]*?\bdata-at=")(?<at>\d+)(?<after>"(?: data-len="(?<len>\d+)")?[^<>]*>)(?<text>[^<]*)(?<close></\k<tag>>)""")]
    private static partial Regex PlacedPiece();

    private sealed class PlaceRenderer : HtmlObjectRenderer<LiteralInline>
    {
        protected override void Write(HtmlRenderer html, LiteralInline l)
        {
            // Text that reads differently in the file, such as an escaped star, has no exact place to point at. Spaces between the
            // tags of an HTML table have to stay bare, or the browser moves them out of it.
            if (l.Span.Length != l.Content.Length || l.Content.IsEmptyOrWhitespace()) { html.WriteEscape(l.Content); return; }
            html.Write($"<span data-at=\"{l.Span.Start}\">").WriteEscape(l.Content).Write("</span>");
        }
    }
}
