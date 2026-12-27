using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Renderers.Html.Inlines;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using TextTable = Markdig.Extensions.Tables.Table;

namespace FractalStories.Campaigns;

/// <summary>
/// An entry can be Markdown, HTML, plain text or a mix. Everything is read as Markdown, which lets HTML through. The words
/// inside HTML then go through the same steps as the rest, so links, names and promoting work there too. What the
/// HTML itself may do is up to <see cref="Markup"/>.
/// </summary>
public static partial class Links
{
    // UsePreciseSourceLocation is what lets a selection on the page be found again in the file.
    private static readonly MarkdownPipeline Pipeline = Build(false), WithHtml = Build(true);

    private static MarkdownPipeline Build(bool html)
    {
        var b = new MarkdownPipelineBuilder().UsePreciseSourceLocation().UseEmphasisExtras(EmphasisExtraOptions.Strikethrough).UsePipeTables().Use<LinkExtension>();
        b.BlockParsers.Replace<HtmlBlockParser>(new TagParser());
        b.BlockParsers.InsertBefore<ParagraphBlockParser>(new TableEdges());
        // HTML is often indented, and that doesn't make it an example of code.
        if (html) b.BlockParsers.TryRemove<IndentedCodeBlockParser>();
        return b.Build();
    }

    [GeneratedRegex(@"^[ \t]*</?([A-Za-z][A-Za-z0-9]*)\b", RegexOptions.Multiline)] private static partial Regex LineTag();
    [GeneratedRegex(@"\G[ \t]*(?:<del>[ \t]*)?</?([A-Za-z][A-Za-z0-9]*)(?=[\s/>]|$)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex Opening();
    [GeneratedRegex(@"\n|&(?:#\d{1,7}|#[xX][0-9a-fA-F]{1,6}|[A-Za-z][A-Za-z0-9]{1,31});")] private static partial Regex Special();
    [GeneratedRegex(@"\G\s*\[\[(entries/[^\[\]|\r\n]+)\]\]", RegexOptions.IgnoreCase)] private static partial Regex BecameNext();

    private static MarkdownDocument Read(string markdown)
    {
        var html = LineTag().Matches(markdown).Any(m => Markup.IsBlock(m.Groups[1].Value));
        var doc = Markdown.Parse(markdown, html ? WithHtml : Pipeline);
        // A cell's words are cut free of the spaces around them, but their place in the file isn't.
        foreach (var l in doc.Descendants<TextTable>().SelectMany(t => t.Descendants<LiteralInline>()).Where(l => l.Span.Length > l.Content.Length && l.Span.End < markdown.Length))
        {
            var words = l.Content.ToString();
            var wide = markdown.Substring(l.Span.Start, l.Span.Length);
            if (words.Length > 0 && wide.Trim() == words.Trim()) l.Span = new(l.Span.Start + wide.IndexOf(words, StringComparison.Ordinal), l.Span.Start + wide.IndexOf(words, StringComparison.Ordinal) + words.Length - 1);
        }
        if (!markdown.Contains('<')) return doc;

        // Something like a script goes with all that is in it, which can be several blocks.
        var skip = 0;
        foreach (var block in doc.Descendants().OfType<LeafBlock>().OrderBy(b => b.Span.Start).ToList())
        {
            if (block is CodeBlock) continue;
            if (block.Span.End < skip) { block.Parent?.Remove(block); continue; }
            if (block is HtmlBlock h)
            {
                var raw = new RawBlock { Span = h.Span, Line = h.Line, Inline = new ContainerInline() };
                Fill(raw.Inline, h, markdown);
                var (parent, at) = (h.Parent!, h.Parent!.IndexOf(h));
                parent.RemoveAt(at);
                parent.Insert(at, raw);
                LeaveOut(raw.Inline, markdown, ref skip);
            }
            else if (block.Inline is not null) LeaveOut(block.Inline, markdown, ref skip);
        }
        return doc;
    }

    /// <summary>Splits a block of HTML into tags, words and links, each with its place in the file.</summary>
    private static void Fill(ContainerInline into, HtmlBlock block, string markdown)
    {
        var (b, places) = (new StringBuilder(), new List<int>());
        foreach (var line in block.Lines.Lines.Take(block.Lines.Count))
        {
            var exact = ReferenceEquals(line.Slice.Text, markdown);
            if (b.Length > 0) { b.Append('\n'); places.Add(-1); }
            for (var i = line.Slice.Start; i <= line.Slice.End; i++) { b.Append(line.Slice.Text[i]); places.Add(exact ? i : -1); }
        }
        var text = b.ToString();
        var at = 0;
        foreach (Match m in Markup.Tag().Matches(text))
        {
            if (m.Groups["name"].Success && !Markup.IsTag(m.Groups["name"].Value)) continue;
            Words(at, m.Index);
            into.AppendChild(new HtmlInline(m.Value) { Span = Place(m.Index, m.Index + m.Length) });
            at = m.Index + m.Length;
        }
        Words(at, text.Length);

        SourceSpan Place(int start, int end) => end > start && places[start] >= 0 && places[end - 1] >= 0 ? new(places[start], places[end - 1]) : SourceSpan.Empty;

        void Words(int start, int end)
        {
            var from = start;
            foreach (var m in Pattern().Matches(text[start..end]).Concat(Special().Matches(text[start..end])).OrderBy(m => m.Index))
            {
                if (start + m.Index < from) continue;
                Literal(from, start + m.Index);
                from = start + m.Index + m.Length;
                if (m.Value[0] != '[') into.AppendChild(new LiteralInline(WebUtility.HtmlDecode(m.Value)) { Span = SourceSpan.Empty });
                else if (m.Groups[1].Value.Trim().Length == 0) Literal(start + m.Index, from);
                else into.AppendChild(new WikiLink { Target = m.Groups[1].Value.Trim(), Shown = Shown(m), Span = Place(start + m.Index, from) });
            }
            Literal(from, end);
        }

        void Literal(int start, int end)
        {
            if (end > start) into.AppendChild(new LiteralInline(text[start..end]) { Span = Place(start, end) });
        }
    }

    private static void LeaveOut(ContainerInline line, string markdown, ref int skip)
    {
        foreach (var i in line.ToList())
        {
            if (i.Span.Length > 0 && i.Span.Start < skip || skip > 0 && i.Span.Length <= 0 && i.PreviousSibling is LeftOutInline) { i.Remove(); continue; }
            if (i is not HtmlInline { Tag: var tag } || Markup.Tag().Match(tag) is not { Success: true } m || m.Groups["end"].Length > 0) continue;
            var name = m.Groups["name"].Value;
            if (Markup.Instead(name) is not { } words) continue;
            var close = tag.EndsWith("/>") || i.Span.Length <= 0 ? -1 : markdown.IndexOf($"</{name}", i.Span.End, StringComparison.OrdinalIgnoreCase);
            if (close >= 0) skip = markdown.IndexOf('>', close) is >= 0 and var end ? end + 1 : markdown.Length;
            i.ReplaceBy(new LeftOutInline { Words = words });
        }
    }

    /// <summary>Passages crossed out with HTML, as &lt;del&gt;, and followed by a link to the entry they became. It works around whole tables and blocks.</summary>
    private static List<Taken> CrossedInHtml(string text, MarkdownDocument doc)
    {
        var found = new List<Taken>();
        if (!text.Contains("<del>", StringComparison.OrdinalIgnoreCase)) return found;
        var open = new Stack<SourceSpan>();
        foreach (var tag in Tags(doc))
        {
            if (tag.Tag.Equals("<del>", StringComparison.OrdinalIgnoreCase)) open.Push(tag.Span);
            else if (tag.Tag.Equals("</del>", StringComparison.OrdinalIgnoreCase) && open.TryPop(out var start) && BecameNext().Match(text, tag.Span.End + 1) is { Success: true } link)
                found.Add(new(start.Start, link.Index + link.Length - start.Start, text[(start.End + 1)..tag.Span.Start].Trim(), link.Groups[1].Value.Trim()));
        }
        return found;
    }

    private static List<HtmlInline> Tags(MarkdownDocument doc) => doc.Descendants<HtmlInline>().Where(h => h.Span.Length > 0).OrderBy(h => h.Span.Start).ToList();

    /// <summary>Writes every tag again, from what is allowed. After this, nothing in the page's HTML is the entry's own.</summary>
    private static void Clean(Campaign c, MarkdownDocument doc, IReadOnlyCollection<string>? behind, IEnumerable<Taken> taken)
    {
        var writer = new Markup.Writer(c, behind);
        var crossed = taken.Select(t => t.Start).ToHashSet();
        foreach (var h in Leaves(doc).SelectMany(l => l.Descendants<HtmlInline>()).ToList())
        {
            var m = Markup.Tag().Match(h.Tag);
            if (m.Groups["name"].Success && !Markup.IsTag(m.Groups["name"].Value)) { h.ReplaceBy(new LiteralInline(h.Tag) { Span = h.Span }); continue; }
            var safe = !m.Success || !m.Groups["name"].Success ? "" : writer.Write(m, h.Span.Length > 0 && crossed.Contains(h.Span.Start) ? "taken" : null);
            h.ReplaceBy(new SafeInline { Html = safe, IsLink = safe.StartsWith("<a "), EndsLink = safe == "</a>" });
        }
        foreach (var l in doc.Descendants<LinkInline>().Where(l => l.IsImage).ToList())
            l.ReplaceBy(new SafeInline { Html = Markup.Picture(c, l.Url, string.Concat(l.Descendants<LiteralInline>().Select(x => x.Content.ToString())), l.Title) }, false);
    }

    private static IEnumerable<ContainerInline> Leaves(MarkdownDocument doc) => doc.Descendants().OfType<LeafBlock>().Where(b => b.Inline is not null).OrderBy(b => b.Span.Start).Select(b => b.Inline!).ToList();

    private static string Write(MarkdownDocument doc, bool placed, bool lines)
    {
        using var text = new StringWriter();
        var html = new HtmlRenderer(text);
        Pipeline.Setup(html);
        html.ObjectRenderers.InsertRange(0, [new RawRenderer(), new SafeRenderer(), new LeftOutRenderer(), new WebLinkRenderer(), new AddressRenderer()]);
        // Never the entry's own HTML, even if some was missed.
        html.ObjectRenderers.RemoveAll(r => r is HtmlBlockRenderer or HtmlInlineRenderer or LinkInlineRenderer or AutolinkInlineRenderer);
        if (placed) html.ObjectRenderers.Insert(0, new PlaceRenderer());
        if (lines) html.ObjectRenderers.FindExact<LineBreakInlineRenderer>()!.RenderAsHardlineBreak = true;
        html.Render(doc);
        return text.ToString();
    }

    /// <summary>The words a reader would see, without any formatting. For titles, labels and comparing.</summary>
    public static string Said(string text)
    {
        if (text.IndexOfAny(['<', '*', '_', '|', '#', '`', '~', '\\', '&']) < 0) return Plain(text);
        var b = new StringBuilder();
        foreach (var block in Read(text).Descendants().OfType<LeafBlock>().OrderBy(l => l.Span.Start))
        {
            b.Append(' ');
            if (block.Inline is null) { b.Append(block.Lines.ToString()); continue; }
            foreach (var i in block.Inline.Descendants())
                b.Append(i switch
                {
                    LiteralInline l => l.Content.ToString(), CodeInline code => code.Content, LineBreakInline => " ", AutolinkInline a => a.Url,
                    WikiLink w => Plain(Write(w.Target, w.Shown ?? w.Target)), HtmlEntityInline e => e.Transcoded.ToString(),
                    HtmlInline h when Markup.Tag().Match(h.Tag) is { Success: true } m && m.Groups["name"].Success =>
                        !Markup.IsTag(m.Groups["name"].Value) ? h.Tag : Markup.IsBlock(m.Groups["name"].Value) || m.Groups["name"].Value.ToLowerInvariant() is "br" ? " " : "",
                    LinkInline { IsImage: true, FirstChild: null } => "(an image)", _ => "",
                });
        }
        return Spaces().Replace(b.ToString(), " ").Trim();
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    /// <summary>HTML and tables only read well with their lines kept.</summary>
    public static bool HasLayout(string text) => text.Contains('\n') && Read(text).Descendants().Any(b => b is RawBlock or TextTable);

    /// <summary>
    /// How to take a selection that touches a table or HTML. Each part is crossed out where it stands. Block means the part is
    /// one or more whole blocks. Words is what the new entry says.
    /// </summary>
    public record Cut(IReadOnlyList<(int Start, int End)> Parts, string Words, bool Html, bool Block);

    /// <summary>
    /// Widens a selection that can't be taken as it is. A few cells become their whole rows, with the table's heading. Part
    /// of some HTML grows until every tag in it is closed. Null if the selection can be taken like any other text.
    /// </summary>
    public static Cut? CutFor(string text, int start, int end)
    {
        var doc = Read(text);
        var last = end - 1;
        bool Touches(SourceSpan s) => s.Length > 0 && s.Start <= last && s.End >= start;
        var tags = Tags(doc).Select(h => (h.Span, Match: Markup.Tag().Match(h.Tag))).Where(t => t.Match.Groups["name"].Success && Markup.HasEnd(t.Match.Groups["name"].Value) && Markup.IsTag(t.Match.Groups["name"].Value))
            .Select(t => (t.Span, Name: t.Match.Groups["name"].Value.ToLowerInvariant(), Close: t.Match.Groups["end"].Length > 0)).ToList();
        var pairs = new List<(int Start, int End, string Name)>();
        var open = new Stack<(int Start, string Name)>();
        foreach (var t in tags)
        {
            if (!t.Close) open.Push((t.Span.Start, t.Name));
            else if (open.Any(o => o.Name == t.Name))
            {
                (int Start, string Name) o;
                do o = open.Pop(); while (o.Name != t.Name);
                pairs.Add((o.Start, t.Span.End + 1, t.Name));
            }
        }

        // All the words of a stat block or an item mean the block itself.
        foreach (var p in pairs.Where(p => p.Start <= start && p.End >= end && Look().IsMatch(text[p.Start..TagEnd(p.Start)])).OrderByDescending(p => p.Start))
            if (!Bare(text[TagEnd(p.Start)..Math.Max(start, TagEnd(p.Start))]) && !Bare(text[Math.Min(end, p.End)..p.End])) (start, end, last) = (p.Start, p.End, p.End - 1);

        var tables = doc.Descendants<TextTable>().Where(t => Touches(t.Span)).ToList();
        var raws = doc.Descendants<RawBlock>().Where(r => Touches(r.Span)).ToList();
        var torn = pairs.Any(p => p.Start < end && p.End > start && !(p.Start >= start && p.End <= end) && !(TagEnd(p.Start) <= start && p.End - p.Name.Length - 3 >= end));
        if (tables.Count == 0 && raws.Count == 0 && !torn) return null;

        if (raws.Count == 0 && tables is [{ Parent: MarkdownDocument } table] && start >= LineStart(table.Span.Start) && end <= LineEnd(table.Span.End))
        {
            var rows = table.OfType<TableRow>().Select(r => (Row: r, Cells: r.Select(CellSpan).Where(s => s.Length > 0).ToList())).Where(r => r.Cells.Count > 0).ToList();
            var touched = rows.Where(r => r.Cells.Any(Touches)).ToList();
            if (touched.Sum(r => r.Cells.Count(Touches)) <= 1) return null;
            var body = touched.Where(r => !r.Row.IsHeader).ToList();
            if (body.Count > 0 && body.Count < rows.Count(r => !r.Row.IsHeader))
            {
                // The heading and the line under it.
                var top = LineStart(table.Span.Start);
                var under = LineEnd(Math.Min(text.Length - 1, LineEnd(top) + 1));
                return new(body.SelectMany(r => r.Cells).Select(s => (s.Start, s.End + 1)).ToList(),
                    text[top..under] + string.Concat(body.Select(r => "\n" + text[LineStart(r.Cells[0].Start)..LineEnd(r.Cells[0].Start)])), false, false);
            }
        }

        // Words between two tags can be taken as they are.
        if (raws is [var only] && tables.Count == 0 && start >= only.Span.Start && end <= only.Span.End + 1 && !tags.Any(t => Touches(t.Span)))
            return new([(start, end)], Lines(text[start..end]), true, false);

        var (a, b) = (start, end);
        var whole = tables.Count + raws.Count > 0 && (raws.Count != 1 || tables.Count > 0 || start < raws[0].Span.Start || end > raws[0].Span.End + 1);
        for (var changed = true; changed;)
        {
            var (from, to) = (a, b);
            // A tag that only starts or only ends in the selection brings its other half.
            foreach (var p in pairs.Where(p => p.Start < b && p.End > a && !(p.Start >= a && p.End <= b)))
            {
                // Everything is inside it, so it can stay outside. A single row or cell can't stand on its own.
                var around = TagEnd(p.Start) <= a && p.End - p.Name.Length - 3 >= b;
                if (!around || pairs.Any(q => q.Start >= a && q.End <= b && q.Name is "td" or "th" or "tr" or "thead" or "tbody" or "tfoot" or "caption" or "li" or "dt" or "dd" or "summary" && q.Start >= p.Start && q.End <= p.End && !pairs.Any(r => r.Start >= a && r.End <= b && r.Start < q.Start && r.End >= q.End)))
                    (from, to) = (Math.Min(from, p.Start), Math.Max(to, p.End));
            }
            if (whole)
                foreach (var block in doc.Where(x => x.Span.Start < to && x.Span.End >= from))
                    (from, to) = (Math.Min(from, LineStart(block.Span.Start)), Math.Max(to, LineEnd(block.Span.End)));
            changed = (from, to) != (a, b);
            (a, b) = (from, to);
        }
        return new([(a, b)], Lines(text[a..b]).Trim('\n'), tables.Count + raws.Count > 0, whole);

        static bool Bare(string s) => Markup.Tag().Replace(s, "").Any(char.IsLetterOrDigit);
        int LineStart(int at) => at <= 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        int LineEnd(int at) => at >= text.Length ? text.Length : text.IndexOf('\n', at) is >= 0 and var n ? n : text.Length;
        int TagEnd(int at) => tags.First(t => t.Span.Start == at).Span.End + 1;
        // Text from inside a block can be indented, and on its own that would mean something else.
        static string Lines(string s) => s.Contains('\n') && !s.Contains("<pre", StringComparison.OrdinalIgnoreCase) && s.Contains('<') ? s : Indent().Replace(s, "\n");
    }

    [GeneratedRegex("""class\s*=\s*["']?[^"'>]*\b(stat-block|item-card|read-aloud)\b""", RegexOptions.IgnoreCase)] private static partial Regex Look();
    [GeneratedRegex(@"\n[ \t]+")] private static partial Regex Indent();

    /// <summary>Where a cell's words are, without the lines around them.</summary>
    private static SourceSpan CellSpan(Block cell)
    {
        var parts = cell.Descendants<Inline>().Where(i => i.Span.Length > 0 && i is not ContainerInline { Parent: null }).Select(i => i.Span).ToList();
        return parts.Count == 0 ? SourceSpan.Empty : new(parts.Min(s => s.Start), parts.Max(s => s.End));
    }

    /// <summary>A block of HTML, with its words and links as parts of their own.</summary>
    private sealed class RawBlock() : LeafBlock(null);

    /// <summary>HTML that <see cref="Markup"/> wrote.</summary>
    private sealed class SafeInline : LeafInline
    {
        public string Html = "";
        public bool IsLink, EndsLink;
    }

    private sealed class LeftOutInline : LeafInline { public string Words = ""; }

    /// <summary>Starts a block of HTML only at a tag that HTML has, however far it is indented.</summary>
    private sealed class TagParser : HtmlBlockParser
    {
        public override BlockState TryOpen(BlockProcessor processor)
        {
            var line = processor.Line;
            if (Opening().Match(line.Text, line.Start) is { Success: true } m)
            {
                var name = m.Groups[1].Value;
                if (!Markup.IsTag(name)) return BlockState.None;
                var crossed = m.Value.Contains("<del>", StringComparison.OrdinalIgnoreCase) && !name.Equals("del", StringComparison.OrdinalIgnoreCase);
                if (Markup.IsBlock(name) && (processor.IsCodeIndent || crossed) && processor.CurrentBlock is not ParagraphBlock)
                {
                    processor.NewBlocks.Push(new HtmlBlock(this) { Column = processor.Column, Type = HtmlBlockType.InterruptingBlock, Span = new(processor.Start, line.End) });
                    return BlockState.Continue;
                }
            }
            return base.TryOpen(processor);
        }
    }

    /// <summary>Lets a table start right under a line of text and end right above one, as people write them.</summary>
    private sealed class TableEdges : BlockParser
    {
        public override bool CanInterrupt(BlockProcessor processor, Block block) => true;

        public override BlockState TryOpen(BlockProcessor processor)
        {
            if (processor.IsBlankLine || processor.CurrentBlock is not ParagraphBlock { Lines: { Count: > 0 } lines }) return BlockState.None;
            var line = processor.Line.AsSpan();
            var starts = line.TrimStart().StartsWith("|") && !lines.Lines[lines.Count - 1].Slice.AsSpan().Contains('|') && UnderHeading().IsMatch(processor.Line.Text, Math.Min(processor.Line.Text.Length, processor.Line.End + 1));
            var ends = !line.Contains('|') && lines.Count > 1 && lines.Lines[0].Slice.AsSpan().Contains('|') && lines.Lines[1].Slice is var under && UnderHeading().IsMatch(under.Text, under.Start);
            if (!starts && !ends) return BlockState.None;
            processor.NewBlocks.Push(new ParagraphBlock(processor.Parsers.FindExact<ParagraphBlockParser>()!) { Column = processor.Column, Span = new(processor.Line.Start, processor.Line.End) });
            return BlockState.Continue;
        }
    }

    [GeneratedRegex(@"\G\r?\n?[ \t]*\|?[ \t]*:?-+:?[ \t]*(?:\|[ \t]*:?-+:?[ \t]*)*\|?[ \t]*(?:\r?\n|\z)")] private static partial Regex UnderHeading();

    private sealed class RawRenderer : HtmlObjectRenderer<RawBlock>
    {
        protected override void Write(HtmlRenderer html, RawBlock b)
        {
            html.EnsureLine();
            html.WriteLeafInline(b);
            html.EnsureLine();
        }
    }

    private sealed class SafeRenderer : HtmlObjectRenderer<SafeInline>
    {
        protected override void Write(HtmlRenderer html, SafeInline s) => html.Write(s.Html);
    }

    private sealed class LeftOutRenderer : HtmlObjectRenderer<LeftOutInline>
    {
        protected override void Write(HtmlRenderer html, LeftOutInline l)
        {
            if (l.Words.Length > 0) html.Write("<span class=\"left-out\">").WriteEscape(l.Words).Write("</span>");
        }
    }

    private sealed class WebLinkRenderer : HtmlObjectRenderer<LinkInline>
    {
        protected override void Write(HtmlRenderer html, LinkInline l)
        {
            var to = Markup.Address(l.GetDynamicUrl?.Invoke() ?? l.Url);
            if (to is not null)
            {
                html.Write("<a").Write(Markup.Lead(to));
                if (!string.IsNullOrEmpty(l.Title)) html.Write(" title=\"").WriteEscape(l.Title).Write("\"");
                html.Write(">");
            }
            html.WriteChildren(l);
            if (to is not null) html.Write("</a>");
        }
    }

    private sealed class AddressRenderer : HtmlObjectRenderer<AutolinkInline>
    {
        protected override void Write(HtmlRenderer html, AutolinkInline l)
        {
            var to = Markup.Address(l.IsEmail ? "mailto:" + l.Url : l.Url);
            if (to is not null) html.Write("<a").Write(Markup.Lead(to)).Write(">");
            html.WriteEscape(l.Url);
            if (to is not null) html.Write("</a>");
        }
    }
}
