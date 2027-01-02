using CampaignLoom.Campaigns;
using CampaignLoom.Chat;

namespace CampaignLoom.Modules.Brainstorming;

/// <summary>Something in the brainstorm that the campaign already says.</summary>
public record AlreadyThere(string Text, string Entry);

public record ThingProposal(int Part, string? Words, string? Text, List<string>? On, string? Kind, string? Name, string? Clash, string? Reason);
public record PageProposal(string? Title, string? Type);
public record KnownProposal(string? Text, string? Entry);
public record OrganizeProposal(List<ThingProposal>? Things, List<PageProposal>? NewPages, List<string>? Undecided, List<KnownProposal>? Already);

/// <summary>What accepting something changed. New pages have no file yet. The rest is saved after them.</summary>
public record Placed(string? Problem = null, IReadOnlyList<CampaignThread>? New = null, IReadOnlyList<IPage>? Pages = null);

/// <summary>
/// The list of things to put in their place, for one brainstorm or journal entry. The GM fills it by selecting words, which needs no Claude, or
/// asks Claude to. It is kept on this PC, so leaving the page loses nothing.
/// </summary>
public class Organizing : PlacingList<Placing>
{
    /// <summary>What Claude left alone, because the GM hasn't decided it.</summary>
    public List<string> Undecided { get; set; } = [];
    public List<AlreadyThere> Already { get; set; } = [];
    /// <summary>The keys of pages that got prep or canon, so their summary may need a look.</summary>
    public List<string> Firmer { get; set; } = [];

    private static string PathFor(Campaign c, IPage from) => Path.Combine(c.Folder, ".studio", "organize", from.Key.Replace('/', '-') + ".json");

    public static Organizing Load(Campaign c, IPage from) => Read<Organizing>(PathFor(c, from));

    public void Save(Campaign c, IPage from) => Write(c, PathFor(c, from));

    /// <summary>What is being organized: a brainstorm, or one journal entry. Null for anything else.</summary>
    public static IPage? Source(Campaign c, string? key) =>
        (IPage?)c.Brainstorms.FirstOrDefault(b => b.Key == key) ?? c.Entries.FirstOrDefault(e => e.Id == key && CanOrganize(c, e));

    /// <summary>Only words can be put in place. What already has a status has one, and notes on what the table enjoys stay apart.</summary>
    public static bool CanOrganize(Campaign c, Entry e) => e.State is null && e.Kind is null && EntryPages.Home(c, e) is not (null or Unplaced or CampaignThread { Type: ThreadType.Taste });

    public static IReadOnlyList<Entry> Parts(IPage from) => from switch { Brainstorm b => b.Parts(), Entry e => [e], _ => [] };

    /// <summary>What came out of it so far.</summary>
    public static IReadOnlyList<Entry> CameOut(Campaign c, IPage from) => Parts(from).SelectMany(e => Journal.Became(c, e)).Distinct().ToList();

    /// <summary>The pages Claude is told everything live about: where it started, and those it names. The GM can take a page out of a brainstorm.</summary>
    public static IReadOnlyList<CampaignThread> PagesFor(Campaign c, IPage from, IReadOnlyList<Entry> parts, ChatPicks? picks) =>
        new[] { from switch { Brainstorm b => c.Find(b.StartedOn), Entry e => EntryPages.Home(c, e), _ => null } }.Concat(Mentions.InParts(c, parts))
            .OfType<CampaignThread>().Where(t => t.Type != ThreadType.Taste && !ChatContext.IsOut(picks, t)).Distinct().ToList();

    /// <summary>What it could take the place of: whatever isn't settled on its pages.</summary>
    public static IReadOnlyList<Entry> Replaceable(Campaign c, Placing t) =>
        c.Threads.Where(p => t.On.Contains(p.Key)).SelectMany(p => EntryPages.On(c, p)).Where(Versions.CanReplace).Distinct().ToList();

