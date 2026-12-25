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

public class Fact
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string State { get; set; } = FactState.Idea;
    /// <summary>Who came up with it: gm, claude or table.</summary>
    public string? Source { get; set; }
    /// <summary>The session that made it canon.</summary>
    public string? Session { get; set; }
    public List<string> KnownBy { get; set; } = [];
    /// <summary>Fact ids: "f1" in the same file, or "threads/other#f1".</summary>
    public List<string> DependsOn { get; set; } = [];
    public string? Replaces { get; set; }
    /// <summary>Prepped but not used yet; available for a later session.</summary>
    public bool Shelved { get; set; }
    /// <summary>Something this fact was built on has changed.</summary>
    public bool Review { get; set; }
}

public class CampaignThread
{
    public string Type { get; set; } = "thread";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "open";
    public string? LastTouched { get; set; }
    public List<string> Links { get; set; } = [];
    public List<Fact> Facts { get; set; } = [];

    [YamlIgnore] public string Key { get; set; } = "";
    [YamlIgnore] public string Body { get; set; } = "";
}

public class DebriefItem
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Source { get; set; }
    /// <summary>The thread it belongs to, such as "threads/cassia".</summary>
    public string? Thread { get; set; }
    /// <summary>The existing fact it is about. Empty when it is new.</summary>
    public string? Fact { get; set; }
    public string Outcome { get; set; } = Campaigns.Outcome.Pending;
    /// <summary>What really happened, when the outcome is "changed".</summary>
    public string? Actual { get; set; }
    /// <summary>The party did not learn this, even though it happened.</summary>
    public bool Secret { get; set; }
    public bool Codified { get; set; }
}

public class Session
{
    public string Type { get; set; } = "session";
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Date { get; set; }
    public string Step { get; set; } = "interview";
    public List<DebriefItem> Items { get; set; } = [];

    [YamlIgnore] public string Key { get; set; } = "";
    [YamlIgnore] public string Body { get; set; } = "";
}

public class Campaign
{
    public string Slug { get; init; } = "";
    public string Name { get; init; } = "";
    public string Folder { get; init; } = "";
    public List<CampaignThread> Threads { get; } = [];
    public List<Session> Sessions { get; } = [];
    /// <summary>Files that could not be read. They are never written to.</summary>
    public List<string> Errors { get; } = [];
}
