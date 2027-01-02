using CampaignLoom.Campaigns;

namespace CampaignLoom.Modules.Sessions.AtTheTable;

/// <summary>Running a session. Everything here is a log for the debrief. Nothing here is canon.</summary>
public static class Table
{
    public static Scene? Current(Session s) => s.Scenes.Count == 0 ? null : s.Scenes[Math.Clamp(s.SceneAt, 0, s.Scenes.Count - 1)];

    /// <summary>
    /// The scene to show for the next step or the one before. From a scene that can come at any time, back is the step the GM was on, and
    /// next is the one after it. If that isn't known, it is the last step where something happened.
    /// </summary>
    public static Scene? Next(Session s, int by, int? last = null)
    {
        if (Current(s) is not { } now) return null;
        var plan = ScenePlan.Of(s);
        var at = plan.StepOf(now);
        if (at >= 0) return plan.Steps.ElementAtOrDefault(at + by)?.Scenes[0];
        var from = last ?? plan.Steps.FindLastIndex(x => x.Scenes.Any(y => y.Beats.Any(b => b.Happened)));
        return plan.Steps.ElementAtOrDefault(by < 0 ? Math.Max(from, 0) : from + 1)?.Scenes[0];
    }

    public static TableNote? Note(Session s, string? text, string kind = NoteKind.Note, Entry? about = null, string? thread = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var note = new TableNote { At = $"{DateTime.Now:yyyy-MM-ddTHH:mm:ss}", Kind = kind, Text = text.Trim(), Entry = about?.Id, Thread = thread };
        s.Log.Add(note);
        if (s.Step == "prep") s.Step = "run";
        return note;
    }

    /// <summary>
    /// Checks off something that might happen, or takes that back along with its note. The screen may still be showing the session
    /// as it was before the last save, so the beat is looked up in this one.
    /// </summary>
    public static void Mark(Session s, SceneBeat shown)
    {
        var all = s.Scenes.SelectMany(x => x.Beats).ToList();
        if ((all.Contains(shown) ? shown : (Current(s)?.Beats ?? []).Concat(all).FirstOrDefault(b => b.Text == shown.Text)) is not { } beat) return;
        beat.Happened = !beat.Happened;
        if (beat.Happened) Note(s, beat.Text, NoteKind.Happened);
        else if (s.Log.FindLastIndex(n => !n.Sorted && n.Kind == NoteKind.Happened && n.Text == beat.Text.Trim()) is >= 0 and var at) s.Log.RemoveAt(at);
    }

    /// <summary>Takes a note back, and the check mark that came with it.</summary>
    public static void Remove(Session s, TableNote shown)
    {
        var at = s.Log.IndexOf(shown);
        if (at < 0) at = s.Log.FindIndex(n => n.At == shown.At && n.Kind == shown.Kind && n.Text == shown.Text && n.Entry == shown.Entry);
        if (at < 0) return;
        s.Log.RemoveAt(at);
        if (shown.Kind == NoteKind.Happened) foreach (var b in s.Scenes.SelectMany(x => x.Beats).Where(b => b.Text.Trim() == shown.Text)) b.Happened = false;
    }

    public static bool Logged(Session s, Entry secret, string kind) => s.Log.Any(n => n.Entry == secret.Id && n.Kind == kind);

    /// <summary>Logs that a secret was hinted at or came out. A second tap takes it back.</summary>
    public static void Tap(Campaign c, Session s, Entry secret, string kind)
    {
        if (s.Log.FindLastIndex(n => !n.Sorted && n.Entry == secret.Id && n.Kind == kind) is >= 0 and var at) s.Log.RemoveAt(at);
        else if (!Logged(s, secret, kind)) Note(s, Links.Said(secret.Text), kind, secret, c.Threads.FirstOrDefault(t => t.Entries.Any(e => e.Id == secret.Id))?.Key);
    }

    /// <summary>What not every player knows, on the threads this session uses and in its scenes.</summary>
    public static IReadOnlyList<Entry> Secrets(Campaign c, Session s)
    {
        var named = s.Scenes.SelectMany(x => x.Secrets).ToHashSet();
        var used = s.Picks.Where(p => p.State == PickState.Picked).Select(p => p.Thread).Concat(s.Scenes.SelectMany(x => x.Cast).Select(x => x.Thread)).ToHashSet();
        return c.Threads.SelectMany(t => t.Entries).Where(e => named.Contains(e.Id) || EntryPages.Of(c, e).Any(p => used.Contains(p.Key)))
            .Where(e => IsSecret(e) && (e.Kind is null || named.Contains(e.Id))).OrderByDescending(e => named.Contains(e.Id)).ToList();
    }

    public static bool IsSecret(Entry e) => e.State is FactState.Prepped or FactState.Working or FactState.Canon && !Knowledge.IsPublic(e);

    /// <summary>What is in this session's scenes or on a page the session uses, and what the rest of the campaign has.</summary>
    public sealed record Listed(IReadOnlyList<IPage> Here, IReadOnlyList<IPage> Rest);

