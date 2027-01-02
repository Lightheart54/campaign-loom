using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions.AtTheTable;

namespace CampaignLoom.Modules.Sessions.Planning;

/// <summary>
/// The items and creatures of a session, to read and change while planning it. Each thing has one or more texts. A text goes by the key of
/// its entry, or by the key of the page for the page's own notes.
/// </summary>
public static class SessionThings
{
    public static IReadOnlyList<IPage> In(Campaign c, Session s) =>
        Table.List(c, s, [ThreadType.Loot, ThreadType.StatBlock], [EntryKind.StatBlock]).Here.Where(Is).ToList();

    public static bool Is(IPage? p) => p is CampaignThread { Type: ThreadType.Loot or ThreadType.StatBlock } or Entry { Kind: EntryKind.StatBlock };

    public static string KindOf(IPage p) => p is CampaignThread { Type: ThreadType.Loot } ? ThreadType.Loot : EntryKind.StatBlock;

    /// <summary>What can be read and changed on it. An item with nothing on it has one empty text to start with.</summary>
    public static IReadOnlyList<string> Texts(Campaign c, IPage thing)
    {
        if (thing is Entry) return [thing.Key];
        var keys = EntryPages.On(c, thing).Where(e => e.State != FactState.Retired && (e.State is not null || e.Kind is not null)).Select(e => e.Key).ToList();
        if (keys.Count == 0 || !string.IsNullOrWhiteSpace(thing.Body)) keys.Add(thing.Key);
        return keys;
    }

    /// <summary>The item or creature that this text is on. Null if it is on something else, such as a character.</summary>
    public static IPage? Holding(Campaign c, string? text) => text is null ? null : c.Find(text) is { } page && Is(page) ? page
        : Entry(c, text) is { } e ? EntryPages.Of(c, e).FirstOrDefault(Is) : null;

    public static Entry? Entry(Campaign c, string text) => c.Entries.FirstOrDefault(e => e.Id == text);

    public static string Words(Campaign c, string text) => Entry(c, text)?.Text ?? c.Find(text)?.Body ?? "";

    public static bool CanChange(Campaign c, string text) => Entry(c, text) is { } e ? !e.Settled && e.State != FactState.Retired : Holding(c, text) is not null;

    /// <summary>Gives a text new words. Returns what has to be saved.</summary>
    public static IEnumerable<IPage> Change(Campaign c, string text, string? words, string source = "gm", string? ai = null)
    {
        words = words?.Trim() ?? "";
        if (words.Length == 0 || !CanChange(c, text)) return [];
        if (Entry(c, text) is { } e)
        {
            var change = ThreadEditor.Reword(c, EntryPages.Home(c, e)!, e, words);
            return [.. change.Threads, .. change.Sessions];
        }
        var page = Holding(c, text)!;
        // An item without a word gets its first ones as prep, and not as loose notes.
        if (page is CampaignThread { Type: ThreadType.Loot } && string.IsNullOrWhiteSpace(page.Body)) Campaigns.Entry.New(c, page, words, source, FactState.Prepped).Ai = ai;
        else page.Body = words;
        return [page];
    }

    /// <summary>Makes a change and saves what it touched. A page's own notes are only ever written by <see cref="CampaignStore.SaveNotes"/>.</summary>
    public static void Save(CampaignStore store, Campaign c, Session s, Func<Campaign, Session, IEnumerable<IPage>> change)
    {
        var notes = c.Threads.ToDictionary(t => t, t => t.Body);
        var pages = change(c, s).Append(s).Distinct().ToArray();
        foreach (var (page, was) in notes.Where(n => n.Key.Body != n.Value))
            if (store.SaveNotes(c, page, page.Body.TrimEnd() + "\n", was) is not null) throw new IOException($"The notes on {page.Title} just changed somewhere else.");
        store.Save(c, pages);
    }

    /// <summary>The GM uses a drafted change.</summary>
    public static IEnumerable<IPage> Use(Campaign c, Session s, ThingDraft d, string? ai)
    {
        if (d.Changes is null) return [PlanProposals.Use(c, s, d, ai)];
        s.SuggestedThings.Remove(d);
        return Change(c, d.Changes, d.Text, "claude", ai).ToList();
    }

    /// <summary>A new one of the GM's own, with nothing written on it yet. Returns what has to be saved with the session.</summary>
    public static IPage Create(Campaign c, Session s, string kind, string title)
    {
        if (kind == ThreadType.Loot)
        {
            var page = ThreadEditor.New(c, kind, title);
            c.Threads.Add(page);
            s.Things.Add(new() { Thread = page.Key });
            return page;
        }
        var block = Campaigns.Entry.New(c, c.Unplaced, "", "gm", null, title);
        block.Kind = EntryKind.StatBlock;
        s.Things.Add(new() { Thread = block.Key });
        return c.Unplaced;
    }

    /// <summary>Puts something the session has in one of its scenes. What was noted about it goes along.</summary>
    public static void Place(Campaign c, Session s, IPage thing, Scene scene)
    {
        var waiting = s.Things.FirstOrDefault(x => c.Find(x.Thread) == thing);
        if (scene.Cast.All(x => c.Find(x.Thread) != thing)) scene.Cast.Add(waiting ?? new() { Thread = thing.Key });
        if (waiting is not null) s.Things.Remove(waiting);
    }
}
