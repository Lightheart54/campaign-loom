using System.Drawing;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using CampaignLoom.Components;

namespace CampaignLoom.Campaigns;

/// <summary>
/// Decides what HTML in an entry may do. A campaign can come from someone else, so nothing the entry says is copied to the
/// page: each tag is read, and a new one is written from the lists below. There are no scripts, nothing is loaded from the
/// internet, and nothing reaches outside the entry.
/// </summary>
public static partial class Markup
{
    /// <summary>The ready-made looks an entry can use as a class. app.css draws them. Any other class is left out, because it could be one of the app's own.</summary>
    public static readonly IReadOnlySet<string> Looks = new HashSet<string> { "stat-block", "item-card", "read-aloud" };

    private static readonly HashSet<string> Shown = [.. Names("""
        div p br hr h1 h2 h3 h4 h5 h6 span strong b em i u s del ins sub sup small mark code pre kbd blockquote q cite abbr
        ul ol li dl dt dd table caption colgroup col thead tbody tfoot tr th td figure figcaption img a details summary
        """)];

    // The app has its own rules for some of these, so in an entry they are plain boxes.
    private static readonly HashSet<string> Boxes = [.. Names("section article aside header footer main nav center fieldset address")];

    /// <summary>Tags whose words are kept but which do nothing themselves.</summary>
    private static readonly HashSet<string> Ignored = [.. Names("html body font big tt strike form label legend button input select option optgroup textarea wbr picture source time link meta base")];

    /// <summary>What is left out with everything inside it, and what is said instead.</summary>
    private static readonly Dictionary<string, string> LeftOut = new()
    {
        ["script"] = "A script was left out", ["style"] = "Page styles were left out", ["svg"] = "A drawing was left out", ["math"] = "A formula was left out",
        ["iframe"] = "Another page was left out", ["object"] = "Another page was left out", ["embed"] = "Another page was left out",
        ["video"] = "A video was left out", ["audio"] = "A sound was left out", ["canvas"] = "A drawing was left out", ["head"] = "", ["title"] = "", ["template"] = "", ["noscript"] = "",
    };

    private static readonly HashSet<string> Alone = ["br", "hr", "img", "col"];
    private static readonly string[] Around = [.. Shown.Except(Names("span strong b em i u s del ins sub sup small mark code kbd q cite abbr a br img")), .. Boxes, .. LeftOut.Keys, "html", "body", "form"];

    private static string[] Names(string list) => list.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>True for a tag that HTML has. Anything else in angle brackets, such as "&lt;DC 15&gt;", is only text.</summary>
    public static bool IsTag(string name) => name.ToLowerInvariant() is var n && (Shown.Contains(n) || Boxes.Contains(n) || Ignored.Contains(n) || LeftOut.ContainsKey(n));

    /// <summary>True for a tag that makes a block of its own, not part of a line.</summary>
    public static bool IsBlock(string name) => Around.Contains(name.ToLowerInvariant());

    /// <summary>What to say in place of a tag that is left out together with what is in it. Null if this tag isn't.</summary>
    public static string? Instead(string name) => LeftOut.GetValueOrDefault(name.ToLowerInvariant());

    public static bool HasEnd(string name) => !Alone.Contains(name.ToLowerInvariant());

    /// <summary>One piece of HTML: a comment, or a tag with its name.</summary>
    [GeneratedRegex("""<(?:!--.*?-->|[?!](?!--)[^>]*>|(?<end>/?)(?<name>[A-Za-z][A-Za-z0-9-]*)(?<more>(?>(?:\s+[^\s"'<>/=]+(?:\s*=\s*(?:"[^"]*"|'[^']*'|[^\s"'=<>`]+))?)*))\s*/?>)""", RegexOptions.Singleline)]
    public static partial Regex Tag();

    [GeneratedRegex("""([^\s"'<>/=]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+)))?""")]
    private static partial Regex Attribute();

    /// <summary>
    /// Writes one tag again from what is allowed. Kept for a whole entry, because whether a color can be read depends on the
    /// background around it.
    /// </summary>
    public sealed class Writer(Campaign c, IReadOnlyCollection<string>? behind)
    {
        private readonly Stack<(string Name, string? Ground)> open = [];

        public string Write(Match tag, string? also = null)
        {
            var name = tag.Groups["name"].Value.ToLowerInvariant();
            if (Boxes.Contains(name)) name = "div";
            if (!Shown.Contains(name)) return "";
            if (tag.Groups["end"].Length > 0)
            {
                if (open.Any(o => o.Name == name)) while (open.Pop().Name != name) { }
                return Alone.Contains(name) ? "" : $"</{name}>";
            }

            var given = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match a in Attribute().Matches(tag.Groups["more"].Value))
                given.TryAdd(a.Groups[1].Value, WebUtility.HtmlDecode(a.Groups[2].Value + a.Groups[3].Value + a.Groups[4].Value));

