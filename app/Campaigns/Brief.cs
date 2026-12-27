using System.Text;

namespace GmStudio.Campaigns;

/// <summary>Decides what Claude is told. Session steps leave out ideas, journals and retired facts, unless the GM adds them to the chat.</summary>
public static class Brief
{
    /// <summary>Step 6: the whole campaign and the list being reviewed.</summary>
    public static string Build(Campaign c, Session session)
    {
        var b = Start(c, session);
        Canon(b, c.Threads);
        Prepped(b, c.Threads);
        Characters(b, c);
        Board(b, c.Threads, session);
        Undecided(b, session);

        b.Append("\nDEBRIEF LIST: unconfirmed unless the GM has given an outcome.\n");
        foreach (var i in session.Items)
        {
            b.Append($"- [{i.Outcome}] {i.Text} ({i.Thread ?? "no thread"}, from {i.Source ?? "unknown"})");
            if (i.Outcome == Outcome.Changed) b.Append($" What happened instead: {i.Actual}");
            b.Append('\n');
        }
        return Links.Plain(b.ToString());
    }

    /// <summary>Step 1: what play established, and the direction so far.</summary>
    public static string Interview(Campaign c, Session session)
    {
        var b = Start(c, session);
        if (Planner.Previous(c, session) is { } last)
            b.Append($"Last session: {last.Id}, {last.Title}. Facts marked {last.Id} were established there.\n");
        Characters(b, c);
        Canon(b, c.Threads);
        Prepped(b, c.Threads.Where(t => t.IsLive));
        Board(b, c.Threads.Where(t => t.IsLive), session);
        Undecided(b, session);
        Direction(b, session, "DIRECTION SO FAR: the GM can still change it.");
        return Links.Plain(b.ToString());
    }

    /// <summary>Step 2: the confirmed direction and every thread that could be used.</summary>
    public static string Threads(Campaign c, Session session)
    {
        var b = Start(c, session);
        if (!Planner.CanPickThreads(session)) return Links.Plain(b.ToString());
        var live = c.Threads.Where(t => t.IsLive).ToList();
        Direction(b, session, "DIRECTION: confirmed by the GM.");
        Undecided(b, session);
        Characters(b, c);
        Canon(b, c.Threads);
        Prepped(b, live);
        Board(b, live, session);
        b.Append("\nPICKED BY THE GM\n");
        var picked = Planner.PickedThreads(c, session).ToList();
        foreach (var t in picked) b.Append($"- {t.Key}\n");
        if (picked.Count == 0) b.Append("- none yet\n");
        return Links.Plain(b.ToString());
    }

    /// <summary>Step 3: the confirmed direction, the player characters, the picked threads only, and the current draft.</summary>
    public static string Concept(Campaign c, Session session)
    {
        var b = Start(c, session);
        if (!Planner.CanDraftConcept(session)) return Links.Plain(b.ToString());
        var picked = Planner.PickedThreads(c, session).ToList();
        var pieces = session.Concept?.Pieces ?? [];
        Direction(b, session, "DIRECTION: confirmed by the GM.");
        Undecided(b, session);

        Characters(b, c);
        b.Append("\nPICKED THREADS: the reasons are suggestions, not facts.\n");
        foreach (var t in picked)
        {
            var reason = session.Picks.First(p => p.Thread == t.Key).Reason;
            b.Append($"- {t.Key}: {Describe(t)}{(reason is null ? "" : $" Reason: {reason}")}\n");
        }
        // What happened to a player character is true whether or not their own thread is picked.
        Canon(b, c.Threads.Where(t => picked.Contains(t) || t is { Type: ThreadType.Pc, IsLive: true }));
        // The draft below has the GM's latest word on its own pieces, which may not be saved as facts yet.
        Prepped(b, picked, (t, f) => !pieces.Any(p => p.Thread == t.Key && p.Entry == f.Id));

        b.Append("\nCONCEPT DRAFT\n");
        if (session.Concept is { } draft)
        {
            if (!string.IsNullOrWhiteSpace(draft.Title)) b.Append($"Title: {draft.Title}\n");
            if (!string.IsNullOrWhiteSpace(draft.Summary)) b.Append($"Summary: {draft.Summary}\n");
        }
        var shown = pieces.Where(p => p.Decision is Decision.Accepted or Decision.Pending
            && (p.Thread is null || picked.Any(t => t.Key == p.Thread))).ToList();
        foreach (var p in shown)
            b.Append($"- {p.Id} [{(p.Decision == Decision.Accepted ? "accepted by the GM" : "undecided")}] {p.Text} ({p.Thread ?? "no thread"})\n");
        if (shown.Count == 0) b.Append("- no pieces yet\n");
        return Links.Plain(b.ToString());
    }

