using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace GmStudio.Campaigns;

/// <summary>
/// Text in a journal entry that something else took over. In the file it is ~~crossed out~~ and followed straight
/// away by a link to the entry it became. Start and Length cover all of that. Words is what was crossed out.
/// </summary>
public record Taken(int Start, int Length, string Words, string Became);

public static partial class Links
{
    // UsePreciseSourceLocation is what lets a selection on the page be found again in the file.
    private static readonly MarkdownPipeline JournalPipeline = new MarkdownPipelineBuilder().UsePreciseSourceLocation().DisableHtml()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough).Use<LinkExtension>().Use<PlaceExtension>().Build();

    /// <summary>The crossed-out passages that link to an entry. Crossing out without a link is only the GM's own.</summary>
    public static IReadOnlyList<Taken> TakenIn(string text) =>
        !text.Contains("~~") ? [] : Crossed(Markdown.Parse(text, JournalPipeline)).Select(x => new Taken(
            x.Passage.Span.Start, x.Link.Span.End + 1 - x.Passage.Span.Start,
            text[(x.Passage.Span.Start + 2)..(x.Passage.Span.End - 1)], x.Link.Target)).ToList();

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
    public static string JournalHtml(Campaign c, string markdown, Func<string, IReadOnlyList<IPage>, string> url, Func<Entry, string> entryUrl, Func<IPage, string?>? style = null, IPage? from = null)
    {
        var doc = Markdown.Parse(markdown, JournalPipeline);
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
        PlaceImages(c, doc);
        foreach (var (passage, _) in Crossed(doc)) passage.GetAttributes().AddClass("taken");
        PointOut(c, doc, url, style, from);
        return doc.ToHtml(JournalPipeline);
    }

    private sealed class PlaceExtension : IMarkdownExtension
    {
        public void Setup(MarkdownPipelineBuilder pipeline) { }

        public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
        {
            if (renderer is HtmlRenderer html) html.ObjectRenderers.Insert(0, new PlaceRenderer());
        }
    }

    private sealed class PlaceRenderer : HtmlObjectRenderer<LiteralInline>
    {
        protected override void Write(HtmlRenderer html, LiteralInline l)
        {
            // Text that reads differently in the file, such as an escaped star, has no exact place to point at.
            if (l.Span.Length != l.Content.Length) { html.WriteEscape(l.Content); return; }
            html.Write($"<span data-at=\"{l.Span.Start}\">").WriteEscape(l.Content).Write("</span>");
        }
    }
}
