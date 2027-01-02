using System.Text;
using CampaignLoom.Chat;

namespace CampaignLoom.Campaigns;

/// <summary>Decides what Claude is told. A module writes its own brief with the parts here that aren't private, so Claude is told how certain something is in the same words everywhere.</summary>
public static class Brief
{
    /// <summary>A thread's own page. What is in it comes from <see cref="ChatContext"/>, which the GM can change.</summary>
    public static string Ideation(Campaign c, CampaignThread thread, ChatPicks? picks = null)
    {
        var pieces = ChatContext.For(c, thread, picks);
        var entries = pieces.Select(p => p.Entry).OfType<Entry>().ToHashSet();
        var b = new StringBuilder($"Campaign: {c.Name}\n{WhoKnows}\nTHIS THREAD\n- {thread.Key}: {Describe(thread)} ({thread.Status})\n");
        Focus(b, c, picks);
        b.Append("\nLINKED AND ADDED THREADS\n");
        var others = pieces.Where(p => p is { Label: ChatContext.About, Fixed: false }).Select(p => p.Page).OfType<CampaignThread>().ToList();
        foreach (var t in others) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        if (others.Count == 0) b.Append("- none\n");
        Undecided(b, ChatContext.Undecided(c));

        Canon(b, c, c.Threads, entries.Contains);
        Section(b, c, c.Threads, "PREPPED: the GM's current plan. Not established, may change.", (_, f) => f.State == FactState.Prepped && entries.Contains(f));
        Section(b, c, c.Threads, "IDEAS: only possibilities. They may contradict each other.", (_, f) => f.State == FactState.Idea && entries.Contains(f));
        Loose(b, c, pieces);
        return Links.Plain(b.ToString());
    }

    /// <summary>Every page that could be connected to this one, for Claude to say which are and why.</summary>
    public static string Connect(Campaign c, CampaignThread thread)
    {
        var b = new StringBuilder(Ideation(c, thread));
        b.Append("\nPAGES THAT AREN'T LINKED YET\n");
        var linked = Connections.Mentioned(c, thread, DateTime.Now).Select(m => m.Page).ToHashSet();
        var others = c.Threads.Where(t => t != thread && !linked.Contains(t) && t.Type != ThreadType.Taste).ToList();
        foreach (var t in others) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        if (others.Count == 0) b.Append("- none\n");
        Canon(b, c, others);
        return Links.Plain(b.ToString());
    }

    /// <summary>What the GM added to a session step's chat, on top of what the step already gets.</summary>
    public static string Added(Campaign c, ChatPicks picks) =>
        Parts(c, picks, "ADDED BY THE GM TO THIS CHAT, or named by them in it. Each part says how certain it is. Being added here doesn't make anything more certain.");

    /// <summary>
    /// The names of the pages that a brief says nothing about, with the keys to name them by. Without them an AI can't know that an item or a place exists.
    /// </summary>
    public static string Others(Campaign c, string brief)
    {
        var others = c.Threads.Where(t => t.Type != ThreadType.Taste).Select(t => (t.Key, Name: $"{t.Title} [{ThreadType.Label(t.Type).ToLowerInvariant()}]"))
            .Concat(c.Named.OfType<Entry>().Where(e => e.State != FactState.Retired).Select(e => (e.Key, Name: Named(e))))
            .Where(p => !brief.Contains($"- {p.Key}: ") && !brief.Contains($"- {p.Name}: ")).ToList();
        if (others.Count == 0) return "";
        return Links.Plain("\nEVERY OTHER PAGE IN THE CAMPAIGN: names only. If one matters and you can't look it up, say which one you need. The GM can name it, and then you see it.\n"
            + string.Concat(others.Select(p => $"- {p.Key}: {p.Name}\n")));
    }

    /// <summary>What these pages say, under a heading.</summary>
    internal static string Parts(Campaign c, ChatPicks picks, string heading)
    {
        var pieces = ChatContext.Added(c, picks);
        if (pieces.Count == 0) return "";
        var b = new StringBuilder($"\n{heading}\n");
        foreach (var t in pieces.Where(p => p.Label == ChatContext.About).Select(p => p.Page).OfType<CampaignThread>()) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        var entries = pieces.Select(p => p.Entry).OfType<Entry>().ToHashSet();
        if (entries.Any(e => e.State is FactState.Canon or FactState.Working)) Canon(b, c, c.Threads, entries.Contains);
        foreach (var (state, title) in new[]
        {
            (FactState.Prepped, "PREPPED: the GM's current plan. Not established, may change."),
            (FactState.Idea, "IDEAS: only possibilities. The GM has not chosen them."),
        })
            if (pieces.Any(p => p.Entry?.State == state)) Section(b, c, c.Threads, title, (_, f) => f.State == state && pieces.Any(p => p.Entry == f));
        Loose(b, c, pieces);
        return Links.Plain(b.ToString());
    }

