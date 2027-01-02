namespace CampaignLoom.Campaigns;

/// <summary>What the GM changed about what one chat can see.</summary>
public class ChatPicks
{
    /// <summary>Entries, threads and sessions the GM added. A thread or session brings everything live on it.</summary>
    public List<string> Added { get; set; } = [];
    /// <summary>Pages that came in because the GM named them. They bring what is settled or planned, and not what was only thought about.</summary>
    public List<string> Named { get; set; } = [];
    /// <summary>What the GM took out of what the chat starts with.</summary>
    public List<string> Hidden { get; set; } = [];
    /// <summary>The entry the chat is about, if it was started from one.</summary>
    public string? Focus { get; set; }
}

/// <summary>One thing a chat can see. Fixed ones are always there.</summary>
public record Piece(string Key, string Label, string Text, IPage? Page, Entry? Entry = null, bool Fixed = false);

/// <summary>Something the GM could add to a chat.</summary>
public record PieceOption(string Key, string Label, string Text, string From, IPage? Page = null);

/// <summary>
/// Works out what a chat can see. The list on the page and what Claude is told both come from here, so they can't
/// disagree. Retired facts are never in it unless the GM adds them.
/// </summary>
public static class ChatContext
{
    public const string Storm = "brainstorm", Names = "names", About = "thread", Note = "journal", Notes = "notes", Plan = "plan", Open = "open", AtHand = "at hand";

    /// <summary>A thread's own chat: that thread, what it is linked to, and what is said about it elsewhere.</summary>
    public static IReadOnlyList<Piece> For(Campaign c, CampaignThread thread, ChatPicks? picks = null)
    {
        var linked = ThreadEditor.Related(c, thread);
        var found = new List<Piece> { new(thread.Key, About, "This thread's name and summary", thread, Fixed: true) };
        if (Undecided(c).Count > 0) found.Add(new(Open, Open, "Questions you're leaving open", null, Fixed: true));

        found.AddRange(linked.Select(Description));
        bool Here(Entry e) => EntryPages.Shows(thread, e);
        bool Relevant(Entry e) => Here(e) || linked.Any(l => EntryPages.Shows(l, e)) || ThreadEditor.Mentions(thread, e.Text);
        foreach (var t in c.Threads.OrderByDescending(t => t == thread))
            found.AddRange(t.Entries.Where(e => e.State switch
            {
                FactState.Canon or FactState.Working => Relevant(e),
                FactState.Prepped => (Here(e) || EntryPages.Of(c, e).Any(p => p is CampaignThread { IsLive: true })) && Relevant(e),
                // Only this thread's own ideas and journal: the GM opened it to work on them.
                FactState.Idea or null => Here(e),
                _ => false,
            }).SelectMany(e => Of(e, Here(e) ? thread : t)));
        // Written in a session or a brainstorm, and shown here too.
        found.AddRange(c.Pages.Where(EntryPages.OnlyWords).SelectMany(s => s.Entries).Where(e => e.State is null && Here(e)).SelectMany(e => Of(e, thread)));
        // A stat block and such that this thread links to is part of what the GM is thinking about.
        found.AddRange(Links.All(c).Where(r => r.IsOn(thread) && r.Targets.Count == 1).Select(r => r.Targets[0]).OfType<Entry>().Distinct()
            .Where(e => e.State is null && !Here(e)).SelectMany(e => Of(e, EntryPages.Home(c, e)!)));
        found.AddRange(NotesOn(thread));

        var hidden = picks?.Hidden ?? [];
        return found.Where(p => p.Fixed || !hidden.Contains(p.Key)).Concat(Added(c, picks)).DistinctBy(Same).ToList();
    }

    /// <summary>Marks a page that was taken out with everything on it, also what is written there later.</summary>
    private const string Whole = "all:";

    /// <summary>True if the GM took the page out of a chat that goes from page to page.</summary>
    public static bool IsOut(ChatPicks? picks, IPage page) => picks?.Hidden.Contains(Whole + page.Key) == true;

    /// <summary>Takes a page and everything on it out of a chat that goes from page to page.</summary>
    public static void RemovePage(ChatPicks picks, IPage page, IEnumerable<Piece> pieces)
    {
        foreach (var key in pieces.Select(p => p.Key).Append(page.Key)) (_, _) = (picks.Added.Remove(key), picks.Named.Remove(key));
        if (!picks.Hidden.Contains(Whole + page.Key)) picks.Hidden.Add(Whole + page.Key);
    }

    /// <summary>Only what the GM added. A session step already has what it needs.</summary>
    public static IReadOnlyList<Piece> Added(Campaign c, ChatPicks? picks)
    {
        if (picks is null) return [];
        var found = new List<Piece>();
        foreach (var key in picks.Focus is null ? picks.Added : picks.Added.Prepend(picks.Focus))
        {
            foreach (var t in c.Threads)
            {
                if (t.Key == key) found.AddRange([Description(t), .. EntryPages.On(c, t).Where(e => e.State != FactState.Retired).SelectMany(e => Of(e, t)).Where(Kept), .. NotesOn(t).Where(Kept)]);
            }
            if (c.Brainstorms.FirstOrDefault(s => s.Key == key) is { } storm)
                found.AddRange([new(storm.Key, Storm, $"The brainstorm {storm.Title}", storm), .. storm.Parts().SelectMany(e => Of(e, storm)).Where(Kept)]);
            foreach (var p in c.Pages.Append(c.Unplaced)) found.AddRange(p.Entries.Where(e => e.Id == key).SelectMany(e => Of(e, p)));
            if (c.Sessions.FirstOrDefault(s => s.Key == key) is { } session)
                found.AddRange([new(session.Key, Plan, $"The plan for {session.Title}", session), .. session.Entries.Where(e => e.State != FactState.Retired).SelectMany(e => Of(e, session)).Where(Kept), .. NotesOn(session).Where(Kept)]);
        }
        foreach (var key in picks.Named.Where(Open)) found.AddRange(OfNamed(c, c.Find(key)).Where(Kept));
        return found.DistinctBy(Same).ToList();

        bool Open(string key) => !picks.Hidden.Contains(key) && !picks.Hidden.Contains(Whole + key);
        bool Kept(Piece p) => !picks.Hidden.Contains(p.Key);
    }

