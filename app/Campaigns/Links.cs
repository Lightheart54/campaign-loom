using System.Text.RegularExpressions;
using Markdig;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Parsers.Inlines;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace CampaignLoom.Campaigns;

/// <summary>A [[link]] found in a page. Targets is empty if nothing has that name, and longer than one if several do.</summary>
public record LinkRef(IPage From, string Target, string Line, string Where, IReadOnlyList<IPage> Targets, Entry? Entry = null)
{
    /// <summary>True if the page shows it. From is only the home of the entry it is in.</summary>
    public bool IsOn(IPage page) => From == page || Entry is not null && EntryPages.Shows(page, Entry);
}

/// <summary>[[Name]] and [[Name|shown text]]. Always worked out from the files, so there is no list to go stale.</summary>
public static partial class Links
{
    public const string InNotes = "notes", InSummary = "summary", InJournal = "journal";

    // In a table, Obsidian writes the line in the middle as "\|".
    [GeneratedRegex(@"\[\[([^\[\]|\r\n]+?)(?:\\?\|([^\[\]\r\n]*))?\]\]")]
    private static partial Regex Pattern();

    /// <summary>Every page a link could mean. A title or alias wins over a file name.</summary>
    public static IReadOnlyList<IPage> Resolve(Campaign c, string target)
    {
        target = target.Trim();
        if (Match(c, target) is { Count: > 0 } found) return found;
        // Obsidian writes [[Name#Heading]]. The page is what matters here.
        var hash = target.IndexOf('#');
        return hash > 0 ? Match(c, target[..hash].Trim()) : [];
    }

    private static List<IPage> Match(Campaign c, string target)
    {
        bool Same(string a) => a.Trim().Equals(target, StringComparison.OrdinalIgnoreCase);
        var all = c.Pages.Concat(c.Named).ToList();
        var found = all.Where(p => Same(p.Key)).ToList();
        if (found.Count == 0) found = all.Where(p => p is Entry { Was: { } was } && Same(was)).ToList();
        if (found.Count == 0) found = all.Where(p => p.Names.Any(Same)).ToList();
        if (found.Count == 0) found = all.Where(p => Same(p.Key[(p.Key.IndexOf('/') + 1)..])).ToList();
        return found;
    }

    /// <summary>What to write between the brackets so the link leads to this page and no other.</summary>
    public static string TargetFor(Campaign c, IPage page, string name) =>
        name.IndexOfAny(['[', ']', '|', '#']) < 0 && Resolve(c, name) is [var only] && only == page ? name : page.Key;

    public static string Write(string target, string shown) => target == shown ? $"[[{target}]]" : $"[[{target}|{shown}]]";