    private static void Focus(StringBuilder b, Campaign c, ChatPicks? picks)
    {
        if (picks?.Focus is not { } id || c.Entries.FirstOrDefault(e => e.Id == id) is not { } e) return;
        var text = e.State is null ? Links.Remaining(e.Text) : e.Text;
        if (text.Length > 0) b.Append($"\nTHE GM STARTED THIS CHAT TO TALK ABOUT\n[{(e.State is null ? e.Kind is null ? "journal entry, unconfirmed" : Named(e) : $"{e.State}, {Knowledge.ForClaude(c, e)}")}] {text}\n");
    }

    /// <summary>Everything that is neither a fact nor a plan for certain: journals, notes, session plans and dropped facts.</summary>
    internal static void Loose(StringBuilder b, Campaign c, IReadOnlyList<Piece> pieces)
    {
        var journal = pieces.Where(p => p.Label == ChatContext.Note).OrderByDescending(p => p.Entry!.Written, StringComparer.Ordinal).ToList();
        if (journal.Count > 0) b.Append("\nGM'S JOURNAL: unconfirmed thinking, newest first. Not canon and not a plan. What the GM already took from it is listed as an idea, prep or canon instead.\n");
        foreach (var p in journal) b.Append($"[{p.Entry!.Written?.Split('T')[0] ?? "no date"}, {p.Page!.Key}{(p.Entry.Source == "claude" ? ", written by an AI" : "")}] {p.Text}\n");

        // Nothing else lists one that isn't on a page.
        var hand = pieces.Where(p => p.Label == ChatContext.AtHand || p.Page is Unplaced && p.Label != FactState.Retired).ToList();
        if (hand.Count > 0) b.Append("\nAT HAND: stat blocks, tables, maps, handouts and rules the GM keeps. Having one doesn't mean it came up in play.\n");
        foreach (var p in hand)
            b.Append($"- {Named(p.Entry!)}: {Lines(p.Entry!.Text)} ({string.Join(" and ", EntryPages.Of(c, p.Entry!).Select(x => x.Key).DefaultIfEmpty("not on a page yet"))}{(p.Entry!.State is { } state ? $", {FactState.Label(state).ToLowerInvariant()}" : "")})\n");

        foreach (var p in pieces.Where(p => p.Label == ChatContext.Notes))
            b.Append($"\nGM'S NOTES ON {p.Page!.Key}: unconfirmed. Not canon and not a plan, even if they sound certain.\n{p.Page.Body.Trim()}\n");

        foreach (var s in pieces.Where(p => p.Label == ChatContext.Plan).Select(p => p.Page).OfType<Session>())
        {
            Direction(b, s, $"PLAN FOR {s.Id}, {s.Title}: a plan. It doesn't say what happened.");
            if (s.Concept is { } k) b.Append($"Concept ({(k.Approved ? "approved" : "still a draft")}): {k.Title}. {k.Summary}\n");
        }

        var dropped = pieces.Where(p => p.Label == FactState.Retired).ToList();
        if (dropped.Count > 0) b.Append("\nRETIRED: dropped or replaced. Not true and not planned. The GM added these to talk about them.\n");
        foreach (var p in dropped) b.Append($"- {p.Text} ({p.Page!.Key}, {Knowledge.ForClaude(c, p.Entry!)})\n");
    }

    internal static void Characters(StringBuilder b, Campaign c)
    {
        b.Append("\nPLAYER CHARACTERS: the players decide what they do.\n");
        var pcs = c.Threads.Where(t => t is { Type: ThreadType.Pc, IsLive: true }).ToList();
        foreach (var t in pcs) b.Append($"- {t.Key}: {Describe(t)}\n");
        if (pcs.Count == 0) b.Append("- the GM has not added any yet\n");
    }

    /// <summary>A fact on one line, unless it is a table or HTML, which can't be read that way.</summary>
    internal static string Lines(string text) => Links.HasLayout(text) ? $"\n    {text.ReplaceLineEndings("\n    ")}\n " : text.ReplaceLineEndings(" ");

    internal static string Named(Entry e) => $"{e.Title} [{EntryKind.Label(e.Kind).ToLowerInvariant()}]";