            if (name == "img") return Picture(c, given.GetValueOrDefault("src"), given.GetValueOrDefault("alt"), given.GetValueOrDefault("title"), Size("width"), Size("height"));

            var b = new StringBuilder("<").Append(name);
            var classes = (given.GetValueOrDefault("class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(Looks.Contains).ToList();
            if (also is not null) classes.Add(also);
            var ground = open.Count > 0 ? open.Peek().Ground : null;
            // A ready-made look has a background of its own, from the theme.
            if (classes.Any(Looks.Contains)) ground = null;
            var (style, own) = Style(given.GetValueOrDefault("style"), ground);
            if (own is not null) (ground, classes) = (own, [.. classes, "own-ground"]);
            if (classes.Count > 0) Add("class", string.Join(" ", classes));
            if (style.Length > 0) Add("style", style);

            foreach (var key in (string[])["title", "lang"]) if (given.TryGetValue(key, out var text) && text.Length > 0) Add(key, text);
            if (name is "td" or "th") foreach (var key in (string[])["colspan", "rowspan"]) if (Size(key) is { } n) Add(key, n);
            if (name is "ol" && Size("start") is { } first) Add("start", first);
            if (name is "details" && given.ContainsKey("open")) Add("open", "");
            if (name is "td" or "th" or "tr" or "p" or "div" && given.GetValueOrDefault("align")?.ToLowerInvariant() is "left" or "center" or "right" && style.Length == 0)
                Add("style", $"text-align:{given["align"].ToLowerInvariant()}");
            if (name is "a" && Address(given.GetValueOrDefault("href")) is { } to) b.Append(Lead(to));

            if (!Alone.Contains(name)) open.Push((name, ground));
            return b.Append('>').ToString();

            void Add(string key, string value) => b.Append($" {key}=\"{WebUtility.HtmlEncode(value)}\"");
            string? Size(string key) => given.TryGetValue(key, out var n) && int.TryParse(n.Replace("px", ""), out var size) && size is > 0 and < 5000 ? size.ToString() : null;
        }

        /// <summary>The parts of a style that stay inside the entry. Ground is the background it sets, if that isn't the theme's.</summary>
        private (string Style, string? Ground) Style(string? style, string? ground)
        {
            if (string.IsNullOrWhiteSpace(style)) return ("", null);
            var kept = new List<string>();
            string? own = null, text = null;
            foreach (var part in style.Split(';'))
            {
                var at = part.IndexOf(':');
                if (at < 0) continue;
                var (key, value) = (part[..at].Trim().ToLowerInvariant(), Important().Replace(part[(at + 1)..], "").Trim());
                if (key == "color") text = value;
                else if (key is "background" or "background-color")
                {
                    if (ThemeGround().IsMatch(value)) (own, _) = (null, Keep("background-color", value));
                    else if (behind is not null && Hex(value) is { } hex) (own, _) = (hex, Keep("background-color", hex));
                }
                else if (Properties().IsMatch(key) && Fits(key, value)) Keep(key, value);
            }
            var under = own ?? ground;
            if (text is not null && ThemeText().IsMatch(text)) { if (under is null) Keep("color", text); }
            else if (text is not null && behind is not null && Hex(text) is { } ink) Keep("color", Shade.Readable(ink, under is null ? behind : [under]));
            else if (own is not null) Keep("color", Shade.On(own));
            return (string.Join(";", kept), own);

            bool Keep(string key, string value) { kept.Add($"{key}:{value}"); return true; }
        }
    }

    [GeneratedRegex(@"\s*!\s*important\s*$", RegexOptions.IgnoreCase)] private static partial Regex Important();
    [GeneratedRegex(@"^var\(--(text|quiet|accent|warning|problem|idea|prepped|working|canon)\)$")] private static partial Regex ThemeText();
    [GeneratedRegex(@"^var\(--(bg|panel|raised|soft|(accent|warning|problem|idea|prepped|working|canon)-soft)\)$")] private static partial Regex ThemeGround();

