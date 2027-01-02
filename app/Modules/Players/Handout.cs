using System.Net;
using System.Security.Cryptography;
using System.Text;
using CampaignLoom.Campaigns;

namespace CampaignLoom.Modules.Players;

/// <summary>What players get of an entry: its words with plain formatting, and its pictures. Nothing else from the campaign goes along.</summary>
public sealed record Handout(string Id, string Html, IReadOnlyList<string> Pictures)
{
    /// <param name="c">Its campaign.</param>
    /// <param name="e">The entry.</param>
    /// <param name="words">What the GM wants to say instead, only for the players.</param>
    public static Handout Of(Campaign c, Entry e, string? words = null) => Of(c, e.Id, words ?? Links.Remaining(e.Text));

    public static Handout Of(Campaign c, string id, string words)
    {
        var pictures = new List<string>();
        // The page says more than its words do: where a link leads, or what a marked name is. Only the names of the tags are kept, so none of that can go along.
        var html = Markup.Tag().Replace(Links.Html(c, words, (_, _) => ""), m =>
        {
            var name = m.Groups["name"].Value.ToLowerInvariant();
            if (name.Length == 0) return "";
            if (name == "img")
            {
                if (Attribute(m.Value, "src") is { } src && (src.StartsWith('/') || src.StartsWith("data:"))) pictures.Add(src);
                return "";
            }
            if (name is "a" or "span" or "button") return "";
            if (m.Groups["end"].Length > 0) return $"</{name}>";
            var look = (Attribute(m.Value, "class") ?? "").Split(' ').Where(Markup.Looks.Contains).ToList();
            return look.Count > 0 ? $"<{name} class=\"{string.Join(' ', look)}\">" : $"<{name}>";
        });
        // The file name can give something away, so the phone gets a code for it.
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{c.Slug}/{id}")))[..16], html.Trim(), pictures.Distinct().ToList());
    }

    private static string? Attribute(string tag, string name)
    {
        var at = tag.IndexOf($" {name}=\"", StringComparison.Ordinal);
        if (at < 0) return null;
        at += name.Length + 3;
        return tag.IndexOf('"', at) is >= 0 and var end ? WebUtility.HtmlDecode(tag[at..end]) : null;
    }
}
