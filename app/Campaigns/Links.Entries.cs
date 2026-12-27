using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using TextTable = Markdig.Extensions.Tables.Table;

namespace FractalStories.Campaigns;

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
