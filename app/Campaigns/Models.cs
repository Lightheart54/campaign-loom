using YamlDotNet.Serialization;

namespace GmStudio.Campaigns;

public static class FactState
{
    public const string Idea = "idea", Prepped = "prepped", Canon = "canon", Retired = "retired";
    public static readonly string[] All = [Idea, Prepped, Canon, Retired];
}

public static class Outcome
{
    public const string Pending = "pending", Happened = "happened", Changed = "changed",
        NotYet = "not-yet", Dropped = "dropped";
    public static readonly string[] All = [Pending, Happened, Changed, NotYet, Dropped];
}

/// <summary>Player characters and NPCs are threads too. A file without a type is a story thread.</summary>
public static class ThreadType
{
    public const string Story = "thread", Pc = "pc", Npc = "npc";
    public static readonly string[] All = [Story, Pc, Npc];

    public static string Label(string type) => type switch { Pc => "Player character", Npc => "NPC", _ => "Story thread" };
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
}

/// <summary>One thing written about the campaign, in a file of its own under entries/.</summary>
public class Entry : ICampaignFile
{
    public string Type { get; set; } = "entry";
    /// <summary>The pages that show it. The first is the thread it belongs to.</summary>
    public List<string> On { get; set; } = [];
    /// <summary>When it was written, such as "2026-12-25T18:40:05", or only the date.</summary>
    public string? Written { get; set; }
    /// <summary>One of <see cref="FactState"/>. Without one it is only a note.</summary>
    public string? State { get; set; }
    /// <summary>Who came up with it: gm, claude or table.</summary>
    public string? Source { get; set; }
    /// <summary>The session that made it canon.</summary>
    public string? Session { get; set; }
    public List<string> KnownBy { get; set; } = [];
    /// <summary>The ids of the entries it is built on.</summary>
    public List<string> DependsOn { get; set; } = [];
    /// <summary>The id of the entry this one took over from.</summary>
    public string? Replaces { get; set; }
    /// <summary>The id of the journal entry whose words this came from.</summary>
    public string? From { get; set; }
    /// <summary>Prepped but not used yet; available for a later session.</summary>
    public bool Shelved { get; set; }
    /// <summary>Something this was built on has changed.</summary>
    public bool Review { get; set; }

    /// <summary>Its file, such as "entries/2026-12-25-the-ward". It never changes, even if the wording does.</summary>
    [YamlIgnore] public string Id { get; set; } = "";
    [YamlIgnore] public string Text { get; set; } = "";
    [YamlIgnore] public List<ExtraField> Extra { get; set; } = [];
    [YamlIgnore] public string Key => Id;
    /// <summary>The file name, which is also its place on the page.</summary>
    [YamlIgnore] public string Name => Id[(Id.IndexOf('/') + 1)..];
    /// <summary>What its file said when it was read or saved. Null if it has no file yet.</summary>
    [YamlIgnore] public string? Saved { get; set; }

    /// <summary>Adds an entry to a thread, under a file name nothing else in the campaign has.</summary>
    public static Entry New(Campaign c, CampaignThread home, string text, string? source, string? state)
    {
        var now = DateTime.Now;
        var name = ThreadEditor.FileName(text);
        if (name.Length > 40) name = name[..40][..Math.Max(name[..40].LastIndexOf('-'), 1)];
        var id = $"entries/{now:yyyy-MM-dd}-{name}";
        bool Taken(string key) => c.Entries.Any(e => e.Id.Equals(key, StringComparison.OrdinalIgnoreCase))
            || c.Errors.Any(e => e.StartsWith(key + ".md:", StringComparison.OrdinalIgnoreCase));
        var free = id;
        for (var n = 2; Taken(free); n++) free = $"{id}-{n}";
        var entry = new Entry { Id = free, On = [home.Key], Written = $"{now:yyyy-MM-ddTHH:mm:ss}", Text = text.Trim(), Source = source, State = state };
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

/// <summary>Anything with a page of its own that can be linked to: a thread, a player character, an NPC or a session.</summary>
public interface IPage : ICampaignFile
{
    string Title { get; set; }
    /// <summary>The GM's free-form notes. They are never treated as facts.</summary>
    string Body { get; set; }
    /// <summary>What a link can call it.</summary>
    IEnumerable<string> Names { get; }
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

    /// <summary>The file name, which is also its address in the app.</summary>
    [YamlIgnore] public string Name => Key[(Key.IndexOf('/') + 1)..];
    /// <summary>Resolved and dropped threads stay on the board but are not planned around.</summary>
    [YamlIgnore] public bool IsLive => Status is "open" or "dormant";

    /// <summary>The entries that belong to this thread. They are saved with it, each in its own file.</summary>
    [YamlIgnore] public List<Entry> Entries { get; set; } = [];

    [YamlIgnore] public string Key { get; set; } = "";
    [YamlIgnore] public string Body { get; set; } = "";
    [YamlIgnore] public List<ExtraField> Extra { get; set; } = [];
    [YamlIgnore] public IEnumerable<string> Names => Aliases.Prepend(Title);
}

public class DebriefItem
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Source { get; set; }
    /// <summary>The thread it belongs to, such as "threads/cassia".</summary>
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
    public List<DebriefItem> Items { get; set; } = [];

    /// <summary>The number in the id, so s10 sorts after s9.</summary>
    [YamlIgnore] public int Number => int.TryParse(Id.TrimStart('s'), out var n) ? n : 0;

    [YamlIgnore] public string Key { get; set; } = "";
    [YamlIgnore] public string Body { get; set; } = "";
    [YamlIgnore] public List<ExtraField> Extra { get; set; } = [];
    [YamlIgnore] public IEnumerable<string> Names =>
        new[] { Title, Id, $"Session {Number}" }.Distinct(StringComparer.OrdinalIgnoreCase);
}

public class Campaign
{
    public string Slug { get; init; } = "";
    public string Name { get; init; } = "";
    public string Folder { get; init; } = "";
    public List<CampaignThread> Threads { get; } = [];
    public List<Session> Sessions { get; } = [];
    public IEnumerable<Entry> Entries => Threads.SelectMany(t => t.Entries);
    public IEnumerable<IPage> Pages => Threads.Concat<IPage>(Sessions);
    /// <summary>Files that could not be read. They are never written to.</summary>
    public List<string> Errors { get; } = [];
}
