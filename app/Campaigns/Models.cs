using YamlDotNet.Serialization;

namespace CampaignLoom.Campaigns;

public static class FactState
{
    public const string Idea = "idea", Prepped = "prepped", Working = "working", Canon = "canon", Retired = "retired";
    public static readonly string[] All = [Idea, Prepped, Working, Canon, Retired];

    public static string Label(string? state) => state switch
    {
        Idea => "Idea", Prepped => "Prep", Working => "Working canon", Canon => "Canon", Retired => "Dropped", _ => "Entry",
    };
}

public static class Outcome
{
    public const string Pending = "pending", Happened = "happened", Changed = "changed",
        NotYet = "not-yet", Dropped = "dropped";
    public static readonly string[] All = [Pending, Happened, Changed, NotYet, Dropped];
}

/// <summary>What an entry is, if it is something to have at hand. Without a kind it is only words.</summary>
public static class EntryKind
{
    public const string StatBlock = "stat-block", Table = "table", Map = "map", Handout = "handout", Rules = "rules";
    public static readonly string[] All = [StatBlock, Table, Map, Handout, Rules];

    public static string Label(string? kind) => kind switch
    {
        StatBlock => "Stat block", Table => "Table", Map => "Map", Handout => "Handout", Rules => "Rules", _ => "Entry",
    };

    public static string Plural(string kind) => kind switch { StatBlock => "Stat blocks", Table => "Tables", Map => "Maps", Handout => "Handouts", _ => Label(kind) };
}

/// <summary>Player characters, NPCs, places and items are threads too. A file without a type is a story thread.</summary>
public static class ThreadType
{
    public const string Story = "thread", Pc = "pc", Npc = "npc",
        Map = "map", Handout = "handout", StatBlock = "stat-block", Rules = "rules", Location = "location", Loot = "loot", Taste = "taste";
    /// <summary>What a session can be about.</summary>
    public static readonly string[] Living = [Story, Pc, Npc];
    /// <summary>Places and items have a history of their own. No session is planned around them.</summary>
    public static readonly string[] Things = [Location, Loot];
    /// <summary>What a new page can be.</summary>
    public static readonly string[] Offered = [.. Living, .. Things, Taste];
    /// <summary>These are kinds of entry since format 2. A page of this type still works, until the GM makes it an entry.</summary>
    public static readonly string[] Former = [Map, Handout, StatBlock, Rules];
    public static readonly string[] All = [.. Offered, .. Former];

    public static string Label(string type) => type switch
    {
        Pc => "Player character", Npc => "NPC", Map => "Map", Handout => "Handout", StatBlock => "Stat block",
        Rules => "Rules reference", Location => "Location", Loot => "Loot", Taste => "What the table enjoys", _ => "Story thread",
    };

    public static string Plural(string type) => type switch
    {
        Location => "Locations", _ => Former.Contains(type) ? EntryKind.Plural(type) : Label(type),
    };
}

public static class PickState
{
    public const string Suggested = "suggested", Picked = "picked", Passed = "passed";
    public static readonly string[] All = [Suggested, Picked, Passed];
}

public static class Decision
{
    public const string Pending = "pending", Accepted = "accepted", Idea = "idea", Dropped = "dropped";
    public static readonly string[] All = [Pending, Accepted, Idea, Dropped];
}

/// <summary>Something with a file of its own in the campaign folder.</summary>
public interface ICampaignFile
{
    /// <summary>Its file inside the campaign folder, without ".md".</summary>
    string Key { get; }
    List<ExtraField> Extra { get; set; }
    /// <summary>What the app would have written when this was read or saved, so it knows if anything was changed here. Null if it has no file yet.</summary>
    string? Saved { get; set; }
    /// <summary>What the file really said then, so a newer version of it is never overwritten.</summary>
    string? Seen { get; set; }
}

