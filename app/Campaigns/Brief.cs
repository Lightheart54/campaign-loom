using System.Text;
using CampaignLoom.Chat;
using CampaignLoom.Modules.Brainstorming;

namespace CampaignLoom.Campaigns;

/// <summary>Decides what Claude is told. Session steps leave out ideas, journals and retired facts, unless the GM adds them to the chat.</summary>
public static class Brief
{
    /// <summary>Step 6: the whole campaign and the list being reviewed.</summary>
    public static string Build(Campaign c, Session session)
    {
        var b = Start(c, session);
        Canon(b, c, c.Threads);
        Prepped(b, c, c.Threads);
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
        Canon(b, c, c.Threads);
        Prepped(b, c, c.Threads.Where(t => t.IsLive));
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
        Canon(b, c, c.Threads);
        Prepped(b, c, live);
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
        Canon(b, c, c.Threads.Where(t => picked.Contains(t) || t is { Type: ThreadType.Pc, IsLive: true }));
        // The draft below has the GM's latest word on its own pieces, which may not be saved as facts yet.
        Prepped(b, c, picked, (t, f) => !pieces.Any(p => p.Entry == f.Id));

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

    /// <summary>A brainstorm: what it can draw on. What was said so far is sent apart, as the conversation. See <see cref="ChatContext"/>.</summary>
    public static string Storm(Campaign c, Brainstorm storm, ChatPicks? picks = null)
    {
        var pieces = ChatContext.For(c, storm, picks);
        var entries = pieces.Select(p => p.Entry).OfType<Entry>().ToHashSet();
        var b = new StringBuilder($"Campaign: {c.Name}\n{WhoKnows}\nTHIS BRAINSTORM\n{storm.Title}{(c.Find(storm.StartedOn) is { } from ? $", started from {from.Key}: {from.Title}" : "")}\n");
        b.Append("\nPAGES IT IS ABOUT SO FAR\n");
        var pages = pieces.Where(p => p.Label == ChatContext.About).Select(p => p.Page).OfType<CampaignThread>().ToList();
        foreach (var t in pages) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        if (pages.Count == 0) b.Append("- none yet\n");
        Undecided(b, ChatContext.Undecided(c));
        Canon(b, c, c.Threads, entries.Contains);
        Section(b, c, c.Threads, "PREPPED: the GM's current plan. Not established, may change.", (_, f) => f.State == FactState.Prepped && entries.Contains(f));
        Section(b, c, c.Threads, "IDEAS: only possibilities. They may contradict each other.", (_, f) => f.State == FactState.Idea && entries.Contains(f));
        Loose(b, c, pieces);
        b.Append("\nEVERY OTHER PAGE IN THE CAMPAIGN: names only. If one matters, say that you can't see it, and the GM can add it.\n");
        var others = c.Threads.Where(t => t.Type != ThreadType.Taste && !pages.Contains(t)).ToList();
        foreach (var t in others) b.Append($"- {t.Title} [{ThreadType.Label(t.Type).ToLowerInvariant()}]\n");
        if (others.Count == 0) b.Append("- none\n");
        return Links.Plain(b.ToString());
    }

    /// <summary>
    /// A brainstorm or journal entry whose ideas are being put in their place: everything live on the pages it names, each with an id to name it by,
    /// and the names of all other pages. The parts come last, word for word, so that Claude can quote them.
    /// </summary>
    public static string Organize(Campaign c, IPage from, IReadOnlyList<Entry> parts, Organizing plan, ChatPicks? picks = null)
    {
        var b = new StringBuilder($"Campaign: {c.Name}\n{WhoKnows}");
        var pages = Organizing.PagesFor(c, from, parts, picks);
        b.Append("\nPAGES IT IS ABOUT\n");
        foreach (var t in pages) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        if (pages.Count == 0) b.Append("- none yet\n");
        b.Append("\nWHAT THOSE PAGES SAY: each with its id, and how certain it is.\n");
        var said = pages.SelectMany(t => EntryPages.On(c, t)).Where(e => e.State is not null and not FactState.Retired).Distinct().ToList();
        foreach (var e in said)
            b.Append($"- {e.Id} [{(e.Settled ? "canon, happened in play" : e.Early ? "canon, not in play yet" : FactState.Label(e.State).ToLowerInvariant())}] {(e.Kind is null ? "" : $"{Named(e)}: ")}{Lines(e.Text)} ({string.Join(" and ", EntryPages.Of(c, e).Select(p => p.Key))})\n");
        if (said.Count == 0) b.Append("- nothing yet\n");
        b.Append("\nEVERY OTHER PAGE IN THE CAMPAIGN: names only.\n");
        var others = c.Threads.Where(t => t.Type != ThreadType.Taste && !pages.Contains(t)).ToList();
        foreach (var t in others) b.Append($"- {t.Key}: {t.Title} [{ThreadType.Label(t.Type).ToLowerInvariant()}]\n");
        if (others.Count == 0) b.Append("- none\n");
        Undecided(b, ChatContext.Undecided(c));

        var listed = plan.Things.Where(t => !t.Skipped).Select(t => t.Text).ToList();
        if (listed.Count > 0) b.Append("\nALREADY ON THE LIST: do not suggest these again.\n");
        foreach (var text in listed) b.Append($"- {Lines(text)}\n");
        var skipped = plan.Things.Where(t => t.Skipped).Select(t => t.Text).ToList();
        if (skipped.Count > 0) b.Append("\nSKIPPED BY THE GM: do not suggest these again.\n");
        foreach (var text in skipped) b.Append($"- {Lines(text)}\n");

        var brief = new StringBuilder(Links.Plain(b.ToString()));
        brief.Append("\nWHAT TO PUT IN PLACE: the parts, numbered. What was already taken from them is left out.\n");
        foreach (var (e, n) in parts.Select((e, n) => (e, n + 1)))
            if (Links.Remaining(e.Text) is { Length: > 0 } text) brief.Append($"\n[part {n}, written by {(e.Source == "claude" ? "Claude" : "the GM")}]\n{text}\n");
        return brief.ToString();
    }

    /// <summary>Step 4: the plan so far, and what could be a secret in it, each with the id to name it by.</summary>
    public static string Prep(Campaign c, Session session)
    {
        var b = Start(c, session);
        var picked = Planner.PickedThreads(c, session).ToList();
        Direction(b, session, session.Direction is { Confirmed: true } ? "DIRECTION: confirmed by the GM." : "DIRECTION SO FAR: the GM can still change it.");
        Undecided(b, session);
        if (session.Concept is { } k)
        {
            b.Append($"\nCONCEPT: {(k.Approved ? "approved by the GM" : "not approved yet")}.\n{k.Title}. {k.Summary}\n");
            foreach (var p in k.Pieces.Where(p => p.Decision == Decision.Accepted)) b.Append($"- {p.Text} ({p.Thread ?? "no thread"})\n");
        }
        Characters(b, c);
        Board(b, c.Threads.Where(t => t.IsLive), session);
        Canon(b, c, c.Threads.Where(t => picked.Contains(t) || t is { Type: ThreadType.Pc or ThreadType.Npc, IsLive: true }));
        Prepped(b, c, picked);
        b.Append("\nPOSSIBLE SECRETS: not all the players know these. Use the id to put one in a scene.\n");
        var secrets = Table.Secrets(c, session);
        foreach (var e in secrets) b.Append($"- {e.Id}: {Lines(e.Text)} ({Knowledge.ForClaude(c, e)})\n");
        if (secrets.Count == 0) b.Append("- none\n");
        Scenes(b, c, session);
        return Links.Plain(b.ToString());
    }

    /// <summary>Step 5: the scene being played, who is in it and what has just happened.</summary>
    public static string AtTable(Campaign c, Session session, string? about)
    {
        var b = Start(c, session);
        var scene = Table.Current(session);
        if (scene is not null) b.Append($"\nTHE SCENE NOW: {scene.Title}\n");
        if (about is not null) b.Append($"\nTHE GM IS ASKING ABOUT\n{about}\n");
        Undecided(b, session);
        Characters(b, c);
        var near = c.Threads.Where(t => scene?.Cast.Any(x => x.Thread == t.Key) == true || t is { Type: ThreadType.Pc, IsLive: true }
            || session.Picks.Any(p => p.Thread == t.Key && p.State == PickState.Picked)).ToList();
        Board(b, near, session);
        Canon(b, c, near);
        Prepped(b, c, near);
        Scenes(b, c, session);
        b.Append("\nLOG SO FAR TONIGHT: what the GM noted while playing. Not canon until the debrief.\n");
        foreach (var n in session.Log) b.Append($"- {n.At[(n.At.IndexOf('T') + 1)..]} [{n.Kind}] {n.Text}\n");
        if (session.Log.Count == 0) b.Append("- nothing yet\n");
        return Links.Plain(b.ToString());
    }

    private static void Scenes(StringBuilder b, Campaign c, Session session)
    {
        b.Append("\nPLANNED SCENES: a plan. None of it has happened unless it is marked.\n");
        foreach (var x in session.Scenes)
        {
            b.Append($"- {x.Title}\n");
            foreach (var beat in x.Beats) b.Append($"  - {(beat.Happened ? "[happened tonight] " : "")}{beat.Text}\n");
            if (x.Cast.Count > 0) b.Append($"  In it: {string.Join("; ", x.Cast.Select(p => $"{c.Find(p.Thread)?.Title ?? p.Thread}{(string.IsNullOrWhiteSpace(p.Note) ? "" : $" ({p.Note})")}"))}\n");
        }
        if (session.Scenes.Count == 0) b.Append("- none yet\n");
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
    public static string Added(Campaign c, ChatPicks picks)
    {
        var pieces = ChatContext.Added(c, picks);
        if (pieces.Count == 0) return "";
        var b = new StringBuilder("\nADDED BY THE GM TO THIS CHAT. Each part says how certain it is. Being added here doesn't make anything more certain.\n");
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
    private static void Loose(StringBuilder b, Campaign c, IReadOnlyList<Piece> pieces)
    {
        var journal = pieces.Where(p => p.Label == ChatContext.Note).OrderByDescending(p => p.Entry!.Written, StringComparer.Ordinal).ToList();
        if (journal.Count > 0) b.Append("\nGM'S JOURNAL: unconfirmed thinking, newest first. Not canon and not a plan. What the GM already took from it is listed as an idea, prep or canon instead.\n");
        foreach (var p in journal) b.Append($"[{p.Entry!.Written?.Split('T')[0] ?? "no date"}, {p.Page!.Key}{(p.Entry.Source == "claude" ? ", written by Claude" : "")}] {p.Text}\n");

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

    private static void Characters(StringBuilder b, Campaign c)
    {
        b.Append("\nPLAYER CHARACTERS: the players decide what they do.\n");
        var pcs = c.Threads.Where(t => t is { Type: ThreadType.Pc, IsLive: true }).ToList();
        foreach (var t in pcs) b.Append($"- {t.Key}: {Describe(t)}\n");
        if (pcs.Count == 0) b.Append("- the GM has not added any yet\n");
    }

    /// <summary>A fact on one line, unless it is a table or HTML, which can't be read that way.</summary>
    private static string Lines(string text) => Links.HasLayout(text) ? $"\n    {text.ReplaceLineEndings("\n    ")}\n " : text.ReplaceLineEndings(" ");

    private static string Named(Entry e) => $"{e.Title} [{EntryKind.Label(e.Kind).ToLowerInvariant()}]";

    private static string Describe(CampaignThread t)
    {
        var about = new List<string> { ThreadType.Label(t.Type).ToLowerInvariant() };
        if (t.Type == ThreadType.Pc && !string.IsNullOrWhiteSpace(t.Player)) about.Add($"played by {t.Player}");
        if (t.Type == ThreadType.Npc && !string.IsNullOrWhiteSpace(t.Role)) about.Add(t.Role);
        if (t.Aliases.Count > 0) about.Add($"also called {string.Join(", ", t.Aliases)}");
        var summary = string.IsNullOrWhiteSpace(t.Summary) ? "" : $" GM's description: {Lines(t.Summary)}";
        return $"{t.Title} [{string.Join("; ", about)}].{summary}";
    }

    private const string WhoKnows =
        "Each fact says who knows it. That is separate from how certain it is. What only some characters know is still a secret from the other players. "
        + "A recap, or anything else meant for the players, uses only what all the players know.\n";

    private static StringBuilder Start(Campaign c, Session s) =>
        new($"Campaign: {c.Name}\nSession: {s.Id}, {s.Title}\n{WhoKnows}");

    /// <summary>What is true: established in play first, then what is only true because the GM says so.</summary>
    private static void Canon(StringBuilder b, Campaign c, IEnumerable<CampaignThread> threads, Func<Entry, bool>? only = null)
    {
        var from = threads.ToList();
        bool Has(Entry f, bool match) => match && (only is null || only(f));
        Section(b, c, from, "CANON: happened in play. Treat as fact.", (_, f) => Has(f, f.Settled));
        Section(b, c, from, "MARKED CANON EARLY: the GM decided it, but it has not come up in play. Never say that it happened.", (_, f) => Has(f, f.Early), quiet: true);
        Section(b, c, from, "WORKING CANON: true in the world, and it shapes what people do. It can still change, as long as everything the players saw still makes sense.",
            (_, f) => Has(f, f.State == FactState.Working), quiet: true);
    }

    private static void Prepped(StringBuilder b, Campaign c, IEnumerable<CampaignThread> threads, Func<CampaignThread, Entry, bool>? also = null) =>
        Section(b, c, threads, "PREPPED: the GM's current plan. Not established, may change.",
            (t, f) => f.State == FactState.Prepped && (also is null || also(t, f)));

    private static void Board(StringBuilder b, IEnumerable<CampaignThread> threads, Session session)
    {
        b.Append("\nTHREADS\n");
        foreach (var t in threads.Where(t => t.IsLiving))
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

    private static void Section(StringBuilder b, Campaign c, IEnumerable<CampaignThread> threads, string title, Func<CampaignThread, Entry, bool> include, bool quiet = false)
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
                b.Append($", another version of \"{ChatLog.ShortTitle(Links.Said(other.Title ?? other.Text), 60)}\", and only one of the two can be true");
            if (f.Shelved) b.Append(", on the shelf: prepared but not used yet");
            if (f.Review) b.Append(", needs review: something it was built on changed");
            b.Append(")\n");
        }
        if (said.Count == 0) b.Append("- none recorded\n");
    }
}
