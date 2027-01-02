using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions.AtTheTable;

namespace CampaignLoom.Modules.Sessions;

/// <summary>Puts a throwaway copy where there is something to try.</summary>
public static class StartingPoints
{
    /// <summary>
    /// Moves the newest session to a point where there is something to try: "planning", "table" or "debrief". Returns false for anything else.
    /// </summary>
    public static bool StartAt(CampaignStore store, string slug, string point)
    {
        if (point is not ("planning" or "table" or "debrief") || store.Load(slug) is not { } c || c.Sessions.MaxBy(s => s.Number) is not { } s) return false;
        if (point == "planning")
        {
            (s.Step, s.Concept) = ("interview", null);
            if (s.Direction is not null) s.Direction.Confirmed = false;
            foreach (var picks in new System.Collections.IList[] { s.Picks, s.Scenes, s.SuggestedScenes, s.SuggestedThings, s.Things }) picks.Clear();
        }
        else
        {
            foreach (var beat in s.Scenes.Take(2).SelectMany(x => x.Beats.Take(2)).Where(b => !b.Happened).ToList()) Table.Mark(s, beat);
            Table.Note(s, "Something nobody had planned.");
            if (s.Scenes.FirstOrDefault()?.Secrets.FirstOrDefault() is { } id && c.Entries.FirstOrDefault(e => e.Id == id) is { } secret)
                Table.Note(s, secret.Text, NoteKind.Revealed, secret);
            s.Step = "run";
            if (point == "debrief") Table.StartDebrief(c, s);
        }
        store.Save(c, s);
        return true;
    }
}
