using CampaignLoom.Campaigns;
using CampaignLoom.Chat;

namespace CampaignLoom.Modules.Sessions.Debriefing;

/// <summary>Something that happened, waiting for the GM to accept it. Existing is what it was in the plan.</summary>
public class Happening : Placing
{
    /// <summary>The notes from the table that say it. See <see cref="Story.Key"/>.</summary>
    public List<string> Notes { get; set; } = [];
    /// <summary>The item in the session's own list, if it is there already.</summary>
    public string? Item { get; set; }
    /// <summary>The players don't know it.</summary>
    public bool Secret { get; set; }
    /// <summary>The GM changed it, so an AI leaves it alone.</summary>
    public bool Edited { get; set; }
}

public record HappeningProposal(int Part, string? Words, string? Text, List<string>? On, string? Plan, bool Differently, bool Secret);
public record SortProposal(List<HappeningProposal>? Things, List<PageProposal>? NewPages, List<string>? Undecided);
public record PageProposal(string? Title, string? Type);

/// <summary>What accepting something changed. New pages have no file yet. The rest is saved after them.</summary>
public record Accepted(string? Problem = null, IReadOnlyList<CampaignThread>? New = null, IReadOnlyList<IPage>? Pages = null, IReadOnlyList<Entry>? Flagged = null);

/// <summary>
/// The list of what happened in a session. What was logged at the table is on it from the start, matched with the plan. The GM adds to it by selecting
/// words, which needs no AI, or asks an AI to go through it all. Accepting something is what makes it canon.
/// </summary>
public class Sorting : PlacingList<Happening>
{
    /// <summary>What an AI left alone, because the GM hasn't decided it.</summary>
    public List<string> Undecided { get; set; } = [];

    private static string PathFor(Campaign c, Session s) => Path.Combine(c.Folder, ".studio", "debrief", s.Id + ".json");

    /// <summary>The list as the GM left it, with what is new in the session's file.</summary>
    public static Sorting Load(Campaign c, Session s)
    {
        var list = Read<Sorting>(PathFor(c, s));
        list.Follow(c, s);
        return list;
    }

    public void Save(Campaign c, Session s) => Write(c, PathFor(c, s));

    /// <summary>Brings the list up to date with the session's file, which another window or an older version of the app may have changed. Safe to repeat.</summary>
    public void Follow(Campaign c, Session s)
    {
        var open = s.Items.Where(i => !i.Codified).ToList();
        var notes = s.Log.ToLookup(Story.Key);
        Things.RemoveAll(t => t.Item is not null && open.All(i => i.Id != t.Item)
            || t is { Item: null, Notes.Count: > 0 } && t.Notes.All(k => notes[k].All(n => n.Sorted)));

        // Answered before, in the debrief as it was until January 2027, or put on its list by hand.
        foreach (var i in open.Where(i => Things.All(t => t.Item != i.Id) && (i.Outcome is Outcome.Happened or Outcome.Changed || i is { Outcome: Outcome.Pending, Entry: null })))
        {
            var entry = Live(c, i.Entry);
            var thing = new Happening { Item = i.Id, Text = i.Outcome == Outcome.Changed ? i.Actual ?? "" : entry?.Text ?? i.Text, Existing = entry?.Id, Choice = i.Outcome == Outcome.Changed ? Clash.Replace : Clash.Same, Secret = i.Secret };
            thing.Notes.AddRange(s.Log.Where(n => entry is not null && n.Entry == entry.Id && n.Kind == NoteKind.Revealed || n.Text == i.Text).Select(Story.Key).Distinct());
            PutOn(c, thing, entry, i.Thread, null);
            Put(thing);
        }

        var planned = Planned(c, s);
        foreach (var scene in Story.Scenes(c, s))
        foreach (var n in scene.Notes.Where(n => !n.Sorted && Things.All(t => !t.Notes.Contains(Story.Key(n)))))
        {
            // A hint about a secret didn't give it away.
            var plan = n.Kind == NoteKind.Hinted ? null : Live(c, n.Entry) ?? (n.Kind == NoteKind.Happened ? Match(planned, n.Text) : null);
            if (plan is not null && Things.FirstOrDefault(t => t.Existing == plan.Id && !t.Skipped) is { } same) { same.Notes.Add(Story.Key(n)); continue; }
            var thing = new Happening { Notes = [Story.Key(n)], Text = plan?.Text ?? (n.Kind == NoteKind.Hinted ? $"The party got a hint: {n.Text}" : n.Text), Existing = plan?.Id, Choice = Clash.Same };
            PutOn(c, thing, plan ?? Live(c, n.Entry), n.Thread, scene.Scene);
            Put(thing);
        }
    }