    /// <summary>A thread's own page. What is in it comes from <see cref="ChatContext"/>, which the GM can change.</summary>
    public static string Ideation(Campaign c, CampaignThread thread, ChatPicks? picks = null)
    {
        var pieces = ChatContext.For(c, thread, picks);
        var entries = pieces.Select(p => p.Entry).OfType<Entry>().ToHashSet();
        var b = new StringBuilder($"Campaign: {c.Name}\n\nTHIS THREAD\n- {thread.Key}: {Describe(thread)} ({thread.Status})\n");
        Focus(b, c, picks);
        b.Append("\nLINKED AND ADDED THREADS\n");
        var others = pieces.Where(p => p is { Label: ChatContext.About, Fixed: false }).Select(p => p.Page).OfType<CampaignThread>().ToList();
        foreach (var t in others) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        if (others.Count == 0) b.Append("- none\n");
        Undecided(b, ChatContext.Undecided(c));

        Section(b, c.Threads, "CANON: happened in play. Treat as fact.", (_, f) => f.State == FactState.Canon && entries.Contains(f));
        Section(b, c.Threads, "PREPPED: the GM's current plan. Not established, may change.", (_, f) => f.State == FactState.Prepped && entries.Contains(f));
        Section(b, c.Threads, "IDEAS: only possibilities. They may contradict each other.", (_, f) => f.State == FactState.Idea && entries.Contains(f));
        Loose(b, pieces);
        return Links.Plain(b.ToString());
    }

    /// <summary>What the GM added to a session step's chat, on top of what the step already gets.</summary>
    public static string Added(Campaign c, ChatPicks picks)
    {
        var pieces = ChatContext.Added(c, picks);
        if (pieces.Count == 0) return "";
        var b = new StringBuilder("\nADDED BY THE GM TO THIS CHAT. Each part says how certain it is. Being added here doesn't make anything more certain.\n");
        foreach (var t in pieces.Where(p => p.Label == ChatContext.About).Select(p => p.Page).OfType<CampaignThread>()) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        foreach (var (state, title) in new[]
        {
            (FactState.Canon, "CANON: happened in play. Treat as fact."), (FactState.Prepped, "PREPPED: the GM's current plan. Not established, may change."),
            (FactState.Idea, "IDEAS: only possibilities. The GM has not chosen them."),
        })
            if (pieces.Any(p => p.Entry?.State == state)) Section(b, c.Threads, title, (_, f) => f.State == state && pieces.Any(p => p.Entry == f));
        Loose(b, pieces);
        return Links.Plain(b.ToString());
    }

    private static void Focus(StringBuilder b, Campaign c, ChatPicks? picks)
    {
        if (picks?.Focus is not { } id || c.Entries.FirstOrDefault(e => e.Id == id) is not { } e) return;
        var text = e.State is null ? Links.Remaining(e.Text) : e.Text;
        if (text.Length > 0) b.Append($"\nTHE GM STARTED THIS CHAT TO TALK ABOUT\n[{e.State ?? "journal entry, unconfirmed"}] {text}\n");
    }

    /// <summary>Everything that is neither a fact nor a plan for certain: journals, notes, session plans and dropped facts.</summary>
    private static void Loose(StringBuilder b, IReadOnlyList<Piece> pieces)
    {
        var journal = pieces.Where(p => p.Label == ChatContext.Note).OrderByDescending(p => p.Entry!.Written, StringComparer.Ordinal).ToList();
        if (journal.Count > 0) b.Append("\nGM'S JOURNAL: unconfirmed thinking, newest first. Not canon and not a plan. What the GM already took from it is listed as an idea, prep or canon instead.\n");
        foreach (var p in journal) b.Append($"[{p.Entry!.Written?.Split('T')[0] ?? "no date"}, {p.Page!.Key}] {p.Text}\n");

        foreach (var p in pieces.Where(p => p.Label == ChatContext.Notes))
            b.Append($"\nGM'S NOTES ON {p.Page!.Key}: unconfirmed. Not canon and not a plan, even if they sound certain.\n{p.Page.Body.Trim()}\n");

        foreach (var s in pieces.Where(p => p.Label == ChatContext.Plan).Select(p => p.Page).OfType<Session>())
        {
            Direction(b, s, $"PLAN FOR {s.Id}, {s.Title}: a plan. It doesn't say what happened.");
            if (s.Concept is { } k) b.Append($"Concept ({(k.Approved ? "approved" : "still a draft")}): {k.Title}. {k.Summary}\n");
        }

        var dropped = pieces.Where(p => p.Label == FactState.Retired).ToList();
        if (dropped.Count > 0) b.Append("\nRETIRED: dropped or replaced. Not true and not planned. The GM added these to talk about them.\n");
        foreach (var p in dropped) b.Append($"- {p.Text} ({p.Page!.Key})\n");
    }

