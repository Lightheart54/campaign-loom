namespace GmStudio.Campaigns;

public record CodifyResult(IReadOnlyCollection<CampaignThread> Threads, int Applied, IReadOnlyList<Fact> Flagged);

/// <summary>Turns the GM's debrief decisions into facts. The only place that creates canon.</summary>
public static class Codifier
{
    public static bool IsReady(Campaign c, DebriefItem i) =>
        !i.Codified && i.Outcome != Outcome.Pending
        && c.Threads.Any(t => t.Key == i.Thread)
        && (i.Outcome != Outcome.Changed || !string.IsNullOrWhiteSpace(i.Actual));

    public static CodifyResult Apply(Campaign c, Session session)
    {
        var touched = new HashSet<CampaignThread>();
        var flagged = new List<Fact>();
        var applied = 0;

        foreach (var item in session.Items.Where(i => IsReady(c, i)))
        {
            var thread = c.Threads.First(t => t.Key == item.Thread);
            var fact = thread.Facts.FirstOrDefault(f => f.Id == item.Fact);
            if (fact is null)
            {
                fact = new Fact { Id = NextId(thread), Text = item.Text, Source = item.Source };
                thread.Facts.Add(fact);
                item.Fact = fact.Id;
            }

            switch (item.Outcome)
            {
                case Outcome.Happened:
                    MakeCanon(fact, item, session);
                    break;
                case Outcome.Changed:
                    var actual = new Fact
                    {
                        Id = NextId(thread), Text = item.Actual!.Trim(), Source = "table",
                        Replaces = fact.Id, DependsOn = [.. fact.DependsOn],
                    };
                    MakeCanon(actual, item, session);
                    Retire(fact);
                    Flag(c, thread, fact.Id, actual.Id, touched, flagged);
                    thread.Facts.Add(actual);
                    item.Fact = actual.Id;
                    break;
                case Outcome.NotYet:
                    fact.Shelved = true;
                    break;
                case Outcome.Dropped:
                    Retire(fact);
                    Flag(c, thread, fact.Id, null, touched, flagged);
                    break;
            }

            if (item.Outcome is Outcome.Happened or Outcome.Changed) thread.LastTouched = session.Id;
            item.Codified = true;
            touched.Add(thread);
            applied++;
        }
        return new(touched, applied, flagged.Where(f => f.Review).Distinct().ToList());
    }

    private static void MakeCanon(Fact f, DebriefItem item, Session session)
    {
        f.State = FactState.Canon;
        f.Session = session.Id;
        f.Shelved = false;
        f.Review = false;
        if (!item.Secret && !f.KnownBy.Contains("party")) f.KnownBy.Add("party");
    }

    private static void Retire(Fact f)
    {
        f.State = FactState.Retired;
        f.Shelved = false;
        f.Review = false;
    }

    /// <summary>Marks every live fact built on a changed one, and points it at the replacement.</summary>
    internal static void Flag(Campaign c, CampaignThread owner, string oldId, string? newId,
        HashSet<CampaignThread> touched, List<Fact> flagged)
    {
        foreach (var thread in c.Threads)
        foreach (var fact in thread.Facts.Where(f => f.State != FactState.Retired))
        for (var n = 0; n < fact.DependsOn.Count; n++)
        {
            var reference = fact.DependsOn[n];
            var isLocal = thread == owner && reference == oldId;
            if (!isLocal && reference != $"{owner.Key}#{oldId}") continue;
            if (newId is not null) fact.DependsOn[n] = isLocal ? newId : $"{owner.Key}#{newId}";
            fact.Review = true;
            flagged.Add(fact);
            touched.Add(thread);
        }
    }

    internal static string NextId(CampaignThread t) =>
        "f" + (t.Facts.Select(f => int.TryParse(f.Id.TrimStart('f'), out var n) ? n : 0).DefaultIfEmpty().Max() + 1);
}