    /// <summary>
    /// What a page brings when the GM only names it. Its ideas stay out, because naming a page isn't choosing everything that was ever thought
    /// about it. An item or place is often described only in its notes, so those come too, and so do the items that belong to a character.
    /// </summary>
    private static IEnumerable<Piece> OfNamed(Campaign c, IPage? page)
    {
        if (page is Entry e) return e.State == FactState.Retired ? [] : Of(e, EntryPages.Home(c, e)!);
        if (page is not CampaignThread t) return [];
        var items = ThreadType.Things.Contains(t.Type) ? [] : ThreadEditor.Related(c, t).Where(r => r.Type == ThreadType.Loot);
        return items.Prepend(t).SelectMany(p =>
        {
            var thing = ThreadType.Things.Contains(p.Type);
            var live = EntryPages.On(c, p).Where(x => x.State is FactState.Canon or FactState.Working or FactState.Prepped || x.State is null && (thing || x.Kind is not null));
            return live.SelectMany(x => Of(x, p)).Prepend(Description(p)).Concat(thing ? NotesOn(p) : []);
        });
    }

    /// <summary>Lets the chat see the pages that this text names. A name that several pages share is left alone. Returns the ones that are new.</summary>
    public static IReadOnlyList<IPage> Name(Campaign c, ChatPicks picks, string? text)
    {
        var found = Mentions.In(c, text).Where(m => m.Pages.Count == 1).Select(m => m.Pages[0]).Distinct()
            .Where(p => p is not CampaignThread { Type: ThreadType.Taste } && !picks.Named.Contains(p.Key) && !picks.Added.Contains(p.Key)).ToList();
        picks.Named.AddRange(found.Select(p => p.Key));
        return found;
    }

    /// <summary>An entry that shows on several pages is still one thing.</summary>
    internal static (string, IPage?) Same(Piece p) => (p.Key, p.Entry is null ? p.Page : null);

    /// <summary>What the GM could add: everything that isn't already there.</summary>
    public static IEnumerable<PieceOption> Options(Campaign c, IReadOnlyCollection<Piece> shown, string search)
    {
        var all = c.Threads.Select(t => new PieceOption(t.Key, About, $"Everything on {t.Title}", ThreadType.Label(t.Type), t))
            .Concat(c.Sessions.Select(s => new PieceOption(s.Key, Plan, s.Title, s.Id)))
            .Concat(c.Brainstorms.OrderByDescending(b => b.Started, StringComparer.Ordinal).Select(b => new PieceOption(b.Key, Storm, b.Title, "Brainstorm")))
            .Concat(c.Pages.Append(c.Unplaced).SelectMany(t => t.Entries.SelectMany(e => Of(e, t)).Select(p => new PieceOption(p.Key, p.Label, p.Text, t.Title, t))));
        var have = shown.Where(p => p.Label != About || p.Fixed).Select(p => p.Key).ToHashSet();
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return all.Where(o => !have.Contains(o.Key) && words.All(w => $"{o.Label} {o.Text} {o.From}".Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    public static void Add(ChatPicks picks, string key)
    {
        picks.Hidden.Remove(key);
        picks.Hidden.Remove(Whole + key);
        if (!picks.Added.Contains(key)) picks.Added.Add(key);
    }

    /// <summary>Takes pieces out, whichever way they got in.</summary>
    public static void Remove(ChatPicks picks, IEnumerable<string> keys)
    {
        foreach (var key in keys.ToList())
        {
            picks.Added.Remove(key);
            picks.Named.Remove(key);
            if (picks.Focus == key) picks.Focus = null;
            if (!picks.Hidden.Contains(key)) picks.Hidden.Add(key);
        }
    }

    /// <summary>The open questions of the newest session that has a direction.</summary>
    public static IReadOnlyList<string> Undecided(Campaign c) =>
        c.Sessions.Where(s => s.Direction is not null).MaxBy(s => s.Number)?.Direction?.Undecided ?? [];

    internal static Piece Description(CampaignThread t) => new(t.Key, About, $"What {t.Title} is", t);

    internal static IEnumerable<Piece> Of(Entry e, IPage t)
    {
        // Words that became something else are left out, so a note that was used up has nothing to show.
        var text = e.State is null ? Links.Remaining(e.Text) : e.Text;
        if (text.Length > 0) yield return new(e.Id, e.State ?? (e.Kind is null ? Note : AtHand), (e.Title is null ? "" : $"{e.Title}: ") + Links.Plain(text), t, e);
    }

    private static IEnumerable<Piece> NotesOn(IPage page)
    {
        if (!string.IsNullOrWhiteSpace(page.Body)) yield return new(page.Key + "#notes", Notes, $"Your notes on {page.Title}", page);
    }
}