    private void Put(Happening t)
    {
        t.Number = ++Last;
        Things.Add(t);
    }

    private void PutOn(Campaign c, Happening t, Entry? about, string? thread, Scene? scene)
    {
        if (about is not null) foreach (var p in EntryPages.Of(c, about)) Put(t, p.Key);
        if (Choices(c).Any(p => p.Key == thread)) Put(t, thread!);
        PutNamed(c, t);
        // Nobody is named in it. The scene's own story is the best guess, and the GM sees it before accepting.
        if (t.On.Count == 0 && Story.Cast(c, scene) is { } cast && (cast.Count == 1 ? cast : cast.Where(p => p.Type == ThreadType.Story).ToList()) is [var only]) Put(t, only.Key);
    }

    private static Entry? Live(Campaign c, string? id) => id is null ? null : c.Entries.FirstOrDefault(e => e.Id == id && e.State is not null and not FactState.Retired);

    /// <summary>What was planned and isn't settled: what the concept adds, and the secrets of the scenes.</summary>
    public static IReadOnlyList<Entry> Planned(Campaign c, Session s) =>
        (s.Concept?.Pieces ?? []).Where(p => p.Decision == Decision.Accepted).Select(p => p.Entry).Concat(s.Items.Where(i => !i.Codified).Select(i => i.Entry)).Concat(s.Scenes.SelectMany(x => x.Secrets))
            .Select(id => Live(c, id)).OfType<Entry>().Where(e => !e.Settled).Distinct().ToList();

    /// <summary>The planned entry that says what was ticked at the table. The plan often says more, so nearly all of the shorter one's words have to be in the longer one.</summary>
    private static Entry? Match(IReadOnlyList<Entry> planned, string text)
    {
        var mine = Journal.Words(text);
        return planned.Select(e => (Entry: e, Theirs: Journal.Words(e.Text))).Where(x => Math.Min(mine.Count, x.Theirs.Count) >= 3)
            .Select(x => (x.Entry, Score: (double)mine.Intersect(x.Theirs).Count() / Math.Min(mine.Count, x.Theirs.Count)))
            .Where(x => x.Score >= 0.75).OrderByDescending(x => x.Score).Select(x => x.Entry).FirstOrDefault();
    }

    /// <summary>What was planned, and nobody said that it happened. Only these still need an answer, and "keep it for later" is one.</summary>
    public IReadOnlyList<DebriefItem> NotUsed(Campaign c, Session s) => s.Items.Where(i => !i.Codified && Live(c, i.Entry) is not null
        && !Waiting.Any(t => t.Item == i.Id || t.Existing == i.Entry && t.Choice != Clash.Both)).ToList();

    /// <summary>The number of the thing that a note is on the list with.</summary>
    public int? NumberOf(TableNote n) => Waiting.FirstOrDefault(t => t.Notes.Contains(Story.Key(n)))?.Number;

    /// <summary>Puts words the GM selected on the list, with the pages they name. Gives what is wrong, or null.</summary>
    public string? Add(Campaign c, Session s, Entry part, int start, int end)
    {
        var picked = Journal.Pick(part, start, end);
        if (picked.Problem is not null) return picked.Problem;
        if (Waiting.Any(t => t.Part == part.Id && Find(part, t) is { } r && picked.Start < r.End && picked.End > r.Start)) return "Some of those words are already on the list.";
        var thing = new Happening { Part = part.Id, At = picked.Start, Words = part.Text[picked.Start..picked.End], Text = picked.Words.Trim(), Edited = true };
        // What is on the list for something already can't be it twice.
        if (Match([.. Planned(c, s).Where(e => Waiting.All(t => t.Existing != e.Id))], thing.Text) is { } plan) (thing.Existing, thing.Choice) = (plan.Id, Clash.Same);
        PutOn(c, thing, Live(c, thing.Existing), null, null);
        Put(thing);
        return null;
    }

