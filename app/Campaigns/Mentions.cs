using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace CampaignLoom.Campaigns;

/// <summary>A name found in plain text. Pages is longer than one if several have that name.</summary>
public record Mention(int Start, int Length, IReadOnlyList<IPage> Pages);

/// <summary>
/// Finds the names of existing pages in text nobody linked, so the GM can see when one is used, on purpose or not. It
/// only compares words. A name is a title, an alias, or the first name of a character if nobody else has it.
/// </summary>
public static class Mentions
{
    private sealed record Finder(string Made, Dictionary<string, List<IPage>> Names, Regex? Pattern);

    private static readonly ConditionalWeakTable<Campaign, Finder> Finders = [];

    /// <summary>Words before a name that don't say who it is.</summary>
    private static readonly HashSet<string> Titles = new(StringComparer.OrdinalIgnoreCase)
    {
        "The", "A", "An", "Old", "Young", "Elder", "Lord", "Lady", "Sir", "Dame", "King", "Queen", "Prince", "Princess", "Duke", "Duchess", "Count", "Countess",
        "Baron", "Baroness", "Emperor", "Empress", "Captain", "General", "Commander", "Sergeant", "Father", "Mother", "Brother", "Sister", "Uncle", "Aunt",
        "Master", "Mistress", "Doctor", "Dr", "Mr", "Mrs", "Ms", "Miss", "Professor", "Saint", "High", "Big", "Little", "Mad", "Black", "White", "Red", "Of",
    };

    /// <summary>The names in a text, in order. A page's own names aren't pointed out on that page.</summary>
    public static IReadOnlyList<Mention> In(Campaign c, string? text, IPage? except = null)
    {
        if (string.IsNullOrWhiteSpace(text) || For(c) is not { Pattern: { } pattern } finder) return [];
        return pattern.Matches(text).Where(m => Fits(finder, m)).Select(m => new Mention(m.Index, m.Length, finder.Names[m.Value]))
            .Where(m => !m.Pages.Contains(except)).ToList();

        // A character called Hope isn't meant by "hope", so a capital in the name has to be there.
        static bool Fits(Finder finder, Match m) => char.IsUpper(m.Value[0]) || finder.Names.Keys.First(k => k.Equals(m.Value, StringComparison.OrdinalIgnoreCase)) is var name && !char.IsUpper(name[0]);
    }

    /// <summary>The pages these parts link to or name, in that order.</summary>
    public static IEnumerable<IPage> InParts(Campaign c, IEnumerable<Entry> parts) => parts.SelectMany(e =>
    {
        var parts = Links.Parts(Links.Remaining(e.Text)).ToList();
        return parts.SelectMany(p => p.Target is null ? In(c, p.Text).Where(m => m.Pages.Count == 1).Select(m => m.Pages[0]) : Links.Resolve(c, p.Target) is [var only] ? [only] : []);
    }).Distinct();

    /// <summary>Every name that is looked for, with its pages.</summary>
    public static IEnumerable<(string Name, IReadOnlyList<IPage> Pages)> Names(Campaign c, IPage? except = null) =>
        For(c).Names.Where(n => except is null || !n.Value.Contains(except)).Select(n => (n.Key, (IReadOnlyList<IPage>)n.Value));

    private static IEnumerable<IPage> Known(Campaign c) => c.Threads.Concat<IPage>(c.Named);

    private static Finder For(Campaign c)
    {
        // Worked out again when a page is added or renamed.
        var made = string.Join("\n", Known(c).Select(t => $"{t.Key}|{Links.Label(t)}|{string.Join("|", t.Names)}"));
        if (Finders.TryGetValue(c, out var old) && old.Made == made) return old;

        var names = new Dictionary<string, List<IPage>>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, IPage t)
        {
            if (name.Length < 3) return;
            if (!names.TryGetValue(name, out var pages)) names[name] = pages = [];
            if (!pages.Contains(t)) pages.Add(t);
        }
        foreach (var t in Known(c))
        foreach (var name in t.Names.Select(n => n?.Trim() ?? ""))
            Add(name.StartsWith("The ", StringComparison.OrdinalIgnoreCase) ? name[4..].Trim() : name, t);

        // A first name counts only if it leads to one page. Otherwise it would point at the wrong person.
        var firsts = c.Threads.Where(t => t.Type is ThreadType.Pc or ThreadType.Npc).Select(t => (Name: First(t.Title), Page: t))
            .Where(f => f.Name is not null).GroupBy(f => f.Name!, StringComparer.OrdinalIgnoreCase);
        foreach (var f in firsts.Where(g => g.Count() == 1 && !names.ContainsKey(g.Key)).ToList()) Add(f.Key, f.First().Page);

        var pattern = names.Count == 0 ? null : new Regex(
            $@"(?<![\p{{L}}\p{{N}}_])(?:{string.Join("|", names.Keys.OrderByDescending(n => n.Length).Select(Regex.Escape))})(?![\p{{L}}\p{{N}}_])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var finder = new Finder(made, names, pattern);
        Finders.AddOrUpdate(c, finder);
        return finder;
    }

    private static string? First(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length < 2 ? null : words.Select(w => w.Trim(',', '.', '"', '“', '”')).FirstOrDefault(w => w.Length > 2 && char.IsUpper(w[0]) && !Titles.Contains(w));
    }
}