/// <summary>One thing written about the campaign, in a file of its own under entries/. One with a name can be linked to, like a page.</summary>
public class Entry : IPage
{
    public string Type { get; set; } = "entry";
    /// <summary>The pages that show it. The first is its home, which it is saved with. See <see cref="EntryPages"/>.</summary>
    public List<string> On { get; set; } = [];
    /// <summary>One of <see cref="EntryKind"/>, for something to have at hand. Only such an entry can be without a page.</summary>
    public string? Kind { get; set; }
    /// <summary>What it is called, so it can be linked to and put in a scene. Only for an entry with a kind.</summary>
    public string? Title { get; set; }
    public List<string> Aliases { get; set; } = [];
    /// <summary>The GM's own color for its name.</summary>
    public string? Color { get; set; }
    /// <summary>The page it was before, such as "threads/reedback". Whatever still points there finds this entry.</summary>
    public string? Was { get; set; }
    /// <summary>When it was written, such as "2026-12-25T18:40:05", or only the date.</summary>
    public string? Written { get; set; }
    /// <summary>One of <see cref="FactState"/>. Without one it is only a note.</summary>
    public string? State { get; set; }
    /// <summary>Who came up with it: gm, claude or table. For an AI other than Claude it is claude too, with its name in <see cref="Ai"/>.</summary>
    public string? Source { get; set; }
    /// <summary>The name of the AI that wrote it, unless that is Claude. A field of its own, so an app from before it still knows that no person wrote it.</summary>
    public string? Ai { get; set; }
    /// <summary>The session that made it canon.</summary>
    public string? Session { get; set; }
    /// <summary>The GM marked it canon, but it hasn't come up in play yet.</summary>
    public bool Early { get; set; }
    /// <summary>Who knows it: "party" for all the players, or the pages of chosen characters. Empty means only the GM. See <see cref="Knowledge"/>.</summary>
    public List<string> KnownBy { get; set; } = [];
    /// <summary>The ids of the entries it is built on.</summary>
    public List<string> DependsOn { get; set; } = [];
    /// <summary>The id of the entry this one took over from.</summary>
    public string? Replaces { get; set; }
    /// <summary>The id of the journal entry whose words this came from.</summary>
    public string? From { get; set; }
    /// <summary>The id of the entry this is another version of. Both can be live at once, and the GM picks one later. See <see cref="Versions"/>.</summary>
    public string? ForkOf { get; set; }
    /// <summary>Prepped but not used yet; available for a later session.</summary>
    public bool Shelved { get; set; }
    /// <summary>Something this was built on has changed.</summary>
    public bool Review { get; set; }

    /// <summary>Established in play. Only a debrief can change it after that.</summary>
    [YamlIgnore] public bool Settled => State == FactState.Canon && !Early;
    /// <summary>What to call the AI that wrote it.</summary>
    [YamlIgnore] public string Writer => Ai ?? "Claude";
    /// <summary>Its file, such as "entries/2026-12-25-the-ward". It never changes, even if the wording does.</summary>
    [YamlIgnore] public string Id { get; set; } = "";
    [YamlIgnore] public string Text { get; set; } = "";
    [YamlIgnore] public List<ExtraField> Extra { get; set; } = [];
    [YamlIgnore] public string Key => Id;
    [YamlIgnore] public IEnumerable<string> Names => Title is null ? [] : Aliases.Prepend(Title);
    string IPage.Title { get => Title ?? ""; set => Title = value; }
    string IPage.Body { get => Text; set => Text = value; }
    List<Entry> IPage.Entries => [];
    /// <summary>The file name, which is also its place on the page.</summary>
    [YamlIgnore] public string Name => Id[(Id.IndexOf('/') + 1)..];
    [YamlIgnore] public string? Saved { get; set; }
    [YamlIgnore] public string? Seen { get; set; }
    /// <summary>Its file says that it happened in play.</summary>
    [YamlIgnore] internal bool WasSettled { get; set; }
    /// <summary>A debrief decided what it is now. Nothing else can make something canon that happened in play, or take that back.</summary>
    [YamlIgnore] internal bool Debriefed { get; set; }