    /// <summary>
    /// Makes it canon, on its pages. Nothing is saved here, and it stays on the list until <see cref="Done"/>, so that it isn't lost if saving fails.
    /// </summary>
    public Accepted Accept(Campaign c, Session s, Happening t)
    {
        if (string.IsNullOrWhiteSpace(t.Text)) return new("It needs some words.");
        var (on, fresh) = PagesOf(c, t);
        if (on.Count == 0) return new("Choose a page for it first.");
        var existing = t.Choice == Clash.Both ? null : ExistingFor(c, t);
        if (existing is not null && EntryPages.Home(c, existing) is not CampaignThread) return new("What it was in your plan isn't on a page any more. Choose “Not the same thing”.");
        var before = existing is null ? null : EntryPages.Home(c, existing);
        var text = t.Text.Trim().ReplaceLineEndings("\n");
        var part = s.Entries.FirstOrDefault(e => e.Id == t.Part);

        var item = s.Items.FirstOrDefault(i => !i.Codified && (i.Id == t.Item && (i.Entry is null || i.Entry == existing?.Id) || existing is not null && i.Entry == existing.Id));
        if (item is null) s.Items.Add(item = new() { Id = $"i{s.Items.Select(i => int.TryParse(i.Id.TrimStart('i'), out var n) ? n : 0).DefaultIfEmpty().Max() + 1}", Source = part is null ? "table" : "gm" });
        (item.Entry, item.Thread, item.Secret, item.Text, item.Actual, item.Outcome) = existing is null ? (null, on[0].Key, t.Secret, text, null, Outcome.Happened)
            : t.Choice == Clash.Replace ? (existing.Id, on[0].Key, t.Secret, existing.Text, text, Outcome.Changed) : (existing.Id, on[0].Key, t.Secret, text, null, Outcome.Happened);
        // A plan says what may happen, so what the GM accepts are the words for how it went.
        if (t.Choice == Clash.Same && existing is { Settled: false }) existing.Text = text;

        var result = Codifier.Apply(c, s, item);
        var made = c.Entries.First(e => e.Id == item.Entry);
        foreach (var page in on) { EntryPages.Put(c, made, page); page.LastTouched = s.Id; }
        foreach (var page in EntryPages.Of(c, made).Except(on).ToList()) EntryPages.TakeOff(c, made, page);

        foreach (var n in s.Log.Where(n => t.Notes.Contains(Story.Key(n)))) (n.Sorted, n.Entry) = (true, made.Id);
        // The words are crossed out where they were said, if they are still there.
        if (part is not null && Find(part, t) is { } at && Journal.Pick(part, at.Start, at.End) is { Problem: null } passage) Journal.Take(part, passage, made);
        return new(New: fresh, Pages: [.. new[] { s, before, EntryPages.Home(c, made) }.OfType<IPage>().Concat(result.Threads).Concat(on).Except(fresh).Distinct()], Flagged: result.Flagged);
    }

    /// <summary>Takes something off the list after it was saved.</summary>
    public void Done(Campaign c, Happening t) => TakeOff(c, t);

    /// <summary>Keeps something planned for a later session, or drops it. It is settled at once, because nothing becomes canon.</summary>
    public static Accepted Answer(Campaign c, Session s, DebriefItem shown, string outcome)
    {
        if (s.Items.FirstOrDefault(i => i.Id == shown.Id && !i.Codified) is not { } item || Live(c, item.Entry) is not { } entry) return new("That changed in the meantime.");
        // It may have been on a page that is gone.
        if (c.Threads.All(t => t.Key != item.Thread)) item.Thread = EntryPages.Home(c, entry)?.Key;
        item.Outcome = outcome;
        var result = Codifier.Apply(c, s, item);
        return result.Applied == 0 ? new("It isn't on a page, so it can't be settled here.") : new(Pages: [s, .. result.Threads], Flagged: result.Flagged);
    }

    /// <summary>Leaves something out. What it was in the plan is then listed as not used. True if the session has to be saved.</summary>
    public static bool Skip(Session s, Happening t)
    {
        t.Skipped = true;
        if (t.Item is null || s.Items.FirstOrDefault(i => i.Id == t.Item) is not { } item) return false;
        t.Item = null;
        if (item.Entry is null) s.Items.Remove(item); else (item.Outcome, item.Actual) = (Outcome.Pending, null);
        return true;
    }

