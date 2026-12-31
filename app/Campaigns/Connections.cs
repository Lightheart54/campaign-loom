namespace CampaignLoom.Campaigns;

/// <summary>Another page this one is connected to, and why.</summary>
public record Connection(IPage Page, string Why, bool Out = false, bool In = false, bool ByHand = false, bool Shared = false);

/// <summary>What stands beside a page: what it is linked with, and what might belong with it.</summary>
public static class Connections
{
    /// <summary>Links are all the links in the campaign, if they are known already. Finding them takes a while in a big one.</summary>
    public static IReadOnlyList<Connection> Mentioned(Campaign c, IPage page, DateTime now, IReadOnlyList<LinkRef>? links = null)
    {
        var refs = (links ?? Links.All(c)).Where(r => r.Targets.Count == 1).ToList();
        var byHand = page is CampaignThread t ? ThreadEditor.Linked(c, t).ToHashSet<IPage>() : [];
        return c.Pages.Where(p => p != page).Select(p =>
        {
            var both = EntryPages.Shared(c, page, p).OrderBy(e => e.State is null).FirstOrDefault();
            var to = refs.FirstOrDefault(r => r.IsOn(page) && r.Targets[0] == p);
            var from = refs.FirstOrDefault(r => r.IsOn(p) && r.Targets[0] == page);
            var hand = byHand.Contains(p);
            // An entry on both pages says why they belong together, which a link doesn't.
            var why = both is not null ? both.Title ?? $"“{Short(both)}”" : to is not null ? Where(to, false, now) : from is not null ? Where(from, true, now) : "Linked by you";
            return new Connection(p, why, to is not null, from is not null, hand, both is not null);
        }).Where(x => x.Out || x.In || x.ByHand || x.Shared).ToList();
    }

    private static string Short(Entry e) => Links.ShortTitle(Links.Said(e.State is null ? Links.Remaining(e.Text) : e.Text), 90);

    private static string Where(LinkRef r, bool other, DateTime now)
    {
        if (r.Where == Links.InNotes) return other ? "In its notes" : "In your notes";
        if (r.Where == Links.InSummary) return other ? "In its summary" : "In the summary";
        if (r.Where != Links.InJournal) return $"In {(other ? "its " : "")}{FactState.Label(r.Where).ToLowerInvariant()}";
        var day = Journal.Day(r.Entry?.Written, now);
        return day switch { "Today" => "In today's entry", "Yesterday" => "In yesterday's entry", "No date" => "In an entry", _ => $"In the entry from {day}" };
    }

    /// <summary>
    /// Pages that aren't linked but may belong together, best first. The app only sees names, shared links and sessions.
    /// Claude's reasons, when the GM asked for them, come first.
    /// </summary>
    public static IReadOnlyList<Connection> Recommended(Campaign c, CampaignThread thread, IReadOnlyList<(string Thread, string Reason)> claude, int most = 4)
    {
        var near = Mentioned(c, thread, DateTime.Now).Select(m => m.Page).ToHashSet();
        var left = c.Threads.Where(t => t != thread && !near.Contains(t) && t.Type != ThreadType.Taste).ToList();
        var asked = claude.Select(r => (Page: left.FirstOrDefault(t => t.Key == r.Thread), r.Reason)).Where(r => r.Page is not null)
            .DistinctBy(r => r.Page).Select(r => new Connection(r.Page!, r.Reason)).ToList();
        if (thread.Type == ThreadType.Taste) return [];

        var beside = left.Where(t => asked.All(a => a.Page != t)).ToDictionary(t => t, t => near.Intersect(Mentioned(c, t, DateTime.Now).Select(m => m.Page)).FirstOrDefault());
        var found = left.Where(beside.ContainsKey).Select(t =>
        {
            var (rank, why) =
                Texts(c, thread).Any(x => ThreadEditor.Mentions(t, x)) ? (0, "Its name comes up here, without a link.")
                : Texts(c, t).Any(x => ThreadEditor.Mentions(thread, x)) ? (1, "It uses this page's name, without a link.")
                : beside[t] is { } shared ? (2, $"Both are linked with {shared.Title}.")
                : t.IsLive && t.LastTouched is not null && t.LastTouched == thread.LastTouched ? (3, $"Both came up in {Session(c, t.LastTouched)}.")
                : (9, "");
            return (Rank: rank, Connection: new Connection(t, why));
        }).Where(x => x.Rank < 9).OrderBy(x => x.Rank).ThenBy(x => x.Connection.Page.Title).Select(x => x.Connection);
        return asked.Concat(found).Take(Math.Max(most, asked.Count)).ToList();
    }

    public static string Session(Campaign c, string? id) => c.Sessions.FirstOrDefault(s => s.Id == id) is { } s ? $"Session {s.Number}" : id ?? "no session yet";

    private static IEnumerable<string> Texts(Campaign c, CampaignThread t) => EntryPages.On(c, t).Where(e => e.State != FactState.Retired)
        .Select(e => e.State is null ? Links.Remaining(e.Text) : e.Text).Append(t.Summary ?? "").Append(t.Body).Select(Links.Plain);
}