    /// <summary>Adds an entry to a page, under a file name nothing else in the campaign has.</summary>
    public static Entry New(Campaign c, IPage home, string text, string? source, string? state, string? title = null)
    {
        var now = DateTime.Now;
        var name = ThreadEditor.FileName(title ?? Links.Said(text), "entry");
        if (name.Length > 40) name = name[..40][..Math.Max(name[..40].LastIndexOf('-'), 1)];
        var id = $"entries/{now:yyyy-MM-dd}-{name}";
        bool Taken(string key) => c.Entries.Any(e => e.Id.Equals(key, StringComparison.OrdinalIgnoreCase))
            || c.Errors.Any(e => e.StartsWith(key + ".md:", StringComparison.OrdinalIgnoreCase));
        var free = id;
        for (var n = 2; Taken(free); n++) free = $"{id}-{n}";
        var entry = new Entry { Id = free, On = home is Unplaced ? [] : [home.Key], Title = title?.Trim(), Written = $"{now:yyyy-MM-ddTHH:mm:ss}", Text = text.Trim(), Source = source, State = state };
        home.Entries.Add(entry);
        return entry;
    }
}

/// <summary>A field the app doesn't know, kept exactly as it is written in the file.</summary>
public class ExtraField
{
    public string Name { get; init; } = "";
    /// <summary>The field's own lines of YAML, name included.</summary>
    public string Raw { get; init; } = "";
    /// <summary>The value, or null if it is a list or something else that has to be edited in the file.</summary>
    public string? Value { get; init; }
}

/// <summary>Anything with a page of its own that can be linked to: a thread, a player character, an NPC, a session or a brainstorm.</summary>
public interface IPage : ICampaignFile
{
    string Title { get; set; }
    /// <summary>The GM's free-form notes. They are never treated as facts.</summary>
    string Body { get; set; }
    /// <summary>The entries that have their home on this page. They are saved with it, each in its own file. <see cref="EntryPages.On"/> has all that it shows.</summary>
    List<Entry> Entries { get; }
    /// <summary>What a link can call it.</summary>
    IEnumerable<string> Names { get; }
}

/// <summary>Holds the entries that aren't on a page yet. It has no file and no address of its own.</summary>
public sealed class Unplaced : IPage
{
    public string Key => "";
    public string Title { get => "Not on a page yet"; set { } }
    public string Body { get => ""; set { } }
    public List<Entry> Entries { get; } = [];
    public IEnumerable<string> Names => [];
    public List<ExtraField> Extra { get => []; set { } }
    public string? Saved { get => null; set { } }
    public string? Seen { get => null; set { } }
}

public class CampaignThread : IPage
{
    public string Type { get; set; } = ThreadType.Story;
    public string Title { get; set; } = "";
    public List<string> Aliases { get; set; } = [];
    /// <summary>The GM's own description. It isn't a fact, so it has no certainty.</summary>
    public string? Summary { get; set; }
    /// <summary>Who plays them. Only for a player character.</summary>
    public string? Player { get; set; }
    /// <summary>What they are in a few words. Only for an NPC.</summary>
    public string? Role { get; set; }
    public string Status { get; set; } = "open";
    public string? LastTouched { get; set; }
    public List<string> Links { get; set; } = [];
    /// <summary>The GM's color for it, such as "#62a8ff". It is only for telling pages apart, and Claude isn't told.</summary>
    public string? Color { get; set; }

    /// <summary>The file name, which is also its address in the app.</summary>
    [YamlIgnore] public string Name => Key[(Key.IndexOf('/') + 1)..];
    /// <summary>A story, a player character or an NPC, and not a resource.</summary>
    [YamlIgnore] public bool IsLiving => ThreadType.Living.Contains(Type);
    /// <summary>Resolved and dropped threads keep their pages but are not planned around. Neither are resources.</summary>
    [YamlIgnore] public bool IsLive => IsLiving && Status is "open" or "dormant";

    /// <summary>The entries that belong to this thread. They are saved with it, each in its own file.</summary>
    [YamlIgnore] public List<Entry> Entries { get; set; } = [];