    internal static string Describe(CampaignThread t)
    {
        var about = new List<string> { ThreadType.Label(t.Type).ToLowerInvariant() };
        if (t.Type == ThreadType.Pc && !string.IsNullOrWhiteSpace(t.Player)) about.Add($"played by {t.Player}");
        if (t.Type == ThreadType.Npc && !string.IsNullOrWhiteSpace(t.Role)) about.Add(t.Role);
        if (t.Aliases.Count > 0) about.Add($"also called {string.Join(", ", t.Aliases)}");
        var summary = string.IsNullOrWhiteSpace(t.Summary) ? "" : $" GM's description: {Lines(t.Summary)}";
        return $"{t.Title} [{string.Join("; ", about)}].{summary}";
    }

    internal const string WhoKnows =
        "Each fact says who knows it. That is separate from how certain it is. What only some characters know is still a secret from the other players. "
        + "A recap, or anything else meant for the players, uses only what all the players know.\n";

    /// <summary>What is true: established in play first, then what is only true because the GM says so.</summary>
    internal static void Canon(StringBuilder b, Campaign c, IEnumerable<CampaignThread> threads, Func<Entry, bool>? only = null)
    {
        var from = threads.ToList();
        bool Has(Entry f, bool match) => match && (only is null || only(f));
        Section(b, c, from, "CANON: happened in play. Treat as fact.", (_, f) => Has(f, f.Settled));
        Section(b, c, from, "MARKED CANON EARLY: the GM decided it, but it has not come up in play. Never say that it happened.", (_, f) => Has(f, f.Early), quiet: true);
        Section(b, c, from, "WORKING CANON: true in the world, and it shapes what people do. It can still change, as long as everything the players saw still makes sense.",
            (_, f) => Has(f, f.State == FactState.Working), quiet: true);
    }

    internal static void Prepped(StringBuilder b, Campaign c, IEnumerable<CampaignThread> threads, Func<CampaignThread, Entry, bool>? also = null) =>
        Section(b, c, threads, "PREPPED: the GM's current plan. Not established, may change.",
            (t, f) => f.State == FactState.Prepped && (also is null || also(t, f)));

    internal static void Undecided(StringBuilder b, IReadOnlyList<string> questions)
    {
        if (questions.Count == 0) return;
        b.Append("\nUNDECIDED: the GM is leaving these open on purpose. Do not answer them or build on one answer.\n");
        foreach (var q in questions) b.Append($"- {q}\n");
    }

    internal static void Direction(StringBuilder b, Session session, string title)
    {
        b.Append($"\n{title}\n");
        if (session.Direction is not { IsBlank: false } d) { b.Append("- nothing yet\n"); return; }
        if (!string.IsNullOrWhiteSpace(d.Tone)) b.Append($"Tone: {d.Tone}\n");
        foreach (var (name, lines) in new[] { ("Goals", d.Goals), ("Must have", d.MustHaves), ("Spotlight", d.Spotlight) })
            if (lines.Count > 0) b.Append($"{name}: {string.Join("; ", lines)}\n");
    }

    internal static void Section(StringBuilder b, Campaign c, IEnumerable<CampaignThread> threads, string title, Func<CampaignThread, Entry, bool> include, bool quiet = false)
    {
        threads = threads.ToList();
        if (quiet && !threads.Any(t => EntryPages.On(c, t).Any(f => include(t, f)))) return;
        b.Append($"\n{title}\n");
        // One that shows on several pages is said once, with all of them.
        var said = new HashSet<Entry>();
        foreach (var t in threads)
        foreach (var f in EntryPages.On(c, t).Where(f => include(t, f)))
        {
            if (!said.Add(f)) continue;
            b.Append($"- {(f.Kind is null ? "" : $"{Named(f)}: ")}{Lines(f.Text)} ({string.Join(" and ", EntryPages.Of(c, f).Select(p => p.Key))}");
            if (f.Session is not null) b.Append($", {f.Session}");
            b.Append($", {Knowledge.ForClaude(c, f)}");
            if (f.ForkOf is { } original && c.Entries.FirstOrDefault(e => e.Id == original && e.State != FactState.Retired) is { } other)
                b.Append($", another version of \"{Links.ShortTitle(Links.Said(other.Title ?? other.Text), 60)}\", and only one of the two can be true");
            if (f.Shelved) b.Append(", on the shelf: prepared but not used yet");
            if (f.Review) b.Append(", needs review: something it was built on changed");
            b.Append(")\n");
        }
        if (said.Count == 0) b.Append("- none recorded\n");
    }
}