    private static void Characters(StringBuilder b, Campaign c)
    {
        b.Append("\nPLAYER CHARACTERS: the players decide what they do.\n");
        var pcs = c.Threads.Where(t => t is { Type: ThreadType.Pc, IsLive: true }).ToList();
        foreach (var t in pcs) b.Append($"- {t.Key}: {Describe(t)}\n");
        if (pcs.Count == 0) b.Append("- the GM has not added any yet\n");
    }

    private static string Describe(CampaignThread t)
    {
        var about = new List<string> { ThreadType.Label(t.Type).ToLowerInvariant() };
        if (t.Type == ThreadType.Pc && !string.IsNullOrWhiteSpace(t.Player)) about.Add($"played by {t.Player}");
        if (t.Type == ThreadType.Npc && !string.IsNullOrWhiteSpace(t.Role)) about.Add(t.Role);
        if (t.Aliases.Count > 0) about.Add($"also called {string.Join(", ", t.Aliases)}");
        var summary = string.IsNullOrWhiteSpace(t.Summary) ? "" : $" GM's description: {t.Summary.ReplaceLineEndings(" ")}";
        return $"{t.Title} [{string.Join("; ", about)}].{summary}";
    }

    private static StringBuilder Start(Campaign c, Session s) =>
        new($"Campaign: {c.Name}\nSession: {s.Id}, {s.Title}\n");

    private static void Canon(StringBuilder b, IEnumerable<CampaignThread> threads) =>
        Section(b, threads, "CANON: happened in play. Treat as fact.", (_, f) => f.State == FactState.Canon);

    private static void Prepped(StringBuilder b, IEnumerable<CampaignThread> threads, Func<CampaignThread, Entry, bool>? also = null) =>
        Section(b, threads, "PREPPED: the GM's current plan. Not established, may change.",
            (t, f) => f.State == FactState.Prepped && (also is null || also(t, f)));

    private static void Board(StringBuilder b, IEnumerable<CampaignThread> threads, Session session)
    {
        b.Append("\nTHREADS\n");
        foreach (var t in threads)
        {
            var ago = int.TryParse(t.LastTouched?.TrimStart('s'), out var n) && session.Number - n > 1
                ? $", {session.Number - n} sessions ago" : "";
            b.Append($"- {t.Key}: {Describe(t)} ({t.Status}, last touched {t.LastTouched ?? "never"}{ago})\n");
        }
    }

    private static void Undecided(StringBuilder b, Session session) => Undecided(b, session.Direction?.Undecided ?? []);

    private static void Undecided(StringBuilder b, IReadOnlyList<string> questions)
    {
        if (questions.Count == 0) return;
        b.Append("\nUNDECIDED: the GM is leaving these open on purpose. Do not answer them or build on one answer.\n");
        foreach (var q in questions) b.Append($"- {q}\n");
    }

    private static void Direction(StringBuilder b, Session session, string title)
    {
        b.Append($"\n{title}\n");
        if (session.Direction is not { IsBlank: false } d) { b.Append("- nothing yet\n"); return; }
        if (!string.IsNullOrWhiteSpace(d.Tone)) b.Append($"Tone: {d.Tone}\n");
        foreach (var (name, lines) in new[] { ("Goals", d.Goals), ("Must have", d.MustHaves), ("Spotlight", d.Spotlight) })
            if (lines.Count > 0) b.Append($"{name}: {string.Join("; ", lines)}\n");
    }

    private static void Section(StringBuilder b, IEnumerable<CampaignThread> threads, string title, Func<CampaignThread, Entry, bool> include)
    {
        b.Append($"\n{title}\n");
        var any = false;
        foreach (var t in threads)
        foreach (var f in t.Entries.Where(f => include(t, f)))
        {
            any = true;
            b.Append($"- {f.Text.ReplaceLineEndings(" ")} ({t.Key}");
            if (f.Session is not null) b.Append($", {f.Session}");
            if (!f.KnownBy.Contains("party")) b.Append(", party does not know");
            if (f.Shelved) b.Append(", on the shelf: prepared but not used yet");
            if (f.Review) b.Append(", needs review: something it was built on changed");
            b.Append(")\n");
        }
        if (!any) b.Append("- none recorded\n");
    }
}