    // Nothing here can move an entry's content over the rest of the app, or hide it.
    [GeneratedRegex("""
        ^(border(-(top|right|bottom|left))?(-(color|style|width))?|border-(radius|collapse|spacing)|padding(-(top|right|bottom|left))?|margin(-(top|right|bottom|left))?
        |(min-|max-)?width|font(-(family|size|weight|style|variant))?|text-(align|transform|decoration|indent)|letter-spacing|line-height|white-space|vertical-align
        |list-style(-type)?|display|gap|row-gap|column-gap|columns|column-(count|width)|break-inside|grid-(template-columns|column|row)|flex(-(wrap|direction|grow|basis))?|justify-content|align-items|float|clear)$
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Properties();

    [GeneratedRegex("""^[\w\s#%.,/()"'-]{1,200}$""")] private static partial Regex Plain();
    [GeneratedRegex(@"([\w-]*)\(([^()]*)")] private static partial Regex Call();
    [GeneratedRegex(@"(^|[\s,(])-[\d.]")] private static partial Regex Negative();
    [GeneratedRegex("^(block|inline|inline-block|grid|inline-grid|flex|inline-flex|table|table-row|table-cell|list-item)$")] private static partial Regex Displays();

    private static bool Fits(string key, string value) =>
        Plain().IsMatch(value) && !Negative().IsMatch(value) && (key != "display" || Displays().IsMatch(value))
        && value.Count(ch => ch == '"') % 2 == 0 && value.Count(ch => ch == '\'') % 2 == 0 && value.Count(ch => ch == '(') == value.Count(ch => ch == ')')
        && Call().Matches(value).All(m => m.Groups[1].Value is "repeat" or "minmax" or "rgb" || m.Groups[1].Value == "var" && (ThemeText().IsMatch($"var({m.Groups[2].Value})") || m.Groups[2].Value == "--line"));

    /// <summary>A color as #rrggbb, from a name, a hex color or rgb(). Null for anything else, and for one that is see-through.</summary>
    private static string? Hex(string color)
    {
        if (color.StartsWith('#')) return Shade.Clean(color);
        if (Rgb().Match(color) is { Success: true } m) return "#" + string.Concat(Enumerable.Range(1, 3).Select(n => Math.Min(255, int.Parse(m.Groups[n].Value)).ToString("x2")));
        var known = Color.FromName(color);
        return known is { IsKnownColor: true, IsSystemColor: false, A: 255 } ? $"#{known.R:x2}{known.G:x2}{known.B:x2}" : null;
    }

    [GeneratedRegex(@"^rgb\(\s*(\d{1,3})[\s,]+(\d{1,3})[\s,]+(\d{1,3})\s*\)$")] private static partial Regex Rgb();

    /// <summary>Where a link may lead: a web page, an email address or a page of the app. Null for the rest, such as a script.</summary>
    public static string? Address(string? url)
    {
        url = url?.Trim();
        if (string.IsNullOrEmpty(url) || url.Any(char.IsControl) || url.Contains('\\')) return null;
        if (url[0] == '/') return url.StartsWith("//") ? null : url;
        return IsOutside(url) || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? url : null;
    }

    private static bool IsOutside(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && url!.StartsWith("http", StringComparison.OrdinalIgnoreCase);

    /// <summary>The attributes for a link. One that leaves the app opens beside it, and doesn't say where the GM came from.</summary>
    public static string Lead(string address) =>
        $" href=\"{WebUtility.HtmlEncode(address)}\"" + (address[0] == '/' ? "" : " target=\"_blank\" rel=\"noopener noreferrer\"");

    /// <summary>A picture from the campaign's own folder. One from the internet becomes a link, so nobody learns that the entry was opened.</summary>
    public static string Picture(Campaign c, string? url, string? alt, string? title = null, string? width = null, string? height = null)
    {
        var words = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(alt) ? "" : alt.Trim());
        if (url?.StartsWith("images/") == true || url is not null && Inside().IsMatch(url))
        {
            var from = url.StartsWith("images/") ? $"{Campaigns.Address.Root}/image/{Uri.EscapeDataString(c.Slug)}/{Uri.EscapeDataString(Uri.UnescapeDataString(url["images/".Length..]))}" : url;
            return $"<img src=\"{from}\" alt=\"{words}\"{Extra("title", title)}{Extra("width", width)}{Extra("height", height)}>";
        }
        return IsOutside(url) ? $"<a class=\"left-out\"{Lead(url!)}>Picture on {WebUtility.HtmlEncode(new Uri(url!).Host)}{(words.Length > 0 ? $": {words}" : "")}</a>"
            : words.Length > 0 ? words : "<span class=\"left-out\">A picture that isn't in the campaign</span>";

        static string Extra(string key, string? value) => string.IsNullOrEmpty(value) ? "" : $" {key}=\"{WebUtility.HtmlEncode(value)}\"";
    }

    [GeneratedRegex(@"^data:image/(png|jpeg|gif|webp);base64,[A-Za-z0-9+/=]+$")] private static partial Regex Inside();
}
