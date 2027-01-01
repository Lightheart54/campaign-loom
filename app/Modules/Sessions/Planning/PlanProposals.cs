using CampaignLoom.Campaigns;
using CampaignLoom.Chat;
using CampaignLoom.Modules.Sessions.AtTheTable;

namespace CampaignLoom.Modules.Sessions.Planning;

public record DirectionProposal(string? Tone, List<string>? Goals, List<string>? MustHaves, List<string>? Spotlight, List<string>? Undecided);
public record PieceProposal(string? Text, string? Thread, string? Replaces);
public record CastProposal(string? Thread, string? Note);
public record SceneProposal(string? Title, string? ReadAloud, List<string>? Beats, List<CastProposal>? Cast, List<string>? Secrets);
public record ConceptProposal(string? Title, string? Summary, List<PieceProposal>? Pieces);

/// <summary>Reads what Claude drafts for a plan.</summary>
public static class PlanProposals
{
    /// <summary>Scenes the app can use: only pages and secrets the campaign has.</summary>
    public static List<Scene> Scenes(Campaign c, string? block) => (Proposals.Read<List<SceneProposal>>(block) ?? [])
        .Where(p => !string.IsNullOrWhiteSpace(p?.Title)).Select(p => new Scene
        {
            Title = p.Title!.Trim(), ReadAloud = p.ReadAloud?.Trim(),
            Beats = Proposals.Lines(p.Beats).Select(b => new SceneBeat { Text = b }).ToList(),
            Cast = (p.Cast ?? []).Where(x => x is not null && c.Find(x.Thread) is CampaignThread or Entry { Title: not null }).DistinctBy(x => x.Thread)
                .Select(x => new SceneCast { Thread = x.Thread!, Note = x.Note?.Trim() }).ToList(),
            Secrets = (p.Secrets ?? []).Where(id => c.Entries.Any(e => e.Id == id && Table.IsSecret(e))).Distinct().ToList(),
        }).ToList();

    /// <summary>A new draft takes the place of one with the same title. The others wait until the GM uses or dismisses them.</summary>
    public static void AddDrafts(Session s, IEnumerable<Scene> drafts)
    {
        foreach (var d in drafts)
            if (s.SuggestedScenes.FindIndex(x => x.Title.Equals(d.Title, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at) s.SuggestedScenes[at] = d;
            else s.SuggestedScenes.Add(d);
    }
}
