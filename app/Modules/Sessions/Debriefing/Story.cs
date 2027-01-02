using CampaignLoom.Campaigns;

namespace CampaignLoom.Modules.Sessions.Debriefing;

/// <summary>What was logged at the table during one scene. Without a scene, the app can't tell which one it was.</summary>
public sealed record StoryScene(Scene? Scene, IReadOnlyList<TableNote> Notes);

/// <summary>Something in the plan, and whether it came up.</summary>
public sealed record Planned(string Text, string Where, bool CameUp);

/// <summary>How a session is told: what was logged at the table, by scene, and then the session's own journal.</summary>
public static class Story
{
    /// <summary>What a note is called in the list of things to sort. A note has no name of its own in the file.</summary>
    public static string Key(TableNote n) => $"note:{n.At} {n.Text}";

    public static IReadOnlyList<StoryScene> Scenes(Campaign c, Session s)
    {
        var groups = new List<(Scene? Scene, List<TableNote> Notes)>();
        Scene? now = null;
        foreach (var n in s.Log)
        {
            // Only what was planned says which scene it belongs to. Anything noted after it was most likely in the same one.
            now = s.Scenes.FirstOrDefault(x => n.Kind == NoteKind.Happened && x.Beats.Any(b => b.Text.Trim() == n.Text))
                ?? (n.Entry is null || now?.Secrets.Contains(n.Entry) == true ? null : s.Scenes.FirstOrDefault(x => x.Secrets.Contains(n.Entry))) ?? now;
            if (groups.FindIndex(g => g.Scene == now) is >= 0 and var at) groups[at].Notes.Add(n); else groups.Add((now, [n]));
        }
        return groups.Select(g => new StoryScene(g.Scene, g.Notes)).ToList();
    }

    /// <summary>The pages of a scene's cast, for what was noted there without a name in it.</summary>
    public static IReadOnlyList<CampaignThread> Cast(Campaign c, Scene? scene) => scene is null ? []
        : scene.Cast.Select(x => c.Threads.FirstOrDefault(t => t.Key == x.Thread)).OfType<CampaignThread>().Where(t => t.Type != ThreadType.Taste).Distinct().ToList();

    /// <summary>A reminder of the plan: what the concept adds, then what might have happened in each scene.</summary>
    public static IReadOnlyList<Planned> Plan(Campaign c, Session s, Sorting list)
    {
        var pieces = (s.Concept?.Pieces ?? []).Where(p => p.Decision == Decision.Accepted).Select(p => new Planned(c.Entries.FirstOrDefault(e => e.Id == p.Entry)?.Text ?? p.Text, "In your concept",
            p.Entry is not null && (s.Log.Any(n => n.Entry == p.Entry && n.Kind != NoteKind.Hinted) || list.Waiting.Any(t => t.Existing == p.Entry && t.Choice != Clash.Both)
                || s.Items.Any(i => i is { Codified: true, Outcome: Outcome.Happened or Outcome.Changed } && (i.Entry == p.Entry || c.Entries.Any(e => e.Id == i.Entry && e.Replaces == p.Entry))))));
        return [.. pieces, .. s.Scenes.SelectMany(x => x.Beats.Select(b => new Planned(b.Text, x.Title, b.Happened)))];
    }
}