    /// <summary>Everything that was said, numbered for an AI: the notes from the table, then the session's journal.</summary>
    public static IReadOnlyList<(TableNote? Note, Entry? Entry)> Parts(Campaign c, Session s) =>
        [.. Story.Scenes(c, s).SelectMany(x => x.Notes).Where(n => !n.Sorted).Select(n => ((TableNote?)n, (Entry?)null)), .. Journal.Parts(s).Select(e => ((TableNote?)null, (Entry?)e))];

    /// <summary>
    /// Puts an AI's suggestions on the list. One about a note improves what is there for it, unless the GM changed that. Gives how many things it
    /// added or improved, or null if the answer couldn't be read.
    /// </summary>
    public int? Read(Campaign c, Session s, IReadOnlyList<(TableNote? Note, Entry? Entry)> parts, string? block)
    {
        if (Proposals.Read<SortProposal>(block) is not { } answer) return null;
        var types = (answer.NewPages ?? []).Where(p => !string.IsNullOrWhiteSpace(p?.Title)).DistinctBy(p => p.Title!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(p => p.Title!.Trim(), p => p.Type is ThreadType.Story or ThreadType.Npc or ThreadType.Location or ThreadType.Loot ? p.Type : ThreadType.Npc, StringComparer.OrdinalIgnoreCase);
        var count = 0;
        var improved = new HashSet<Happening>();
        foreach (var p in answer.Things ?? [])
        {
            if (p is null || p.Part < 1 || p.Part > parts.Count || p.Text?.Trim() is not { Length: > 0 } text) continue;
            var (note, entry) = parts[p.Part - 1];
            var plan = Live(c, p.Plan) is { } e && Planned(c, s).Contains(e) ? e : null;
            var thing = new Happening { Part = entry?.Id ?? "", Words = p.Words?.Trim() ?? "" };
            if (entry is not null && Find(entry, thing) is { } at)
            {
                thing.At = at.Start;
                if (Things.Any(t => t.Part == entry.Id && Find(entry, t) is { } r && at.Start < r.End && at.End > r.Start)) continue;
            }
            if (Things.Any(t => !improved.Contains(t) && t.Text.Equals(text, StringComparison.OrdinalIgnoreCase) && (t.Skipped || t.Edited))) continue;

            var there = note is not null ? Things.FirstOrDefault(t => t.Notes.Contains(Story.Key(note))) : null;
            // Told twice, such as ticked at the table and then written down. It is still one thing.
            there ??= plan is null ? null : Waiting.FirstOrDefault(t => t.Existing == plan.Id && t.Choice != Clash.Both);
            if (there is not null && !improved.Contains(there))
            {
                if (there.Skipped || there.Edited) continue;
                if (entry is not null && there.Part.Length == 0) (there.Part, there.Words, there.At) = (thing.Part, thing.Words, thing.At);
                // A plan that another thing is already about stays with that one.
                if (plan is not null && Waiting.Any(t => t != there && t.Existing == plan.Id)) plan = null;
                thing = there;
                improved.Add(there);
            }
            else
            {
                // One note can tell several things. The first keeps the note.
                if (plan is not null && Waiting.Any(t => t.Existing == plan.Id)) plan = null;
                Put(thing);
                improved.Add(thing);
            }
            (thing.Text, thing.Secret, thing.Suggested) = (text, p.Secret, true);
            if (plan is not null) (thing.Existing, thing.Choice) = (plan.Id, p.Differently ? Clash.Replace : Clash.Same);
            var named = new Happening();
            foreach (var on in Proposals.Lines(p.On))
            {
                if (c.Threads.FirstOrDefault(t => t.Key.Equals(on, StringComparison.OrdinalIgnoreCase)) is { } page) { if (page.Type != ThreadType.Taste) Put(named, page.Key); }
                else if (types.TryGetValue(on, out var type)) Put(named, PageNamed(c, on, type));
                else if (Links.Resolve(c, on) is [CampaignThread { Type: not ThreadType.Taste } found]) Put(named, found.Key);
            }
            if (named.On.Count > 0) thing.On = named.On; else if (thing.On.Count == 0) PutOn(c, thing, plan, null, null);
            count++;
        }
        Undecided = Proposals.Lines(answer.Undecided);
        return count;
    }
}
