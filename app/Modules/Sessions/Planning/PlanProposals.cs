using CampaignLoom.Campaigns;
using CampaignLoom.Chat;
using CampaignLoom.Modules.Sessions.AtTheTable;

namespace CampaignLoom.Modules.Sessions.Planning;

public record DirectionProposal(string? Tone, List<string>? Goals, List<string>? MustHaves, List<string>? Spotlight, List<string>? Undecided);
public record PieceProposal(string? Text, string? Thread, string? Replaces);
public record CastProposal(string? Thread, string? Note);
public record SceneProposal(string? Title, string? ReadAloud, List<string>? Beats, List<CastProposal>? Cast, List<string>? Secrets, string? Make = null);
/// <summary>An item or creature, in the same block as the scenes. Make says which, and a scene has none.</summary>
public record ThingProposal(string? Make, string? Title, string? Text, string? Scene, string? Note, string? Changes = null);
public record ConceptProposal(string? Title, string? Summary, List<PieceProposal>? Pieces, List<ThingProposal>? Things = null);

/// <summary>Reads what Claude drafts for a plan.</summary>
public static class PlanProposals
{
    /// <summary>Scenes the app can use: only pages and secrets the campaign has.</summary>
    public static List<Scene> Scenes(Campaign c, string? block) => (Proposals.Read<List<SceneProposal>>(block) ?? [])
        .Where(p => !string.IsNullOrWhiteSpace(p?.Title) && string.IsNullOrWhiteSpace(p.Make)).Select(p => new Scene
        {
            Title = p.Title!.Trim(), ReadAloud = p.ReadAloud?.Trim(),
            Beats = Proposals.Lines(p.Beats).Select(b => new SceneBeat { Text = b }).ToList(),
            Cast = (p.Cast ?? []).Where(x => x is not null && c.Find(x.Thread) is CampaignThread or Entry { Title: not null }).DistinctBy(x => x.Thread)
                .Select(x => new SceneCast { Thread = x.Thread!, Note = x.Note?.Trim() }).ToList(),
            Secrets = (p.Secrets ?? []).Where(id => c.Entries.Any(e => e.Id == id && Table.IsSecret(e))).Distinct().ToList(),
        }).ToList();

    /// <summary>The items and creatures among them.</summary>
    public static List<ThingDraft> Things(Campaign c, string? block) => Things(c, Proposals.Read<List<ThingProposal>>(block));

    /// <summary>New ones, and new words for ones the campaign has. What play established stays as it is.</summary>
    public static List<ThingDraft> Things(Campaign c, List<ThingProposal>? all) => [.. New(all), .. (all ?? [])
        .Where(p => p?.Make == "change" && !string.IsNullOrWhiteSpace(p.Text)).Select(p => (p.Text, Home: SessionThings.Holding(c, p.Changes), p.Changes))
        .Where(p => p.Home is not null && SessionThings.CanChange(c, p.Changes!) && SessionThings.Words(c, p.Changes!) != p.Text!.Trim())
        .Select(p => new ThingDraft { Kind = SessionThings.KindOf(p.Home!), Title = p.Home!.Title, Text = p.Text!.Trim(), Changes = p.Changes })];

    private static IEnumerable<ThingDraft> New(List<ThingProposal>? all) => (all ?? [])
        .Where(p => p?.Make is "item" or "creature" && !string.IsNullOrWhiteSpace(p.Title) && !string.IsNullOrWhiteSpace(p.Text))
        .Select(p => new ThingDraft { Kind = p.Make == "item" ? ThreadType.Loot : EntryKind.StatBlock, Title = p.Title!.Trim(), Text = p.Text!.Trim(), Scene = p.Scene?.Trim(), Note = p.Note?.Trim() });

    public static void AddDrafts(Session s, IEnumerable<ThingDraft> drafts)
    {
        foreach (var d in drafts)
            if (s.SuggestedThings.FindIndex(x => Same(x, d)) is >= 0 and var at) s.SuggestedThings[at] = d;
            else s.SuggestedThings.Add(d);
    }

    /// <summary>A newer version of the same draft, or the one the screen shows.</summary>
    public static bool Same(ThingDraft a, ThingDraft b) => a.Changes == b.Changes && (a.Changes is not null || a.Title.Equals(b.Title, StringComparison.OrdinalIgnoreCase));

    /// <summary>The scene a drafted thing is for, planned or still a draft itself.</summary>
    public static Scene? SceneFor(Session s, ThingDraft d) =>
        s.Scenes.Concat(s.SuggestedScenes).FirstOrDefault(x => x.Title.Equals(d.Scene, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The GM uses a drafted thing. An item gets a page with what it does as prep, and a creature becomes a stat block at hand. Either goes
    /// in its scene, or with the session when it has none. Returns what has to be saved with the session.
    /// </summary>
    public static IPage Use(Campaign c, Session s, ThingDraft d, string? ai)
    {
        IPage home, thing;
        if (d.Kind == ThreadType.Loot)
        {
            var page = ThreadEditor.New(c, ThreadType.Loot, d.Title);
            c.Threads.Add(page);
            Entry.New(c, page, d.Text, "claude", FactState.Prepped).Ai = ai;
            (home, thing) = (page, page);
        }
        else
        {
            var block = Entry.New(c, c.Unplaced, d.Text, "claude", null, d.Title);
            (block.Kind, block.Ai) = (EntryKind.StatBlock, ai);
            (home, thing) = (c.Unplaced, block);
        }
        (SceneFor(s, d)?.Cast ?? s.Things).Add(new() { Thread = thing.Key, Note = d.Note });
        s.SuggestedThings.Remove(d);
        return home;
    }

    /// <summary>A new draft takes the place of one with the same title. The others wait until the GM uses or dismisses them.</summary>
    public static void AddDrafts(Session s, IEnumerable<Scene> drafts)
    {
        foreach (var d in drafts)
            if (s.SuggestedScenes.FindIndex(x => x.Title.Equals(d.Title, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at) s.SuggestedScenes[at] = d;
            else s.SuggestedScenes.Add(d);
    }
}