    [YamlIgnore] public string Key { get; set; } = "";
    [YamlIgnore] public string Body { get; set; } = "";
    [YamlIgnore] public List<ExtraField> Extra { get; set; } = [];
    [YamlIgnore] public string? Saved { get; set; }
    [YamlIgnore] public string? Seen { get; set; }
    [YamlIgnore] public IEnumerable<string> Names => Aliases.Prepend(Title);
}

public class DebriefItem
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Source { get; set; }
    /// <summary>The thread it belongs to, such as "threads/mirena".</summary>
    public string? Thread { get; set; }
    /// <summary>The existing entry it is about. Empty when it is new.</summary>
    public string? Entry { get; set; }
    public string Outcome { get; set; } = Campaigns.Outcome.Pending;
    /// <summary>What really happened, when the outcome is "changed".</summary>
    public string? Actual { get; set; }
    /// <summary>The party did not learn this, even though it happened.</summary>
    public bool Secret { get; set; }
    public bool Codified { get; set; }
}

/// <summary>Where the GM wants the next session to go. Later steps read it only once it is confirmed.</summary>
public class Direction
{
    public string? Tone { get; set; }
    public List<string> Goals { get; set; } = [];
    public List<string> MustHaves { get; set; } = [];
    public List<string> Spotlight { get; set; } = [];
    /// <summary>Questions the GM is leaving open. Claude is told not to settle them. Carried to the next session.</summary>
    public List<string> Undecided { get; set; } = [];
    public bool Confirmed { get; set; }

    [YamlIgnore] public bool IsBlank => string.IsNullOrWhiteSpace(Tone) && Goals.Count + MustHaves.Count + Spotlight.Count == 0;
}

/// <summary>A thread considered for the session, and what the GM decided about it.</summary>
public class ThreadPick
{
    public string Thread { get; set; } = "";
    public string? Reason { get; set; }
    public string State { get; set; } = PickState.Suggested;
}

public class ConceptDraft
{
    public string? Title { get; set; }
    public string? Summary { get; set; }
}

/// <summary>One thing the concept adds to the campaign. Approving the concept turns it into an entry.</summary>
public class ConceptPiece
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Source { get; set; }
    public string? Thread { get; set; }
    public string Decision { get; set; } = Campaigns.Decision.Pending;
    /// <summary>The entry it was saved as. Empty until the concept is approved.</summary>
    public string? Entry { get; set; }
}

public class Concept
{
    public string? Title { get; set; }
    public string? Summary { get; set; }
    /// <summary>Claude's latest wording, waiting for the GM to use or dismiss it.</summary>
    public ConceptDraft? Suggested { get; set; }
    public List<ConceptPiece> Pieces { get; set; } = [];
    public bool Approved { get; set; }
}

/// <summary>Someone or something the GM wants at hand during a scene.</summary>
public class SceneCast
{
    public string Thread { get; set; } = "";
    /// <summary>Where they are or what they are doing, in a few words.</summary>
    public string? Note { get; set; }
}

public class SceneBeat
{
    public string Text { get; set; } = "";
    public bool Happened { get; set; }
}

/// <summary>One scene of the plan. It is prep: nothing in it has happened.</summary>
public class Scene
{
    public string Title { get; set; } = "";
    public string? ReadAloud { get; set; }
    /// <summary>What might happen.</summary>
    public List<SceneBeat> Beats { get; set; } = [];
    public List<SceneCast> Cast { get; set; } = [];
    /// <summary>The ids of the entries that are secrets in this scene.</summary>
    public List<string> Secrets { get; set; } = [];
}

/// <summary>Scenes that share one step of the plan, by title. They are a choice, unless they happen together.</summary>
public class SceneGroup
{
    public List<string> Scenes { get; set; } = [];
    public bool Together { get; set; }
}

public static class NoteKind
{
    public const string Note = "note", Happened = "happened", Hinted = "hinted", Revealed = "revealed", Used = "used";
    public static readonly string[] All = [Note, Happened, Hinted, Revealed, Used];
}

