namespace CampaignLoom.Campaigns;

public record CodifyResult(IReadOnlyCollection<CampaignThread> Threads, int Applied, IReadOnlyList<Entry> Flagged);

/// <summary>Turns the GM's debrief decisions into entries. The only place that establishes something as having happened in play.</summary>
public static class Codifier
{
    public static bool IsReady(Campaign c, DebriefItem i) =>
        !i.Codified && i.Outcome != Outcome.Pending
        && c.Threads.Any(t => t.Key == i.Thread)
        && (i.Outcome != Outcome.Changed || !string.IsNullOrWhiteSpace(i.Actual));

    public static CodifyResult Apply(Campaign c, Session session)
    {
        var touched = new HashSet<CampaignThread>();
        var flagged = new List<Entry>();
        var applied = 0;

        foreach (var item in session.Items.Where(i => IsReady(c, i)))
        {
            var thread = c.Threads.First(t => t.Key == item.Thread);
            // It may have moved to another page since it was put on the list.
            var fact = item.Entry is null ? null : c.Threads.SelectMany(t => t.Entries).FirstOrDefault(f => f.Id == item.Entry);
            if (fact is null)
            {
                fact = Entry.New(c, thread, item.Text, item.Source, null);
                item.Entry = fact.Id;
            }

            var home = (CampaignThread)EntryPages.Home(c, fact)!;
            var shown = EntryPages.Of(c, fact).OfType<CampaignThread>().Append(thread).ToList();

            switch (item.Outcome)
            {
                case Outcome.Happened:
                    MakeCanon(fact, item, session);
                    break;
                case Outcome.Changed:
                    var actual = Entry.New(c, home, item.Actual!, "table", null);
                    // What really happened is about the same pages.
                    if (fact.On.Count > 0) actual.On = [.. fact.On];
                    (actual.Replaces, actual.DependsOn) = (fact.Id, [.. fact.DependsOn]);
                    MakeCanon(actual, item, session);
                    Retire(fact);
                    fact.Debriefed = true;
                    Flag(c, fact.Id, actual.Id, touched, flagged);
                    item.Entry = actual.Id;
                    break;
                case Outcome.NotYet:
                    fact.Shelved = true;
                    break;
                case Outcome.Dropped:
                    Retire(fact);
                    fact.Debriefed = true;
                    Flag(c, fact.Id, null, touched, flagged);
                    break;
            }

            if (item.Outcome is Outcome.Happened or Outcome.Changed) shown.ForEach(t => t.LastTouched = session.Id);
            item.Codified = true;
            touched.UnionWith(shown);
            applied++;
        }
        foreach (var recap in session.Recaps.Where(r => touched.Any(t => t.Key == r.Thread) && !string.IsNullOrWhiteSpace(r.Text)).ToList())
        {
            Entry.New(c, touched.First(t => t.Key == recap.Thread), recap.Text, "table", null).Session = session.Id;
            session.Recaps.Remove(recap);
        }
        return new(touched, applied, flagged.Where(f => f.Review).Distinct().ToList());
    }

    private static void MakeCanon(Entry f, DebriefItem item, Session session)
    {
        // Something already established keeps the session it comes from. The party may only just have learned it.
        if (!f.Settled) f.Session = session.Id;
        f.State = FactState.Canon;
        f.Debriefed = true;
        f.Early = false;
        f.Shelved = false;
        f.Review = false;
        // The characters who already knew a secret still do.
        if (item.Secret) Knowledge.HideFromParty(f); else Knowledge.TellEveryone(f);
    }

    internal static void Retire(Entry f)
    {
        f.State = FactState.Retired;
        f.Early = false;
        f.Shelved = false;
        f.Review = false;
    }

    /// <summary>Marks every live entry built on a changed one, and points it at the replacement.</summary>
    internal static void Flag(Campaign c, string oldId, string? newId, HashSet<CampaignThread> touched, List<Entry> flagged)
    {
        foreach (var thread in c.Threads)
        foreach (var fact in thread.Entries.Where(f => f.State != FactState.Retired))
        for (var n = 0; n < fact.DependsOn.Count; n++)
        {
            if (fact.DependsOn[n] != oldId) continue;
            if (newId is not null) fact.DependsOn[n] = newId;
            fact.Review = true;
            flagged.Add(fact);
            touched.Add(thread);
        }
    }
}
