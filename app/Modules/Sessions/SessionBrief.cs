using System.Text;
using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions.AtTheTable;
using CampaignLoom.Modules.Sessions.Debriefing;
using CampaignLoom.Modules.Sessions.Planning;
using static CampaignLoom.Campaigns.Brief;

namespace CampaignLoom.Modules.Sessions;

/// <summary>What Claude is told in each step of a session. Ideas, journals and retired facts are left out, unless the GM adds them to the chat.</summary>
public static class SessionBrief
{
    /// <summary>Step 6, while the GM tells how it went: the whole campaign, what was planned and what was logged.</summary>
    public static string Debrief(Campaign c, Session session)
    {
        var b = Start(c, session);
        Canon(b, c, c.Threads);
        Prepped(b, c, c.Threads);
        Characters(b, c);
        Board(b, c.Threads, session);
        Undecided(b, session);
        Scenes(b, c, session);
        Log(b, session, "LOG FROM THE TABLE: what the GM ticked and noted while playing. It happened, but the GM hasn't confirmed the words.");
        var brief = Links.Plain(b.ToString());
        return brief + Others(c, brief);
    }

    /// <summary>Step 6, for sorting it out: what was planned, each with an id, every page, and what was said, numbered and word for word.</summary>
    public static string Sort(Campaign c, Session session, IReadOnlyList<(TableNote? Note, Entry? Entry)> parts)
    {
        var b = Start(c, session);
        Characters(b, c);
        Undecided(b, session);
        b.Append("\nALL PAGES\n");
        foreach (var t in c.Threads.Where(t => t.Type != ThreadType.Taste)) b.Append($"- {t.Key}: {t.Title} [{ThreadType.Label(t.Type).ToLowerInvariant()}]{(t.Aliases.Count > 0 ? $", also called {string.Join(", ", t.Aliases)}" : "")}\n");
        var used = session.PickedThreads(c).Concat(session.Scenes.SelectMany(x => Story.Cast(c, x))).Concat(Mentions.InParts(c, parts.Select(p => p.Entry ?? new() { Text = p.Note!.Text })).OfType<CampaignThread>()).Distinct().ToList();
        Canon(b, c, used);
        b.Append("\nPLANNED FOR THIS SESSION: none of it has happened unless a part below says so.\n");
        var planned = Sorting.Planned(c, session);
        foreach (var e in planned) b.Append($"- {e.Id}: {Lines(e.Text)} ({Knowledge.ForClaude(c, e)})\n");
        if (planned.Count == 0) b.Append("- nothing\n");
        // The parts are quoted word for word, so links stay as they are in them.
        var said = new StringBuilder("\nWHAT WAS SAID, in numbered parts\n");
        foreach (var (p, n) in parts.Select((p, n) => (p, n + 1)))
            said.Append(p.Note is { } note ? $"\n[Part {n}, {note.Kind switch { NoteKind.Happened => "ticked at the table as something that happened", NoteKind.Hinted => "a hint the party got", NoteKind.Revealed => "revealed to the party", _ => "the GM's note at the table" }}]\n{note.Text}\n"
                : $"\n[Part {n}, {p.Entry!.Source switch { "claude" => "written by an AI, so only what the GM answered counts", "table" => "a player's notes, which is how that player saw it", _ => "told by the GM" }}]\n{Links.Remaining(p.Entry.Text)}\n");
        return Links.Plain(b.ToString()) + said;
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
        var picked = session.PickedThreads(c).ToList();
        foreach (var t in picked) b.Append($"- {t.Key}\n");
        if (picked.Count == 0) b.Append("- none yet\n");
        return Links.Plain(b.ToString());
    }

    /// <summary>Step 3: the confirmed direction, the player characters, the picked threads only, and the current draft.</summary>
    public static string Concept(Campaign c, Session session)
    {
        var b = Start(c, session);
        if (!Planner.CanDraftConcept(session)) return Links.Plain(b.ToString());
        var picked = session.PickedThreads(c).ToList();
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
        Things(b, c, session);
        Drafted(b, session);
        return Links.Plain(b.ToString());
    }

    /// <summary>Step 4: the plan so far, and what could be a secret in it, each with the id to name it by.</summary>
    public static string Prep(Campaign c, Session session)
    {
        var b = Start(c, session);
        var picked = session.PickedThreads(c).ToList();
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
        Things(b, c, session);
        if (session.SuggestedScenes.Count > 0) b.Append("\nDRAFTS WAITING: scenes an AI drafted. The GM hasn't used or dismissed them yet.\n");
        foreach (var x in session.SuggestedScenes) b.Append($"- {x.Title}\n");
        Drafted(b, session);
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
        if (scene is not null) Things(b, c, [scene]);
        Log(b, session, "LOG SO FAR TONIGHT: what the GM noted while playing. Not canon until the debrief.");
        return Links.Plain(b.ToString());
    }

    private static void Log(StringBuilder b, Session session, string title)
    {
        b.Append($"\n{title}\n");
        foreach (var n in session.Log) b.Append($"- {n.At[(n.At.IndexOf('T') + 1)..]} [{n.Kind}] {n.Text}\n");
        if (session.Log.Count == 0) b.Append("- nothing yet\n");
    }

    private static void Scenes(StringBuilder b, Campaign c, Session session)
    {
        b.Append("\nPLANNED SCENES: a plan. None of it has happened unless it is marked.\n");
        var plan = ScenePlan.Of(session);
        foreach (var x in plan.All)
        {
            var at = plan.StepOf(x);
            var others = at < 0 ? [] : plan.Steps[at].Scenes.Where(o => o != x).Select(o => o.Title).ToList();
            b.Append($"- {(at < 0 ? "Any time" : $"Step {at + 1}")}: {x.Title}{(others.Count == 0 ? "" : $" ({(plan.Steps[at].Together ? "at the same time as" : "or instead")}: {string.Join("; ", others)})")}\n");
            foreach (var beat in x.Beats) b.Append($"  - {(beat.Happened ? "[happened tonight] " : "")}{beat.Text}\n");
            if (x.Cast.Count > 0) b.Append($"  In it: {string.Join("; ", x.Cast.Select(p => $"{c.Find(p.Thread)?.Title ?? p.Thread}{(string.IsNullOrWhiteSpace(p.Note) ? "" : $" ({p.Note})")}"))}\n");
        }
        if (session.Scenes.Count == 0) b.Append("- none yet\n");
    }

    private static void Drafted(StringBuilder b, Session session)
    {
        if (session.SuggestedThings.Count > 0) b.Append("\nDRAFTED ITEMS AND CREATURES WAITING: an AI made them up. The GM hasn't used or dismissed them yet.\n");
        foreach (var x in session.SuggestedThings) b.Append($"- {x.Title} [{(x.Kind == EntryKind.StatBlock ? "creature" : "item")}], {(x.Changes is null ? $"for {(string.IsNullOrEmpty(x.Scene) ? "no scene" : x.Scene)}" : $"new words for {x.Changes}")}: {Lines(x.Text)}\n");
    }

    /// <summary>What is in the scenes, the items and creatures the session has besides, and the keys to change those by.</summary>
    private static void Things(StringBuilder b, Campaign c, Session session)
    {
        var things = SessionThings.In(c, session);
        Things(b, c, session.Scenes, things.Select(t => t.Key));
        // Ideas aren't told about here, so they can't be changed from here either.
        var texts = things.SelectMany(t => SessionThings.Texts(c, t).Where(x => SessionThings.CanChange(c, x) && SessionThings.Entry(c, x)?.State != FactState.Idea).Select(x => (Thing: t, Key: x))).ToList();
        if (texts.Count > 0) b.Append("\nTEXTS THAT CAN BE CHANGED: the items and creatures of this session, each text with its key.\n");
        foreach (var (thing, key) in texts)
        {
            var words = Links.Said(SessionThings.Words(c, key)).ReplaceLineEndings(" ");
            b.Append($"- {key}: {thing.Title}, {(words.Length == 0 ? "nothing written yet" : $"\"{(words.Length > 60 ? words[..60] + "…" : words)}\"")}\n");
        }
    }

    /// <summary>What the places, items, stat blocks and rules in these scenes say. The people in them are told about apart.</summary>
    private static void Things(StringBuilder b, Campaign c, IEnumerable<Scene> scenes, IEnumerable<string>? more = null)
    {
        var keys = scenes.SelectMany(s => s.Cast).Select(x => c.Find(x.Thread)).Where(p => p is Entry || p is CampaignThread t && !ThreadType.Living.Contains(t.Type))
            .Select(p => p!.Key).Concat(more ?? []).Distinct().ToList();
        b.Append(Parts(c, new() { Named = keys }, "THINGS IN THE SCENES: places, items, creatures and rules. Each part says how certain it is."));
    }

    private static StringBuilder Start(Campaign c, Session s) =>
        new($"Campaign: {c.Name}\nSession: {s.Id}, {s.Title}\n{WhoKnows}");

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

    private static void Undecided(StringBuilder b, Session session) => Brief.Undecided(b, session.Direction?.Undecided ?? []);
}
