namespace CampaignLoom.Campaigns;

/// <summary>
/// The pages an entry shows on. The first one in <see cref="Entry.On"/> is its home, which is the page it is saved with. The others are
/// threads that show the same entry in full, so it is only ever changed in one place.
/// </summary>
public static class EntryPages
{
    /// <summary>True for a session or a brainstorm. Things are only written there, so an idea, prep or canon has to be on a thread.</summary>
    public static bool OnlyWords(IPage? page) => page is Session or Brainstorm;

    /// <summary>The page the entry is saved with, or <see cref="Unplaced"/>. Null once the entry is no longer in the campaign.</summary>
    public static IPage? Home(Campaign c, Entry e) => c.Pages.Append(c.Unplaced).FirstOrDefault(p => p.Entries.Contains(e));

    /// <summary>Its home first, then the other threads that show it. A page that the campaign doesn't have is left out.</summary>
    public static IReadOnlyList<IPage> Of(Campaign c, Entry e)
    {
        var home = Home(c, e);
        return (home is null or Unplaced ? [] : new[] { home }).Concat(e.On.Select(k => c.Threads.FirstOrDefault(t => t.Key == k)).OfType<IPage>()).Distinct().ToList();
    }

    /// <summary>True if the page shows the entry. A session or brainstorm shows only what was written there.</summary>
    public static bool Shows(IPage page, Entry e) => page is CampaignThread && e.On.Contains(page.Key) || page.Entries.Contains(e);

    /// <summary>Everything a page shows: its own entries, then those that live on another page.</summary>
    public static IReadOnlyList<Entry> On(Campaign c, IPage page) =>
        page is CampaignThread ? page.Entries.Concat(c.Entries.Where(e => e.On.Contains(page.Key))).Distinct().ToList() : page.Entries;

    /// <summary>The live entries that both pages show.</summary>
    public static IEnumerable<Entry> Shared(Campaign c, IPage a, IPage b) => On(c, a).Where(e => e.State != FactState.Retired && Shows(b, e));

    /// <summary>Notes on what the table enjoys are about the players, so nothing about the world goes there, or the other way round.</summary>
    public static bool CanMove(Campaign c, Entry e) => Home(c, e) is not (null or CampaignThread { Type: ThreadType.Taste });

    /// <summary>The threads it could be shown on as well.</summary>
    public static IEnumerable<CampaignThread> Choices(Campaign c, Entry e) =>
        !CanMove(c, e) ? [] : c.Threads.Where(t => t.Type != ThreadType.Taste && !Shows(t, e)).OrderBy(t => t.Title);

    /// <summary>The threads its words name, or link to, that don't show it yet. It compares names only, and Claude has no part in it.</summary>
    public static IReadOnlyList<CampaignThread> Named(Campaign c, Entry e)
    {
        var text = e.State is null ? Links.Remaining(e.Text) : e.Text;
        var linked = Links.Parts(text).Where(p => p.Target is not null).Select(p => Links.Resolve(c, p.Target!)).Where(f => f.Count == 1).Select(f => f[0]);
        var said = Mentions.In(c, string.Concat(Links.Parts(text).Select(p => p.Target is null ? p.Text : " | "))).Where(m => m.Pages.Count == 1).Select(m => m.Pages[0]);
        return linked.Concat(said).OfType<CampaignThread>().Distinct().Intersect(Choices(c, e)).ToList();
    }

    /// <summary>Shows the entry on one more thread. Returns the page to save, or null if nothing changed.</summary>
    public static IPage? Put(Campaign c, Entry e, CampaignThread t)
    {
        if (Shows(t, e) || t.Type == ThreadType.Taste || !CanMove(c, e)) return null;
        var home = Home(c, e)!;
        if (home is Unplaced)
        {
            e.On = [t.Key];
            home.Entries.Remove(e);
            t.Entries.Add(e);
            return t;
        }
        if (e.On.Count == 0) e.On.Add(home.Key);
        e.On.Add(t.Key);
        return home;
    }

    public static bool CanTakeOff(Campaign c, Entry e) => Of(c, e).Count is var n && (n > 1 || n == 1 && e.Kind is not null);

    /// <summary>
    /// Takes the entry off a page. If that was its home, the next thread becomes its home. Returns the page to save, or null if nothing
    /// changed, because only an entry with a kind can be left without a page.
    /// </summary>
    public static IPage? TakeOff(Campaign c, Entry e, IPage page)
    {
        var pages = Of(c, e);
        if (!CanTakeOff(c, e) || !pages.Contains(page)) return null;
        if (pages.Count == 1)
        {
            e.On.Clear();
            page.Entries.Remove(e);
            c.Unplaced.Entries.Add(e);
            return c.Unplaced;
        }
        e.On.RemoveAll(k => k == page.Key);
        if (page != pages[0]) return pages[0];
        var next = pages[1];
        e.On.Remove(next.Key);
        e.On.Insert(0, next.Key);
        page.Entries.Remove(e);
        next.Entries.Add(e);
        return next;
    }
}
