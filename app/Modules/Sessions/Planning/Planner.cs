using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions.Debriefing;

namespace CampaignLoom.Modules.Sessions.Planning;

/// <summary>The rules for planning a session: steps 1 to 3. Nothing here creates canon.</summary>
public static class Planner
{
    /// <summary>The session after the last one, or null while the last one still has to be debriefed.</summary>
    public static Session? Next(Campaign c)
    {
        var last = c.Sessions.MaxBy(s => s.Number);
        if (last is not null && !last.Items.Any(i => i.Codified)) return null;
        var n = (last?.Number ?? 0) + 1;
        return new Session
        {
            Id = $"s{n}", Key = $"sessions/s{n}", Title = $"Session {n}",
            // What the GM left open stays open until the GM removes it.
            Direction = new() { Undecided = [.. last?.Direction?.Undecided ?? []] },
        };
    }

    public static Session? Previous(Campaign c, Session s) =>
        c.Sessions.Where(x => x.Number < s.Number).MaxBy(x => x.Number);

    /// <summary>Replaces the draft with Claude's. Open questions are only added to, so none is lost unnoticed.</summary>
    public static void UseSuggestedDirection(Session s)
    {
        if (s.SuggestedDirection is not { } d) return;
        d.Undecided = [.. (s.Direction?.Undecided ?? []).Union(d.Undecided)];
        d.Confirmed = false;
        (s.Direction, s.SuggestedDirection) = (d, null);
    }

    public static bool CanPickThreads(Session s) => s.Direction is { Confirmed: true };
    public static bool CanDraftConcept(Session s) => CanPickThreads(s) && s.Picks.Any(p => p.State == PickState.Picked);

    /// <summary>Adds a suggestion. One the GM already answered keeps the GM's answer.</summary>
    public static bool Suggest(Campaign c, Session s, string? thread, string? reason, string? ai = null)
    {
        if (string.IsNullOrWhiteSpace(reason) || !c.Threads.Any(t => t.Key == thread && t.IsLive)) return false;
        var pick = s.Picks.FirstOrDefault(p => p.Thread == thread);
        if (pick is null) s.Picks.Add(pick = new() { Thread = thread! });
        else if (pick.State != PickState.Suggested) return false;
        pick.Reason = reason.Trim();
        s.Credit(pick.Thread, ai);
        return true;
    }

    /// <summary>Records the GM's choice. Choosing the same thing again takes it back.</summary>
    public static void Choose(Session s, string thread, string state)
    {
        var pick = s.Picks.FirstOrDefault(p => p.Thread == thread);
        if (pick is null) s.Picks.Add(new() { Thread = thread, State = state });
        else if (pick.State != state) pick.State = state;
        else if (pick.Reason is null) s.Picks.Remove(pick);
        else pick.State = PickState.Suggested;
    }

    /// <summary>Adds a piece for the GM to decide on, or rewords one that is still undecided.</summary>
    public static bool AddPiece(Campaign c, Session s, string? text, string? thread, string source, string? replaces = null, string? ai = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var pieces = (s.Concept ??= new()).Pieces;
        if (pieces.Any(p => p.Text.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase))) return false;
        if (!s.PickedThreads(c).Any(t => t.Key == thread)) thread = null;
        s.Concept.Approved = false;

        if (pieces.FirstOrDefault(p => p.Id == replaces && p.Decision == Decision.Pending) is { } old)
        {
            old.Text = text.Trim();
            if (old.Source == "claude") s.Credit(old.Id, ai);
            if (old.Entry is null) old.Thread = thread ?? old.Thread;
            return true;
        }
        var next = pieces.Select(p => int.TryParse(p.Id.TrimStart('p'), out var n) ? n : 0).DefaultIfEmpty().Max() + 1;
        pieces.Add(new() { Id = $"p{next}", Text = text.Trim(), Thread = thread, Source = source });
        s.Credit($"p{next}", ai);
        return true;
    }

    /// <summary>True once play has settled the piece. Planning can't change it after that.</summary>
    public static bool IsLocked(Campaign c, ConceptPiece p) =>
        p.Entry is not null
        && (FactOf(c, p) is { Settled: true }
            || c.Sessions.Any(s => s.Items.Any(i => i.Codified && i.Entry == p.Entry)));

    /// <summary>What still stops the concept from being approved, or null when it is ready.</summary>
    public static string? Blocker(Session s)
    {
        if (!CanDraftConcept(s)) return "Confirm the direction and pick a thread first";
        if (string.IsNullOrWhiteSpace(s.Concept?.Summary)) return "Write a summary first";
        var pending = s.Concept.Pieces.Count(p => p.Decision == Decision.Pending);
        if (pending > 0) return $"{pending} still to decide";
        if (s.Concept.Pieces.All(p => p.Decision != Decision.Accepted)) return "Use at least one piece";
        var picked = s.Picks.Where(p => p.State == PickState.Picked).Select(p => p.Thread).ToHashSet();
        if (s.Concept.Pieces.Any(p => p.Decision != Decision.Dropped && !picked.Contains(p.Thread ?? "")))
            return "Every piece you keep needs a thread you picked";
        return null;
    }

    /// <summary>Saves accepted pieces as prepped facts, and the rest as ideas or retired. Safe to repeat.</summary>
    public static CodifyResult Approve(Campaign c, Session s)
    {
        var touched = new HashSet<CampaignThread>();
        var flagged = new List<Entry>();
        if (Blocker(s) is not null) return new(touched, 0, flagged);

        var applied = 0;
        foreach (var piece in s.Concept!.Pieces.Where(p => !IsLocked(c, p)))
        {
            if (c.Threads.FirstOrDefault(t => t.Key == piece.Thread) is not { } thread) continue;
            var state = piece.Decision switch
            {
                Decision.Accepted => FactState.Prepped,
                Decision.Idea => FactState.Idea,
                _ => FactState.Retired,
            };
            var fact = FactOf(c, piece);
            if (fact is null)
            {
                fact = Entry.New(c, thread, piece.Text, piece.Source, state);
                fact.Ai = s.Ai.GetValueOrDefault(piece.Id);
                piece.Entry = fact.Id;
            }
            else if ((fact.State == state || state == FactState.Prepped && fact.State is FactState.Working or FactState.Canon) && fact.Text == piece.Text) continue;
            else Reviews.Flag(c, fact.Id, null, touched, flagged);

            // Using it in a session doesn't make it less settled than the GM already said it is.
            if (state != FactState.Prepped || fact.State is not (FactState.Working or FactState.Canon)) (fact.State, fact.Early) = (state, false);
            fact.Text = piece.Text;
            // It may have moved to another page since.
            touched.Add(EntryPages.Home(c, fact) as CampaignThread ?? thread);
            applied++;
        }
        s.Concept.Approved = true;
        s.Concept.Suggested = null;
        if (!string.IsNullOrWhiteSpace(s.Concept.Title)) s.Title = s.Concept.Title.Trim();
        if (s.Step is "interview" or "threads" or "concept") s.Step = "prep";
        return new(touched, applied, flagged.Distinct().ToList());
    }

    private static Entry? FactOf(Campaign c, ConceptPiece p) =>
        p.Entry is null ? null : c.Entries.FirstOrDefault(f => f.Id == p.Entry);
}
