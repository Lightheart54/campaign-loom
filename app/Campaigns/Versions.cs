namespace CampaignLoom.Campaigns;

/// <summary>
/// Changing one's mind about a whole entry. Replacing drops the old one and keeps it, linked both ways. Forking makes a copy to change while the
/// original stays live. Neither can touch what play established: only a debrief changes that.
/// </summary>
public static class Versions
{
    /// <summary>Something with a kind, such as a stat block, is edited or copied instead, because links and scenes use it by name.</summary>
    public static bool CanReplace(Entry e) => e.State is not (null or FactState.Retired) && !e.Settled && e.Kind is null;

    /// <summary>A note has no copy, because it is only words. Any part of it can be taken.</summary>
    public static bool CanFork(Entry e) => e.State != FactState.Retired && (e.State ?? e.Kind) is not null;

    /// <summary>Writes something new in place of an entry, as settled as that was and on the same pages. Who knows it starts again, so nothing is given away.</summary>
    public static (Entry? Made, ThreadChange Change) Write(Campaign c, Entry old, string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !CanReplace(old) || EntryPages.Home(c, old) is not { } home) return (null, new([], []));
        var made = Entry.New(c, home, text.ReplaceLineEndings("\n"), "gm", old.State);
        (made.On, made.Early, made.Shelved) = ([.. old.On], old.Early, old.Shelved);
        return (made, Replace(c, old, made));
    }

    /// <summary>Lets one entry take over from another. What was built on the old one is flagged, and the plan points at the new one.</summary>
    public static ThreadChange Replace(Campaign c, Entry old, Entry next)
    {
        if (!CanReplace(old) || old == next) return new([], []);
        next.Replaces = old.Id;
        foreach (var id in old.DependsOn.Where(id => id != next.Id && !next.DependsOn.Contains(id))) next.DependsOn.Add(id);
        Reviews.Retire(old);
        var flagged = new HashSet<CampaignThread>();
        Reviews.Flag(c, old.Id, next.Id, flagged, []);

        var sessions = new HashSet<Session>();
        foreach (var s in c.Sessions)
        {
            foreach (var piece in s.Concept?.Pieces.Where(p => p.Entry == old.Id) ?? []) { piece.Entry = next.Id; sessions.Add(s); }
            foreach (var item in s.Items.Where(i => i.Entry == old.Id && !i.Codified)) { (item.Entry, item.Text) = (next.Id, next.Text); sessions.Add(s); }
            foreach (var scene in s.Scenes.Concat(s.SuggestedScenes))
                if (scene.Secrets.IndexOf(old.Id) is >= 0 and var at) { scene.Secrets[at] = next.Id; sessions.Add(s); }
        }
        var change = ThreadEditor.Changed(c, EntryPages.Home(c, next)!, next, flag: false);
        return new([.. new[] { EntryPages.Home(c, next), EntryPages.Home(c, old) }.OfType<IPage>().Concat(flagged).Concat(change.Threads).Distinct()], [.. sessions.Union(change.Sessions)]);
    }

    /// <summary>A copy to change. It is only an idea, however settled the original is, and only the GM knows it.</summary>
    public static Entry? Fork(Campaign c, Entry e)
    {
        if (!CanFork(e) || EntryPages.Home(c, e) is not { } home) return null;
        var title = e.Title;
        for (var n = 1; title is not null && c.Named.Any(o => o.Title!.Equals(title, StringComparison.OrdinalIgnoreCase)); n++) title = $"{e.Title} (copy{(n == 1 ? "" : $" {n}")})";
        var made = Entry.New(c, home, e.Text, e.Source, e.State is null ? null : FactState.Idea, title);
        (made.On, made.Kind, made.Color, made.DependsOn, made.Extra, made.Ai, made.ForkOf) = ([.. e.On], e.Kind, e.Color, [.. e.DependsOn], [.. e.Extra], e.Ai, e.Id);
        return made;
    }

    /// <summary>What it is another version of, if the GM still has both to choose from.</summary>
    public static Entry? Original(Campaign c, Entry e) => e.ForkOf is null ? null : c.Entries.FirstOrDefault(o => o.Id == e.ForkOf);

    /// <summary>Lets a copy take over from its original. It becomes at least as settled, so a plan doesn't lose what it relies on.</summary>
    public static ThreadChange UseInstead(Campaign c, Entry fork)
    {
        if (Original(c, fork) is not { } old || fork.State is null or FactState.Retired || !CanReplace(old)) return new([], []);
        if (fork.State == FactState.Idea) (fork.State, fork.Early, fork.Shelved) = (old.State, old.Early, old.Shelved);
        return Replace(c, old, fork);
    }
}
