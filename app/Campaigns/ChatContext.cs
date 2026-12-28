using CampaignLoom.Modules.Brainstorming;

namespace CampaignLoom.Campaigns;

/// <summary>What the GM changed about what one chat can see.</summary>
public class ChatPicks
{
    /// <summary>Entries, threads and sessions the GM added. A thread or session brings everything live on it.</summary>
    public List<string> Added { get; set; } = [];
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

    /// <summary>
    /// A brainstorm: the page it started on, the pages the GM names in it, and what already came out of it. What was said in it is sent as
    /// the conversation itself.
    /// </summary>
    public static IReadOnlyList<Piece> For(Campaign c, Brainstorm storm, ChatPicks? picks = null)
    {
        var found = new List<Piece> { new(storm.Key, Storm, "What's in this brainstorm", storm, Fixed: true), new(Names, Names, "The names of all your pages", null, Fixed: true) };
        if (Undecided(c).Count > 0) found.Add(new(Open, Open, "Questions you're leaving open", null, Fixed: true));

        var hidden = picks?.Hidden ?? [];
        bool Out(IPage? p) => p is not null && hidden.Contains(Whole + p.Key);
        if (storm.StartedOn is { } from && !Out(c.Find(from))) found.AddRange(Added(c, new() { Added = [from], Hidden = hidden }));
        foreach (var page in Brainstorms.Named(c, storm).Where(p => !Out(p)))
        {
            if (page is Entry e) found.AddRange(Of(e, EntryPages.Home(c, e)!));
            if (page is not CampaignThread t) continue;
            found.Add(Description(t));
            // Its ideas and journal stay out, because naming a page isn't choosing everything that was ever thought about it.
            found.AddRange(EntryPages.On(c, t).Where(x => x.State is FactState.Canon or FactState.Working or FactState.Prepped || x is { State: null, Kind: not null }).SelectMany(x => Of(x, t)));
        }
        found.AddRange(Brainstorms.CameOut(c, storm).Where(e => e.State != FactState.Retired).SelectMany(e => Of(e, EntryPages.Home(c, e)!)).Where(p => !Out(p.Page)));
        return found.Where(p => p.Fixed || !hidden.Contains(p.Key)).Concat(Added(c, picks)).DistinctBy(Same).ToList();
    }

    /// <summary>Marks a page that was taken out with everything on it, also what is written there later.</summary>
    private const string Whole = "all:";

    /// <summary>True if the GM took the page out of a brainstorm.</summary>
    public static bool IsOut(ChatPicks? picks, IPage page) => picks?.Hidden.Contains(Whole + page.Key) == true;

    /// <summary>Takes a page and everything on it out of a brainstorm.</summary>
    public static void RemovePage(ChatPicks picks, IPage page, IEnumerable<Piece> pieces)
    {
        foreach (var key in pieces.Select(p => p.Key).Append(page.Key)) picks.Added.Remove(key);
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
                found.AddRange([new(storm.Key, Storm, $"The brainstorm {storm.Title}", storm), .. Brainstorms.Parts(storm).SelectMany(e => Of(e, storm)).Where(Kept)]);
            foreach (var p in c.Pages.Append(c.Unplaced)) found.AddRange(p.Entries.Where(e => e.Id == key).SelectMany(e => Of(e, p)));
            if (c.Sessions.FirstOrDefault(s => s.Key == key) is { } session)
                found.AddRange([new(session.Key, Plan, $"The plan for {session.Title}", session), .. session.Entries.Where(e => e.State != FactState.Retired).SelectMany(e => Of(e, session)).Where(Kept), .. NotesOn(session).Where(Kept)]);
        }
        return found.DistinctBy(Same).ToList();

        bool Kept(Piece p) => !picks.Hidden.Contains(p.Key);
    }

    /// <summary>An entry that shows on several pages is still one thing.</summary>
    private static (string, IPage?) Same(Piece p) => (p.Key, p.Entry is null ? p.Page : null);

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
            if (picks.Focus == key) picks.Focus = null;
            if (!picks.Hidden.Contains(key)) picks.Hidden.Add(key);
        }
    }

    /// <summary>The open questions of the newest session that has a direction.</summary>
    public static IReadOnlyList<string> Undecided(Campaign c) =>
        c.Sessions.Where(s => s.Direction is not null).MaxBy(s => s.Number)?.Direction?.Undecided ?? [];

    private static Piece Description(CampaignThread t) => new(t.Key, About, $"What {t.Title} is", t);

    private static IEnumerable<Piece> Of(Entry e, IPage t)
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