    /// <summary>Every name the GM could link to from a page, with the link to write for it.</summary>
    public static IEnumerable<(IPage Page, string Name, string Link)> Suggestions(Campaign c, IPage from) => c.Pages.Concat(c.Named)
        .Where(p => p != from).SelectMany(p => p.Names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => (p, n, Write(TargetFor(c, p, n), n))));

    /// <summary>All links in the campaign's notes, summaries and facts. Retired facts are in the past, so theirs don't count.</summary>
    public static IReadOnlyList<LinkRef> All(Campaign c)
    {
        var refs = new List<LinkRef>();
        // The same few names are linked again and again, and looking one up goes through the whole campaign.
        var known = new Dictionary<string, IReadOnlyList<IPage>>(StringComparer.Ordinal);
        var words = c.Entries.Where(e => e.Title is null).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var page in c.Pages.Append(c.Unplaced))
        {
            Add(page, InNotes, page.Body, Find(page.Body));
            if (page is CampaignThread t) Add(t, InSummary, t.Summary ?? "", FindPlain(t.Summary));
            foreach (var f in page.Entries.Where(f => f.State is not null and not FactState.Retired)) Add(page, f.State!, f.Text, FindPlain(f.Text), f);
            // What was crossed out lives on in the entry it became, so its links are counted there.
            foreach (var (note, text) in page.Entries.Where(e => e.State is null).Select(e => (e, Remaining(e.Text))))
                Add(page, InJournal, text, Find(text).Where(l => !words.Contains(l.Target)), note);
        }
        return refs;

        void Add(IPage from, string where, string text, IEnumerable<Found> links, Entry? entry = null)
        {
            foreach (var l in links)
            {
                if (!known.TryGetValue(l.Target, out var to)) known[l.Target] = to = Resolve(c, l.Target);
                refs.Add(new(from, l.Target, LineAt(text, l.Start), where, to, entry));
            }
        }
    }

    /// <summary>Links that lead to a page from other pages, including ones that might mean something else.</summary>
    public static IReadOnlyList<LinkRef> To(Campaign c, IPage page) =>
        All(c).Where(r => r.From != page && r.Targets.Contains(page)).ToList();

    /// <summary>The links that would lead nowhere, or somewhere else, if the page lost this name.</summary>
    public static IReadOnlyList<LinkRef> Using(Campaign c, IPage page, string name) =>
        All(c).Where(r => r.Targets.Count == 1 && r.Targets[0] == page && Uses(r.Target, name)).ToList();

    /// <summary>The links that renaming the page would break. Empty if it can still be found by its old name.</summary>
    public static IReadOnlyList<LinkRef> BrokenByRename(Campaign c, IPage page, string name)
    {
        var old = page.Title;
        var refs = Using(c, page, old);
        page.Title = name.Trim();
        var stillWorks = page.Names.Contains(old, StringComparer.OrdinalIgnoreCase);
        page.Title = old;
        return stillWorks ? [] : refs;
    }

    private static bool Uses(string target, string name) =>
        target.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)
        || target.Trim().StartsWith(name.Trim() + "#", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Renames a page and points the links that used its old name at the new one. Canon keeps its wording:
    /// only where the link leads changes. Nothing is saved here.
    /// </summary>
    public static (IReadOnlyList<(IPage Page, string Notes)> Notes, IReadOnlySet<IPage> Pages) Rename(Campaign c, IPage page, string name)
    {
        var old = page.Title;
        var from = Using(c, page, old).Select(r => r.From).Distinct().ToList();
        page.Title = name.Trim();
        return Point(c, from, old, page, page.Title);
    }

    /// <summary>Points every link in one page that uses a name at the page the GM meant.</summary>
    public static (IReadOnlyList<(IPage Page, string Notes)> Notes, IReadOnlySet<IPage> Pages) Settle(Campaign c, IPage from, string name, IPage to) =>
        Point(c, [from], name, to, name);

    private static (IReadOnlyList<(IPage, string)>, IReadOnlySet<IPage>) Point(Campaign c, IEnumerable<IPage> from, string old, IPage to, string name)
    {
        var target = TargetFor(c, to, name);
        string New(Found l, bool keepWords)
        {
            var heading = l.Target[Math.Min(old.Trim().Length, l.Target.Length)..];
            return Write(target + heading, l.Shown ?? (keepWords ? l.Target : name + heading));
        }
        var notes = new List<(IPage, string)>();
        var changed = new HashSet<IPage>();
        foreach (var page in from)
        {
            var body = Replace(page.Body, Find(page.Body), old, l => New(l, false));
            if (body != page.Body) notes.Add((page, body));
            if (page is CampaignThread about)
            {
                var summary = Replace(about.Summary ?? "", FindPlain(about.Summary), old, l => New(l, false));
                if (summary != (about.Summary ?? "")) { about.Summary = summary; changed.Add(about); }
            }
            foreach (var f in page.Entries.Where(f => f.State != FactState.Retired))
            {
                var text = Replace(f.Text, f.State is null ? Find(f.Text) : FindPlain(f.Text), old, l => New(l, f.State == FactState.Canon));
                if (text == f.Text) continue;
                f.Text = text;
                changed.Add(page);
                // Canon came from a debrief, and the plan it started as is history.
                if (!f.Settled && page is CampaignThread t) changed.UnionWith(ThreadEditor.Changed(c, t, f, flag: false).Sessions);
            }
        }
        return (notes, changed);
    }

    private static string Replace(string text, IEnumerable<Found> links, string old, Func<Found, string> write)
    {
        foreach (var l in links.Where(l => Uses(l.Target, old)).OrderByDescending(l => l.Start).ToList())
            text = text[..l.Start] + write(l) + text[(l.Start + l.Length)..];
        return text;
    }

    /// <summary>The text without brackets, for Claude.</summary>
    public static string Plain(string text) => Pattern().Replace(Image().Replace(text, "(an image)"), m =>
        m.Groups[2].Value.Trim() is { Length: > 0 } shown && !shown.Equals(m.Groups[1].Value.Trim(), StringComparison.OrdinalIgnoreCase)
            ? $"{shown} ({m.Groups[1].Value.Trim()})" : m.Groups[1].Value.Trim());

    [GeneratedRegex(@"!\[[^\]\r\n]*\]\([^)\r\n]*\)")] private static partial Regex Image();

    /// <summary>
    /// Text as a web page, with each link sent through <paramref name="url"/>. A page with a color of its own gets it from
    /// <paramref name="style"/>. Colors in the text are kept readable on what is <paramref name="behind"/> it. With
    /// <paramref name="lines"/>, a new line in the text is one on the page too.
    /// </summary>
    public static string Html(Campaign c, string markdown, Func<string, IReadOnlyList<IPage>, string> url, Func<IPage, string?>? style = null, IPage? from = null,
        IReadOnlyCollection<string>? behind = null, bool lines = false)
    {
        var doc = Read(markdown);
        foreach (var l in doc.Descendants<WikiLink>().ToList()) Lead(l, Resolve(c, l.Target), url, style);
        Clean(c, doc, behind, []);
        PointOut(c, doc, url, style, from);
        return Write(doc, false, lines);
    }

    /// <summary>Marks the names of existing pages that aren't linked. An empty address leaves them as plain text with a mark.</summary>
    private static void PointOut(Campaign c, MarkdownDocument doc, Func<string, IReadOnlyList<IPage>, string> url, Func<IPage, string?>? style, IPage? from)
    {
        foreach (var l in doc.Descendants<LiteralInline>().ToList())
        {
            if (InLink(l)) continue;
            var text = l.Content.ToString();
            var found = Mentions.In(c, text, from);
            if (found.Count == 0) continue;
            // Only text that reads the same in the file has an exact place there. See PlaceRenderer.
            var exact = l.Span.Length == l.Content.Length;
            var at = 0;
            foreach (var m in found)
            {
                Put(at, m.Start);
                l.InsertBefore(new MentionInline
                {
                    Text = text.Substring(m.Start, m.Length), Url = url(text.Substring(m.Start, m.Length), m.Pages), About = About(m.Pages),
                    Style = m.Pages.Count == 1 ? style?.Invoke(m.Pages[0]) : null, At = exact ? l.Span.Start + m.Start : null,
                });
                at = m.Start + m.Length;
            }
            Put(at, text.Length);
            l.Remove();

            void Put(int start, int end)
            {
                if (end > start) l.InsertBefore(new LiteralInline(text[start..end]) { Span = exact ? new(l.Span.Start + start, l.Span.Start + end - 1) : SourceSpan.Empty });
            }
        }

        static bool InLink(Inline i)
        {
            for (var p = i.Parent; p is not null; p = p.Parent) if (p is LinkInline) return true;
            for (var p = i.PreviousSibling; p is not null; p = p.PreviousSibling) if (p is SafeInline { IsLink: true } or SafeInline { EndsLink: true }) return p is SafeInline { IsLink: true };
            return false;
        }
    }

    public static string ShortTitle(string text, int most = 28)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        if (text.Length <= most) return text;
        var cut = text[..most].LastIndexOf(' ');
        return text[..(cut > 10 ? cut : most)].TrimEnd('.', ',') + "…";
    }

    /// <summary>What a mark on a name says: the page it is, or that it could be several.</summary>
    public static string About(IReadOnlyList<IPage> pages) =>
        pages is [var only] ? $"{only.Title}, {Label(only)}" : $"Could be {pages.Count} pages: {string.Join(", ", pages.Select(p => p.Title))}";

    /// <summary>What a page is, such as "NPC" or "Stat block".</summary>
    public static string Label(IPage page) => page switch { CampaignThread t => ThreadType.Label(t.Type), Entry e => EntryKind.Label(e.Kind), Brainstorm => "Brainstorm", _ => "Session" };

    /// <summary>What the links in some text point at.</summary>
    internal static IEnumerable<string> Targets(string text) => FindPlain(text).Select(l => l.Target);

    private static void Lead(WikiLink l, IReadOnlyList<IPage> found, Func<string, IReadOnlyList<IPage>, string> url, Func<IPage, string?>? style)
    {
        (l.Url, l.Class) = (url(l.Target, found), Class(found));
        if (found.Count == 1 && style?.Invoke(found[0]) is { } own) (l.Class, l.Style) = (l.Class + " tinted", own);
    }

    public static string Class(IReadOnlyList<IPage> found) => found.Count switch { 0 => "wiki missing", 1 => "wiki", _ => "wiki unclear" };

    /// <summary>Splits a line of plain text around its links. Target is null for the parts between them.</summary>
    public static IEnumerable<(string Text, string? Target)> Parts(string? text)
    {
        text ??= "";
        var at = 0;
        foreach (var l in FindPlain(text))
        {
            if (l.Start > at) yield return (text[at..l.Start], null);
            yield return (l.Shown ?? l.Target, l.Target);
            at = l.Start + l.Length;
        }
        if (at < text.Length) yield return (text[at..], null);
    }

    private readonly record struct Found(int Start, int Length, string Target, string? Shown);

    // Read as Markdown, so an example inside a code block isn't a link.
    private static IEnumerable<Found> Find(string markdown) => !markdown.Contains("[[") ? []
        : Read(markdown).Descendants<WikiLink>().Select(l => new Found(l.Span.Start, l.Span.Length, l.Target, l.Shown)).ToList();

    private static IEnumerable<Found> FindPlain(string? text) =>
        Pattern().Matches(text ?? "").Where(m => m.Groups[1].Value.Trim().Length > 0).Select(m => new Found(m.Index, m.Length, m.Groups[1].Value.Trim(), Shown(m)));

    private static string? Shown(Match m) => m.Groups[2].Value.Trim() is { Length: > 0 } s ? s : null;

    private static string LineAt(string text, int at)
    {
        var start = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        var end = text.IndexOf('\n', at);
        return text[start..(end < 0 ? text.Length : end)].Trim().TrimStart('#', '>', '-', '*', ' ');
    }

    private sealed class WikiLink : LeafInline
    {
        public string Target = "", Url = "", Class = "";
        public string? Shown, Style;
        /// <summary>The page needs to know where in the file it is.</summary>
        public bool Placed;
    }

    private sealed class MentionInline : LeafInline
    {
        public string Text = "", Url = "", About = "";
        public string? Style;
        /// <summary>Where it is in the file, if that is known.</summary>
        public int? At;
    }

    private sealed class LinkExtension : IMarkdownExtension
    {
        public void Setup(MarkdownPipelineBuilder pipeline) => pipeline.InlineParsers.InsertBefore<LinkInlineParser>(new Parser());

        public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
        {
            if (renderer is HtmlRenderer html) html.ObjectRenderers.InsertRange(0, [new Renderer(), new MentionRenderer()]);
        }
    }

    private sealed class Parser : InlineParser
    {
        public Parser() => OpeningCharacters = ['['];

        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            if (slice.PeekChar() != '[') return false;
            var m = Pattern().Match(slice.Text, slice.Start, slice.End - slice.Start + 1);
            if (!m.Success || m.Index != slice.Start || m.Groups[1].Value.Trim().Length == 0) return false;
            var start = processor.GetSourcePosition(slice.Start, out var line, out var column);
            processor.Inline = new WikiLink
            {
                Target = m.Groups[1].Value.Trim(), Shown = Links.Shown(m),
                Span = new(start, start + m.Length - 1), Line = line, Column = column,
            };
            slice.Start += m.Length;
            return true;
        }
    }

    private sealed class Renderer : HtmlObjectRenderer<WikiLink>
    {
        protected override void Write(HtmlRenderer html, WikiLink l)
        {
            // Without an address it is only a name, such as at the table.
            var tag = l.Url.Length > 0 ? "a" : "span";
            html.Write(l.Placed ? $"<{tag} data-at=\"{l.Span.Start}\" data-len=\"{l.Span.Length}\" class=\"" : $"<{tag} class=\"").Write(l.Class);
            if (l.Style is not null) html.Write("\" style=\"").WriteEscape(l.Style);
            if (l.Url.Length > 0) html.Write("\" href=\"").WriteEscapeUrl(l.Url);
            html.Write("\">").WriteEscape(l.Shown ?? l.Target).Write($"</{tag}>");
        }
    }

    private sealed class MentionRenderer : HtmlObjectRenderer<MentionInline>
    {
        protected override void Write(HtmlRenderer html, MentionInline m)
        {
            var tag = m.Url.Length > 0 ? "a" : "span";
            // Not draggable, so text can still be selected starting from a name.
            html.Write($"<{tag} class=\"mention{(m.Style is null ? "" : " tinted")}\" draggable=\"false\" title=\"").WriteEscape(m.About).Write("\"");
            if (m.Style is not null) html.Write(" style=\"").WriteEscape(m.Style).Write("\"");
            if (m.At is { } at) html.Write($" data-at=\"{at}\"");
            if (m.Url.Length > 0) html.Write(" href=\"").WriteEscapeUrl(m.Url).Write("\"");
            html.Write(">").WriteEscape(m.Text).Write($"</{tag}>");
        }
    }
}