/// <summary>What happened on one thread, in the GM's words. The debrief adds it to that thread's journal.</summary>
public class Recap
{
    public string Thread { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>An item or creature that an AI made up for a scene. It is nothing in the campaign until the GM uses it.</summary>
public class ThingDraft
{
    /// <summary>"loot" or "stat-block".</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>The title of the scene it is for.</summary>
    public string? Scene { get; set; }
    /// <summary>Where it is, who it is for, or how many there are.</summary>
    public string? Note { get; set; }
    /// <summary>The entry or page whose words this would change. Empty for something new.</summary>
    public string? Changes { get; set; }
}

/// <summary>Something logged while playing. It is raw material for the debrief, not canon.</summary>
public class TableNote
{
    /// <summary>When, such as "2026-12-26T20:14:05".</summary>
    public string At { get; set; } = "";
    public string Kind { get; set; } = NoteKind.Note;
    public string Text { get; set; } = "";
    /// <summary>The entry it is about.</summary>
    public string? Entry { get; set; }
    public string? Thread { get; set; }
    /// <summary>The GM dealt with it in the debrief.</summary>
    public bool Sorted { get; set; }
}

public class Session : IPage
{
    public string Type { get; set; } = "session";
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Date { get; set; }
    public string Step { get; set; } = "interview";
    public Direction? Direction { get; set; }
    /// <summary>Claude's latest direction, waiting for the GM to use or dismiss it.</summary>
    public Direction? SuggestedDirection { get; set; }
    public List<ThreadPick> Picks { get; set; } = [];
    public Concept? Concept { get; set; }
    public List<Scene> Scenes { get; set; } = [];
    /// <summary>
    /// The scenes that share a step, and the ones that can come at any time. ScenePlan reads and writes both.
    /// They are up here and not with each scene for the same reason as <see cref="Ai"/>.
    /// </summary>
    public List<SceneGroup> SceneGroups { get; set; } = [];
    public List<string> AnyTime { get; set; } = [];
    /// <summary>Claude's scenes, waiting for the GM to use or dismiss each one.</summary>
    public List<Scene> SuggestedScenes { get; set; } = [];
    /// <summary>Claude's items and creatures, waiting the same way. They are up here and not in their scene, because an older app can't read a scene with a new field.</summary>
    public List<ThingDraft> SuggestedThings { get; set; } = [];
    /// <summary>Items and creatures the GM wants in this session that have no scene yet.</summary>
    public List<SceneCast> Things { get; set; } = [];
    /// <summary>The scene the GM is on, counted from 0.</summary>
    public int SceneAt { get; set; }
    public List<TableNote> Log { get; set; } = [];
    public List<DebriefItem> Items { get; set; } = [];
    public List<Recap> Recaps { get; set; } = [];

    /// <summary>
    /// The names of the AIs that suggested something here, unless that was Claude. The key is the id of a piece, a thread, or "direction",
    /// "concept", "scenes" or "things" for a draft. It is up here and not with each of them, because an older app can't read a session with a new field deeper down.
    /// </summary>
    public Dictionary<string, string> Ai { get; set; } = [];

    /// <summary>Remembers which AI suggested it. Null is Claude.</summary>
    public void Credit(string key, string? ai)
    {
        if (ai is null) Ai.Remove(key); else Ai[key] = ai;
    }

    public string WriterOf(string key) => Ai.GetValueOrDefault(key) ?? "Claude";

    /// <summary>The number in the id, so s10 sorts after s9.</summary>
    [YamlIgnore] public int Number => int.TryParse(Id.TrimStart('s'), out var n) ? n : 0;

    /// <summary>The threads the GM chose for it.</summary>
    public IEnumerable<CampaignThread> PickedThreads(Campaign c) =>
        c.Threads.Where(t => Picks.Any(p => p.Thread == t.Key && p.State == PickState.Picked));

    [YamlIgnore] public string Key { get; set; } = "";
    [YamlIgnore] public string Body { get; set; } = "";
    /// <summary>Its journal. Anything that becomes an idea, prep or canon goes to a thread instead.</summary>
    [YamlIgnore] public List<Entry> Entries { get; set; } = [];
    [YamlIgnore] public List<ExtraField> Extra { get; set; } = [];
    [YamlIgnore] public string? Saved { get; set; }
    [YamlIgnore] public string? Seen { get; set; }
    [YamlIgnore] public IEnumerable<string> Names =>
        new[] { Title, Id, $"Session {Number}" }.Distinct(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The GM thinking out loud, alone or with Claude, before anything has a place. Each part is an entry of its own and says who wrote it.
/// </summary>
public class Brainstorm : IPage
{
    /// <summary>Its name until the GM has written something.</summary>
    public const string Unnamed = "New brainstorm";

    public string Type { get; set; } = "brainstorm";
    public string Title { get; set; } = "";
    /// <summary>When, such as "2026-12-27T20:12:05".</summary>
    public string? Started { get; set; }
    /// <summary>The page the GM was on. It doesn't decide where anything in it goes.</summary>
    public string? StartedOn { get; set; }
    /// <summary>The GM is done with it. It stays in the campaign, but out of the lists until they want it back.</summary>
    public bool Archived { get; set; }

    /// <summary>The file name, which is also its address in the app.</summary>
    [YamlIgnore] public string Name => Key[(Key.IndexOf('/') + 1)..];
    [YamlIgnore] public string Key { get; set; } = "";
    [YamlIgnore] public string Body { get; set; } = "";
    /// <summary>Its parts in the order they were said, without what was dropped.</summary>
    public IReadOnlyList<Entry> Parts() => Entries.Where(e => e.State != FactState.Retired)
        .OrderBy(e => e.Written, StringComparer.Ordinal).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();

    /// <summary>Its parts. Anything that becomes an idea, prep or canon goes to a thread instead.</summary>
    [YamlIgnore] public List<Entry> Entries { get; set; } = [];
    [YamlIgnore] public List<ExtraField> Extra { get; set; } = [];
    [YamlIgnore] public string? Saved { get; set; }
    [YamlIgnore] public string? Seen { get; set; }
    [YamlIgnore] public IEnumerable<string> Names => [Title];
}

/// <summary>A folder in the left column. The GM names it and decides what goes in it.</summary>
public class Folder
{
    public string Name { get; set; } = "";
    /// <summary>The keys of its pages, in order.</summary>
    public List<string> Pages { get; set; } = [];
}

public class Campaign
{
    public string Slug { get; init; } = "";
    public string Name { get; init; } = "";
    public string Folder { get; init; } = "";
    /// <summary>Why it can't be opened. Then nothing but its name was read, and nothing is written to it.</summary>
    public string? Closed { get; init; }
    public List<Folder> Topics { get; set; } = [];
    /// <summary>What topics.md said when it was read or saved.</summary>
    internal string? TopicsSeen { get; set; }
    public List<CampaignThread> Threads { get; } = [];
    public List<Session> Sessions { get; } = [];
    public List<Brainstorm> Brainstorms { get; } = [];
    /// <summary>Where stat blocks and such are until the GM puts them on a page.</summary>
    public Unplaced Unplaced { get; } = new();
    public IEnumerable<Entry> Entries => Pages.Append(Unplaced).SelectMany(p => p.Entries);
    /// <summary>The entries with a name of their own that are still in use.</summary>
    public IEnumerable<Entry> Named => Entries.Where(e => e.Title is not null && e.State != FactState.Retired);
    public IEnumerable<IPage> Pages => Threads.Concat<IPage>(Sessions).Concat(Brainstorms);
    /// <summary>The page or entry with this key, also when it was a page before and is an entry now.</summary>
    public IPage? Find(string? key) => key is null ? null : Pages.FirstOrDefault(p => p.Key == key) ?? Entries.FirstOrDefault(e => e.Id == key) ?? Entries.FirstOrDefault(e => e.Was == key);
    /// <summary>Files that could not be read. They are never written to.</summary>
    public List<string> Errors { get; } = [];
}
