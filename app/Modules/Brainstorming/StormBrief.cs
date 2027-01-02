using System.Text;
using CampaignLoom.Campaigns;
using static CampaignLoom.Campaigns.Brief;
using static CampaignLoom.Campaigns.ChatContext;

namespace CampaignLoom.Modules.Brainstorming;

/// <summary>What Claude can see in a brainstorm and while its ideas are put in their place, and how it is told.</summary>
public static class StormBrief
{
    /// <summary>
    /// A brainstorm: the page it started on, the pages the GM names in it, and what already came out of it. What was said in it is sent as
    /// the conversation itself.
    /// </summary>
    public static IReadOnlyList<Piece> For(Campaign c, Brainstorm storm, ChatPicks? picks = null)
    {
        var found = new List<Piece> { new(storm.Key, ChatContext.Storm, "What's in this brainstorm", storm, Fixed: true), new(Names, Names, "The names of all your pages", null, Fixed: true) };
        if (Undecided(c).Count > 0) found.Add(new(Open, Open, "Questions you're leaving open", null, Fixed: true));

        var hidden = picks?.Hidden ?? [];
        bool Out(IPage? p) => p is not null && ChatContext.IsOut(picks, p);
        if (storm.StartedOn is { } from && !Out(c.Find(from))) found.AddRange(ChatContext.Added(c, new() { Added = [from], Hidden = hidden }));
        foreach (var page in Brainstorms.Named(c, storm).Where(p => !Out(p)))
        {
            if (page is Entry e) found.AddRange(Of(e, EntryPages.Home(c, e)!));
            if (page is not CampaignThread t) continue;
            found.Add(Description(t));
            // Its ideas and journal stay out, because naming a page isn't choosing everything that was ever thought about it.
            found.AddRange(EntryPages.On(c, t).Where(x => x.State is FactState.Canon or FactState.Working or FactState.Prepped || x is { State: null, Kind: not null }).SelectMany(x => Of(x, t)));
        }
        found.AddRange(Brainstorms.CameOut(c, storm).Where(e => e.State != FactState.Retired).SelectMany(e => Of(e, EntryPages.Home(c, e)!)).Where(p => !Out(p.Page)));
        return found.Where(p => p.Fixed || !hidden.Contains(p.Key)).Concat(ChatContext.Added(c, picks)).DistinctBy(Same).ToList();
    }

    /// <summary>A brainstorm: what it can draw on. What was said so far is sent apart, as the conversation.</summary>
    public static string Storm(Campaign c, Brainstorm storm, ChatPicks? picks = null)
    {
        var pieces = For(c, storm, picks);
        var entries = pieces.Select(p => p.Entry).OfType<Entry>().ToHashSet();
        var b = new StringBuilder($"Campaign: {c.Name}\n{WhoKnows}\nTHIS BRAINSTORM\n{storm.Title}{(c.Find(storm.StartedOn) is { } from ? $", started from {from.Key}: {from.Title}" : "")}\n");
        b.Append("\nPAGES IT IS ABOUT SO FAR\n");
        var pages = pieces.Where(p => p.Label == ChatContext.About).Select(p => p.Page).OfType<CampaignThread>().ToList();
        foreach (var t in pages) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        if (pages.Count == 0) b.Append("- none yet\n");
        Undecided(b, ChatContext.Undecided(c));
        Canon(b, c, c.Threads, entries.Contains);
        Section(b, c, c.Threads, "PREPPED: the GM's current plan. Not established, may change.", (_, f) => f.State == FactState.Prepped && entries.Contains(f));
        Section(b, c, c.Threads, "IDEAS: only possibilities. They may contradict each other.", (_, f) => f.State == FactState.Idea && entries.Contains(f));
        Loose(b, c, pieces);
        b.Append("\nEVERY OTHER PAGE IN THE CAMPAIGN: names only. If one matters and you can't look it up, say that you can't see it, and the GM can add it.\n");
        var others = c.Threads.Where(t => t.Type != ThreadType.Taste && !pages.Contains(t)).ToList();
        foreach (var t in others) b.Append($"- {t.Title} [{ThreadType.Label(t.Type).ToLowerInvariant()}]\n");
        if (others.Count == 0) b.Append("- none\n");
        return Links.Plain(b.ToString());
    }

    /// <summary>
    /// A brainstorm or journal entry whose ideas are being put in their place: everything live on the pages it names, each with an id to name it by,
    /// and the names of all other pages. The parts come last, word for word, so that Claude can quote them.
    /// </summary>
    public static string Organize(Campaign c, IPage from, IReadOnlyList<Entry> parts, Organizing plan, ChatPicks? picks = null)
    {
        var b = new StringBuilder($"Campaign: {c.Name}\n{WhoKnows}");
        var pages = Organizing.PagesFor(c, from, parts, picks);
        b.Append("\nPAGES IT IS ABOUT\n");
        foreach (var t in pages) b.Append($"- {t.Key}: {Describe(t)} ({t.Status})\n");
        if (pages.Count == 0) b.Append("- none yet\n");
        b.Append("\nWHAT THOSE PAGES SAY: each with its id, and how certain it is.\n");
        var said = pages.SelectMany(t => EntryPages.On(c, t)).Where(e => e.State is not null and not FactState.Retired).Distinct().ToList();
        foreach (var e in said)
            b.Append($"- {e.Id} [{(e.Settled ? "canon, happened in play" : e.Early ? "canon, not in play yet" : FactState.Label(e.State).ToLowerInvariant())}] {(e.Kind is null ? "" : $"{Named(e)}: ")}{Lines(e.Text)} ({string.Join(" and ", EntryPages.Of(c, e).Select(p => p.Key))})\n");
        if (said.Count == 0) b.Append("- nothing yet\n");
        b.Append("\nEVERY OTHER PAGE IN THE CAMPAIGN: names only.\n");
        var others = c.Threads.Where(t => t.Type != ThreadType.Taste && !pages.Contains(t)).ToList();
        foreach (var t in others) b.Append($"- {t.Key}: {t.Title} [{ThreadType.Label(t.Type).ToLowerInvariant()}]\n");
        if (others.Count == 0) b.Append("- none\n");
        Undecided(b, ChatContext.Undecided(c));

        var listed = plan.Things.Where(t => !t.Skipped).Select(t => t.Text).ToList();
        if (listed.Count > 0) b.Append("\nALREADY ON THE LIST: do not suggest these again.\n");
        foreach (var text in listed) b.Append($"- {Lines(text)}\n");
        var skipped = plan.Things.Where(t => t.Skipped).Select(t => t.Text).ToList();
        if (skipped.Count > 0) b.Append("\nSKIPPED BY THE GM: do not suggest these again.\n");
        foreach (var text in skipped) b.Append($"- {Lines(text)}\n");

        var brief = new StringBuilder(Links.Plain(b.ToString()));
        brief.Append("\nWHAT TO PUT IN PLACE: the parts, numbered. What was already taken from them is left out.\n");
        foreach (var (e, n) in parts.Select((e, n) => (e, n + 1)))
            if (Links.Remaining(e.Text) is { Length: > 0 } text) brief.Append($"\n[part {n}, written by {(e.Source == "claude" ? "an AI" : "the GM")}]\n{text}\n");
        return brief.ToString();
    }
}