    /// <summary>Puts words the GM selected on the list, with the pages they name. Gives what is wrong, or null.</summary>
    public string? Add(Campaign c, Entry part, int start, int end)
    {
        var picked = Journal.Pick(part, start, end);
        if (picked.Problem is not null) return picked.Problem;
        if (Waiting.Any(t => t.Part == part.Id && Find(part, t) is { } r && picked.Start < r.End && picked.End > r.Start)) return "Some of those words are already on the list.";
        var thing = new Placing { Number = ++Last, Part = part.Id, At = picked.Start, Words = part.Text[picked.Start..picked.End], Text = picked.Words.Trim() };
        if (thing.Text.StartsWith("<div class=\"stat-block\"", StringComparison.OrdinalIgnoreCase)) (thing.Kind, thing.Title) = (EntryKind.StatBlock, Heading(thing.Text));
        // What is written on a page is about that page. Where a brainstorm started says nothing.
        if (EntryPages.Home(c, part) is CampaignThread home) thing.On.Add(home.Key);
        PutNamed(c, thing);
        Compare(c, thing);
        Things.Add(thing);
        return null;
    }

    private static void Compare(Campaign c, Placing thing)
    {
        if (Journal.Close(c, thing.Text) is { } near) (thing.Existing, thing.Choice) = (near.Id, Clash.Same);
    }

