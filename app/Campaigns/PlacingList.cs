using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CampaignLoom.Campaigns;

/// <summary>What to do about something the campaign already says.</summary>
public static class Clash
{
    /// <summary>It is the same thing, so nothing new is made and the words only point there.</summary>
    public const string Same = "same";
    public const string Replace = "replace", Both = "both";
}

/// <summary>One thing waiting for its place. It is no part of the campaign until the GM accepts it.</summary>
public class Placing
{
    public int Number { get; set; }
    /// <summary>The entry its words are in, those words as the file has them, and where they were when it was added.</summary>
    public string Part { get; set; } = "";
    public string Words { get; set; } = "";
    public int At { get; set; }
    /// <summary>What the new entry will say.</summary>
    public string Text { get; set; } = "";
    /// <summary>The keys of the pages it goes on, or the ids of new ones. The first will be its home.</summary>
    public List<string> On { get; set; } = [];
    public string State { get; set; } = FactState.Idea;
    public string? Kind { get; set; }
    public string? Title { get; set; }
    /// <summary>The entry it is close to, or clashes with.</summary>
    public string? Existing { get; set; }
    public string Choice { get; set; } = Clash.Both;
    /// <summary>Why Claude thinks it clashes.</summary>
    public string? Reason { get; set; }
    /// <summary>Claude put it on the list, and not the GM.</summary>
    public bool Suggested { get; set; }
    public bool Skipped { get; set; }
}

/// <summary>A page that is made once something is accepted for it.</summary>
public class NewPage
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Type { get; set; } = ThreadType.Npc;
}

/// <summary>
/// A list of things that were said and wait for their place. Nothing on it is part of the campaign until the GM accepts it. It is kept on this PC,
/// in .studio, so leaving the page loses nothing.
/// </summary>
public abstract partial class PlacingList<T> where T : Placing
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public List<T> Things { get; set; } = [];
    public List<NewPage> Pages { get; set; } = [];
    public int Last { get; set; }

    [JsonIgnore] public IEnumerable<T> Waiting => Things.Where(t => !t.Skipped);

    protected static TList Read<TList>(string path) where TList : PlacingList<T>, new()
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<TList>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    protected void Write(Campaign c, string path)
    {
        if (!Directory.Exists(c.Folder)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CampaignStore.Write(path, JsonSerializer.Serialize(this, GetType(), Json));
    }

    /// <summary>The pages something can go on.</summary>
    public static IEnumerable<CampaignThread> Choices(Campaign c) => c.Threads.Where(t => t.Type != ThreadType.Taste).OrderBy(t => t.Title);

    public static Entry? ExistingFor(Campaign c, Placing t) => t.Existing is null ? null : c.Entries.FirstOrDefault(e => e.Id == t.Existing && e.State is not null and not FactState.Retired);

    /// <summary>Puts it on one more page.</summary>
    public static void Put(Placing t, string page) { if (page.Length > 0 && !t.On.Contains(page)) t.On.Add(page); }

    /// <summary>Puts it on a page that doesn't exist yet, or on the one that already has that name.</summary>
    public void PutNew(Campaign c, Placing t, string title, string type)
    {
        if (title.Trim().Length > 0) Put(t, PageNamed(c, title.Trim(), type));
    }

    /// <summary>The key of the page with this name, or the id of a new one.</summary>
    protected string PageNamed(Campaign c, string title, string type)
    {
        if (Choices(c).FirstOrDefault(t => t.Names.Any(n => n.Equals(title, StringComparison.OrdinalIgnoreCase))) is { } there) return there.Key;
        if (Pages.FirstOrDefault(p => p.Title.Equals(title, StringComparison.OrdinalIgnoreCase)) is { } waiting) return waiting.Id;
        Pages.Add(new() { Id = $"new:{title}", Title = title, Type = type });
        return Pages[^1].Id;
    }

    /// <summary>Puts it on the pages its words name. One that isn't made yet can be named too.</summary>
    protected void PutNamed(Campaign c, Placing t)
    {
        foreach (var page in Mentions.InParts(c, [new() { Text = t.Text }]).OfType<CampaignThread>().Where(p => p.Type != ThreadType.Taste)) Put(t, page.Key);
        foreach (var page in Pages.Where(p => Regex.IsMatch(Links.Said(t.Text), $@"(?<!\w){Regex.Escape(p.Title)}(?!\w)"))) Put(t, page.Id);
    }

    /// <summary>The pages it goes on. Those in Fresh are made here, and have no file yet.</summary>
    protected (List<CampaignThread> On, List<CampaignThread> Fresh) PagesOf(Campaign c, Placing t)
    {
        var fresh = new List<CampaignThread>();
        var on = new List<CampaignThread>();
        foreach (var key in t.On)
        {
            var page = Choices(c).FirstOrDefault(p => p.Key == key);
            if (page is null && Pages.FirstOrDefault(p => p.Id == key) is { } wanted)
            {
                // It may have been made by hand in the meantime.
                page = Choices(c).FirstOrDefault(p => p.Title.Equals(wanted.Title, StringComparison.OrdinalIgnoreCase));
                if (page is null) { page = ThreadEditor.New(c, wanted.Type, wanted.Title); c.Threads.Add(page); fresh.Add(page); }
            }
            if (page is not null && !on.Contains(page)) on.Add(page);
        }
        return (on, fresh);
    }

    /// <summary>Takes something off the list after it was saved. What else was waiting for a page it made goes on that page.</summary>
    protected void TakeOff(Campaign c, T t)
    {
        Things.Remove(t);
        foreach (var page in Pages.ToList())
        {
            if (Choices(c).FirstOrDefault(p => p.Title.Equals(page.Title, StringComparison.OrdinalIgnoreCase)) is { } made)
            {
                foreach (var other in Things.Append(t))
                    if (other.On.IndexOf(page.Id) is >= 0 and var at) other.On[at] = made.Key;
                Pages.Remove(page);
            }
            else if (!Things.Any(o => o.On.Contains(page.Id))) Pages.Remove(page);
        }
    }

    /// <summary>Where the words of a thing are now. Null if they were changed or taken since. Claude may quote them without their formatting.</summary>
    public static (int Start, int End)? Find(Entry part, Placing t)
    {
        if (t.Words.Length == 0) return null;
        var taken = Links.TakenIn(part.Text);
        var found = new List<(int Start, int End)>();
        for (var at = part.Text.IndexOf(t.Words, StringComparison.Ordinal); at >= 0; at = part.Text.IndexOf(t.Words, at + 1, StringComparison.Ordinal)) found.Add((at, at + t.Words.Length));
        if (found.Count == 0 && Word().Matches(t.Words) is { Count: > 0 } words)
            found = Regex.Matches(part.Text, $@"(?<![\p{{L}}\p{{N}}]){string.Join(@"[^\p{L}\p{N}]+", words.Select(w => Regex.Escape(w.Value)))}(?![\p{{L}}\p{{N}}])[.!?]?", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))
                .Select(m => (m.Index, m.Index + m.Length)).ToList();
        return found.Where(r => !taken.Any(x => r.Start < x.Start + x.Length && r.End > x.Start)).OrderBy(r => Math.Abs(r.Start - t.At)).Select(r => ((int, int)?)r).FirstOrDefault();
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Word();

    /// <summary>The passages of a part that are on the list.</summary>
    public IReadOnlyList<Links.Mark> Marks(Entry part) => Waiting.Where(t => t.Part == part.Id).Select(t => (t.Number, At: Find(part, t))).Where(t => t.At is not null)
        .Select(t => new Links.Mark(t.At!.Value.Start, t.At.Value.End, t.Number)).ToList();
}
