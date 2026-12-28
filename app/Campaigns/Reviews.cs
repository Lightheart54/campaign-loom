namespace CampaignLoom.Campaigns;

/// <summary>What happens to an entry that is no longer true, and to the ones that were built on it.</summary>
public static class Reviews
{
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
