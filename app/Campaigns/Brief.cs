using System.Text;

namespace GmStudio.Campaigns;

/// <summary>Decides what Claude is told. Retired facts are always left out, and ideas in every session step.</summary>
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

    /// <summary>A thread's own page: that thread, what it is linked to, and what is said about it elsewhere.</summary>
    public static string Ideation(Campaign c, CampaignThread thread)
    {
        var linked = ThreadEditor.Related(c, thread);
        var b = new StringBuilder($"Campaign: {c.Name}\n\nTHIS THREAD\n- {thread.Key}: {Describe(thread)} ({thread.Status})\n");
        b.Append("\nLINKED THREADS\n");
        foreach (var t in linked) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        if (linked.Count == 0) b.Append("- none\n");
        Undecided(b, c.Sessions.Where(s => s.Direction is not null).MaxBy(s => s.Number));

        bool Relevant(CampaignThread t, Entry f) => t == thread || linked.Contains(t) || ThreadEditor.Mentions(thread, f.Text);
        Section(b, c.Threads, "CANON: happened in play. Treat as fact.", (t, f) => f.State == FactState.Canon && Relevant(t, f));
        Section(b, c.Threads, "PREPPED: the GM's current plan. Not established, may change.",
            (t, f) => f.State == FactState.Prepped && (t == thread || t.IsLive) && Relevant(t, f));
        // This is the one place Claude hears ideas: the GM opened this thread to work on them.
        Section(b, [thread], "IDEAS FOR THIS THREAD: only possibilities. They may contradict each other.", (_, f) => f.State == FactState.Idea);
        if (!string.IsNullOrWhiteSpace(thread.Body))
            b.Append($"\nGM'S NOTES ON THIS THREAD: unconfirmed. Not canon and not a plan, even if they sound certain.\n{thread.Body.Trim()}\n");
        var journal = Journal.Notes(thread).Select(e => (e.Written, Text: Links.Remaining(e.Text))).Where(e => e.Text.Length > 0).ToList();
        if (journal.Count > 0)
        {
            b.Append("\nGM'S JOURNAL ON THIS THREAD: unconfirmed thinking, newest first. Not canon and not a plan. What the GM already took from it is listed above instead.\n");
            foreach (var (written, text) in journal) b.Append($"[{written?.Split('T')[0] ?? "no date"}] {text}\n");
        }
        return Links.Plain(b.ToString());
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

    private static void Undecided(StringBuilder b, Session? session)
    {
        if (session?.Direction is not { Undecided.Count: > 0 } d) return;
        b.Append("\nUNDECIDED: the GM is leaving these open on purpose. Do not answer them or build on one answer.\n");
        foreach (var q in d.Undecided) b.Append($"- {q}\n");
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