    /// <summary>A stat block often starts with its name.</summary>
    public static string? Heading(string text) => text.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith('#')) is { } l && Links.Said(l).Trim() is { Length: > 0 } name ? name : null;

    /// <summary>
    /// Makes an entry of it, on its pages. The words are crossed out where they came from. Nothing is saved here, and the thing stays on the list
    /// until <see cref="Done"/>, so that it isn't lost if saving fails.
    /// </summary>
    public Placed Accept(Campaign c, Placing t)
    {
        if (c.Entries.FirstOrDefault(e => e.Id == t.Part && e.State != FactState.Retired) is not { } part) return new("The text it came from is gone. Skip it, or bring that text back first.");
        var existing = ExistingFor(c, t);
        var passage = Find(part, t) is { } at ? Journal.Pick(part, at.Start, at.End) : null;
        if (existing is not null && t.Choice == Clash.Same)
        {
            if (passage is { Problem: null }) Journal.Take(part, passage, existing);
            return new(Pages: Homes(c, part, existing));
        }

        if (string.IsNullOrWhiteSpace(t.Text)) return new("It needs some words.");
        if (t.Kind is not null && string.IsNullOrWhiteSpace(t.Title)) return new($"Give the {EntryKind.Label(t.Kind).ToLowerInvariant()} a name first.");
        if (Journal.Targets.All(x => x.State != t.State)) return new("Pick how settled it is.");
        var (on, fresh) = PagesOf(c, t);
        if (on.Count == 0 && t.Kind is null) return new("Choose a page for it first.");

        var made = Entry.New(c, on.Count > 0 ? on[0] : c.Unplaced, t.Text.ReplaceLineEndings("\n"), part.Source, t.State, t.Kind is null ? null : t.Title);
        (made.On, made.Ai, made.Kind, made.Early) = ([.. on.Select(p => p.Key)], part.Ai, t.Kind, t.State == FactState.Canon);
        // If the words can't be crossed out, it still says where it came from.
        if (passage is { Problem: null }) Journal.Take(part, passage, made); else made.From = part.Id;

        var pages = Homes(c, made, part).ToList();
        if (existing is not null && t.Choice == Clash.Replace)
        {
            var change = Versions.Replace(c, existing, made);
            pages.AddRange([.. change.Threads, .. change.Sessions]);
        }
        return new(New: fresh, Pages: pages.Except(fresh).Distinct().ToList());
    }

    private static IReadOnlyList<IPage> Homes(Campaign c, params Entry[] entries) => entries.Select(e => EntryPages.Home(c, e)).OfType<IPage>().Distinct().ToList();

    /// <summary>Takes something off the list after it was saved. What else was waiting for a page it made goes on that page.</summary>
    public void Done(Campaign c, Placing t)
    {
        TakeOff(c, t);
        if (t.State != FactState.Idea && (t.Existing is null || t.Choice != Clash.Same))
            Firmer.AddRange(t.On.Where(k => c.Threads.Any(p => p.Key == k)).Except(Firmer).ToList());
    }

    /// <summary>Puts Claude's suggestions on the list. Gives how many there were, or null if the answer couldn't be read.</summary>
    public int? Read(Campaign c, IReadOnlyList<Entry> parts, string? block)
    {
        if (Proposals.Read<OrganizeProposal>(block) is not { } answer) return null;
        var types = (answer.NewPages ?? []).Where(p => !string.IsNullOrWhiteSpace(p?.Title)).DistinctBy(p => p.Title!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(p => p.Title!.Trim(), p => p.Type is ThreadType.Story or ThreadType.Npc or ThreadType.Location or ThreadType.Loot ? p.Type : p.Type == "story" ? ThreadType.Story : ThreadType.Npc, StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var p in answer.Things ?? [])
        {
            if (p is null || p.Part < 1 || p.Part > parts.Count) continue;
            var part = parts[p.Part - 1];
            var thing = new Placing { Part = part.Id, Words = p.Words?.Trim() ?? "", Text = p.Text?.Trim() ?? "", Suggested = true, Kind = EntryKind.All.Contains(p.Kind) ? p.Kind : null, Reason = p.Reason?.Trim() is { Length: > 0 } why ? why : null };
            if (Find(part, thing) is { } at)
            {
                if (Things.Any(t => t.Part == part.Id && Find(part, t) is { } r && at.Start < r.End && at.End > r.Start && t.Text.Equals(thing.Text, StringComparison.OrdinalIgnoreCase))) continue;
                thing.At = at.Start;
                // A stat block is taken as it stands, so nothing in it changes on the way.
                if (thing.Text.Length == 0 && Journal.Pick(part, at.Start, at.End) is { Problem: null } whole) (thing.Text, thing.Words) = (whole.Words.Trim(), part.Text[whole.Start..whole.End]);
            }
            if (thing.Text.Length == 0 || Things.Any(t => t.Text.Equals(thing.Text, StringComparison.OrdinalIgnoreCase))) continue;
            if (thing.Kind is not null) thing.Title = p.Name?.Trim() is { Length: > 0 } name ? name : Heading(thing.Text);
            foreach (var on in Proposals.Lines(p.On))
            {
                if (c.Threads.FirstOrDefault(t => t.Key.Equals(on, StringComparison.OrdinalIgnoreCase)) is { } there) { if (there.Type != ThreadType.Taste) Put(thing, there.Key); }
                else if (types.TryGetValue(on, out var type)) Put(thing, PageNamed(c, on, type));
                else if (Links.Resolve(c, on) is [CampaignThread { Type: not ThreadType.Taste } named]) Put(thing, named.Key);
            }
            if (p.Clash is not null && c.Entries.FirstOrDefault(e => e.Id == p.Clash && e.State is not null and not FactState.Retired) is { } old)
                // An idea can give way to another idea. Losing prep or canon to one is for the GM to choose.
                (thing.Existing, thing.Choice) = (old.Id, old.State == FactState.Idea && Versions.CanReplace(old) ? Clash.Replace : Clash.Both);
            else { thing.Reason = null; Compare(c, thing); }
            thing.Number = ++Last;
            Things.Add(thing);
            added++;
        }
        Undecided = Proposals.Lines(answer.Undecided);
        Already = (answer.Already ?? []).Where(a => !string.IsNullOrWhiteSpace(a?.Text) && c.Entries.Any(e => e.Id == a.Entry && e.State is not null and not FactState.Retired)).Select(a => new AlreadyThere(a.Text!.Trim(), a.Entry!)).ToList();
        return added;
    }
}