    /// <summary>The pages of these types and the entries of these kinds, with this session's apart from the rest of the campaign.</summary>
    public static Listed List(Campaign c, Session s, string[] types, string[] kinds)
    {
        var inScenes = s.Scenes.SelectMany(x => x.Cast).Concat(s.Things).Select(x => c.Find(x.Thread)).OfType<IPage>().Distinct().ToList();
        // The stat block that a character's card opens belongs to the session too.
        inScenes.AddRange(inScenes.OfType<CampaignThread>().Select(t => StatBlock(c, t)).OfType<IPage>().Except(inScenes).ToList());
        var used = inScenes.Concat(s.PickedThreads(c)).ToHashSet();
        var beside = used.OfType<CampaignThread>().SelectMany(t => ThreadEditor.Related(c, t)).ToHashSet<IPage>();

        var all = c.Threads.Where(t => types.Contains(t.Type)).Concat<IPage>(c.Entries.Where(e => e.State != FactState.Retired && kinds.Contains(e.Kind)))
            .OrderBy(p => inScenes.IndexOf(p) is >= 0 and var at ? at : int.MaxValue).ThenBy(p => beside.Contains(p) ? 0 : 1).ThenBy(p => p.Title).ToList();
        bool Here(IPage p) => used.Contains(p) || p is Entry e && EntryPages.Of(c, e).Any(used.Contains);
        return new(all.Where(Here).ToList(), all.Where(p => !Here(p)).ToList());
    }

    /// <summary>The scenes this is in, in order.</summary>
    public static IEnumerable<Scene> ScenesWith(Campaign c, Session s, IPage page) => s.Scenes.Where(x => x.Cast.Any(w => c.Find(w.Thread) == page));

    /// <summary>Who and what is in a scene, in parts: people and places, items, creatures, and rules. Parts with nothing in them are left out.</summary>
    public static IReadOnlyList<(string Part, IReadOnlyList<(SceneCast Who, IPage? Page)> Cast)> Parts(Campaign c, Scene scene) =>
        scene.Cast.Select(x => (Who: x, Page: c.Find(x.Thread))).GroupBy(x => PartOf(x.Page)).OrderBy(g => Array.IndexOf(AllParts, g.Key))
            .Select(g => (g.Key, (IReadOnlyList<(SceneCast, IPage?)>)g.ToList())).ToList();

    public const string People = "People and places", Items = "Items", Creatures = "Creatures", Rules = "Rules and tables";
    private static readonly string[] AllParts = [People, Items, Creatures, Rules];

    private static string PartOf(IPage? page) => (page is Entry e ? e.Kind : (page as CampaignThread)?.Type) switch
    {
        ThreadType.Loot or EntryKind.Handout => Items, EntryKind.StatBlock => Creatures, EntryKind.Rules or EntryKind.Table => Rules, _ => People,
    };

    /// <summary>A stat block that shows on this page, or that it links to. It can also be a page, from before format 2.</summary>
    public static IPage? StatBlock(Campaign c, CampaignThread t)
    {
        if (t.Type == ThreadType.StatBlock) return t;
        static bool Is(Entry e) => e is { Kind: EntryKind.StatBlock, State: not FactState.Retired };
        return EntryPages.On(c, t).FirstOrDefault(Is) ?? Links.All(c).Where(r => r.IsOn(t) && r.Targets.Count == 1).Select(r => r.Targets[0]).OfType<Entry>().FirstOrDefault(Is)
            ?? (IPage?)ThreadEditor.Related(c, t).FirstOrDefault(o => o.Type == ThreadType.StatBlock);
    }

    /// <summary>
    /// Starts the debrief with everything the plan expected, still unanswered. What the GM marked revealed is answered already,
    /// and can still be changed. Safe to repeat.
    /// </summary>
    public static void StartDebrief(Campaign c, Session s)
    {
        foreach (var piece in s.Concept?.Pieces.Where(p => p is { Decision: Decision.Accepted, Entry: not null }) ?? [])
            if (Find(c, piece.Entry) is { Settled: false }) Expect(c, s, piece.Entry!, piece.Text);
        foreach (var note in s.Log.Where(n => n is { Sorted: false, Kind: NoteKind.Revealed, Entry: not null }))
        {
            if (Find(c, note.Entry) is not { } entry || Expect(c, s, entry.Id, entry.Text) is not { } item) continue;
            if (item.Outcome == Outcome.Pending) item.Outcome = Outcome.Happened;
            note.Sorted = true;
        }
        s.Step = "debrief";
    }

    /// <summary>Puts a note on the debrief list as something to confirm.</summary>
    public static DebriefItem Expect(Session s, TableNote note)
    {
        note.Sorted = true;
        return Add(s, note.Kind == NoteKind.Hinted ? $"The party got a hint: {note.Text}" : note.Text, note.Kind == NoteKind.Hinted ? null : note.Thread, null);
    }

    private static DebriefItem? Expect(Campaign c, Session s, string entry, string text) =>
        s.Items.FirstOrDefault(i => i.Entry == entry && !i.Codified)
            ?? (c.Threads.FirstOrDefault(t => t.Entries.Any(e => e.Id == entry)) is { } home ? Add(s, text, home.Key, entry) : null);

    private static DebriefItem Add(Session s, string text, string? thread, string? entry)
    {
        var next = s.Items.Select(i => int.TryParse(i.Id.TrimStart('i'), out var n) ? n : 0).DefaultIfEmpty().Max() + 1;
        var item = new DebriefItem { Id = $"i{next}", Text = text, Source = "table", Thread = thread, Entry = entry };
        s.Items.Add(item);
        return item;
    }

    private static Entry? Find(Campaign c, string? id) => c.Entries.FirstOrDefault(e => e.Id == id);
}
