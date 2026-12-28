using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CampaignLoom.Campaigns;

public record ThreadChange(IReadOnlyCollection<IPage> Threads, IReadOnlyCollection<Session> Sessions);

/// <summary>What the GM can do to a thread at any time, outside a session. What play established is out of reach here: only a debrief changes that.</summary>
public static class ThreadEditor
{
    private static readonly ThreadChange Nothing = new([], []);

    public static CampaignThread New(Campaign c, string type, string title)
    {
        var name = FileName(title);
        var key = $"threads/{name}";
        for (var n = 2; c.Threads.Any(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase)); n++) key = $"threads/{name}-{n}";
        return new() { Key = key, Type = type, Title = title.Trim() };
    }

    /// <summary>Adds an idea. False if the thread already says the same thing.</summary>
    public static bool AddIdea(Campaign c, CampaignThread t, string? text, string source, string? ai = null)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)
            || EntryPages.On(c, t).Any(f => f.State is not null and not FactState.Retired && f.Text.Equals(text, StringComparison.OrdinalIgnoreCase))) return false;
        Entry.New(c, t, text, source, FactState.Idea).Ai = ai;
        return true;
    }

    /// <summary>Canon marked here is early: it hasn't come up in play. What play established and what was replaced can't be changed.</summary>
    public static bool CanSetState(Campaign c, Entry f, string state) =>
        !f.Settled && f.State != state && !EntryPages.OnlyWords(EntryPages.Home(c, f)) && (f.State is not null || Journal.CanPromoteAll(f))
        && state is (FactState.Idea or FactState.Prepped or FactState.Working or FactState.Canon or FactState.Retired)
        && (f.State != FactState.Retired || !c.Entries.Any(o => o.Replaces == f.Id && o.State != FactState.Retired));

    public static ThreadChange SetState(Campaign c, IPage t, Entry f, string state)
    {
        if (!CanSetState(c, f, state)) return Nothing;
        var reliedOn = f.State is FactState.Prepped or FactState.Working or FactState.Canon;
        var firmer = reliedOn && state is FactState.Working or FactState.Canon;
        (f.State, f.Early) = (state, state == FactState.Canon);
        f.Review = false;
        if (state != FactState.Prepped) f.Shelved = false;
        return Changed(c, t, f, flag: reliedOn && !firmer);
    }

    public static ThreadChange Reword(Campaign c, IPage t, Entry f, string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text == f.Text || f.Settled || f.State == FactState.Retired) return Nothing;
        f.Text = text;
        return Changed(c, t, f, flag: true);
    }

    /// <summary>Changes a note in a session or a brainstorm, or drops it and brings it back.</summary>
    public static bool ChangeNote(IPage s, Entry e, string? text, bool dropped = false)
    {
        text = text?.Trim();
        if (!s.Entries.Contains(e) || string.IsNullOrEmpty(text)) return false;
        (e.Text, e.State) = (text, dropped ? FactState.Retired : null);
        return true;
    }

    public static void Link(CampaignThread t, string? other)
    {
        if (!string.IsNullOrEmpty(other) && other != t.Key && !t.Links.Contains(other)) t.Links.Add(other);
    }

    /// <summary>Removes a link whichever of the two threads holds it. Returns the threads that changed.</summary>
    public static IReadOnlyList<CampaignThread> Unlink(CampaignThread t, CampaignThread other) =>
        new[] { (From: t, To: other), (From: other, To: t) }.Where(p => p.From.Links.Remove(p.To.Key)).Select(p => p.From).ToList();

    /// <summary>Links work both ways, whichever thread they were added from.</summary>
    public static IReadOnlyList<CampaignThread> Linked(Campaign c, CampaignThread t) =>
        c.Threads.Where(o => o != t && (t.Links.Contains(o.Key) || o.Links.Contains(t.Key))).ToList();

    /// <summary>Threads joined to this one by a link in either file, by a [[link]] in what either one says, or by an entry that both show.</summary>
    public static IReadOnlyList<CampaignThread> Related(Campaign c, CampaignThread t)
    {
        var refs = Links.All(c).Where(r => r.Targets.Count == 1).ToList();
        return c.Threads.Where(o => o != t && (t.Links.Contains(o.Key) || o.Links.Contains(t.Key) || EntryPages.Shared(c, t, o).Any()
            || refs.Any(r => (r.IsOn(t) && r.Targets[0] == o) || (r.IsOn(o) && r.Targets[0] == t)))).ToList();
    }

    /// <summary>True if the text uses the thread's name or an alias as whole words.</summary>
    public static bool Mentions(CampaignThread t, string text) =>
        t.Aliases.Prepend(t.Title)
            .Select(n => n.StartsWith("The ", StringComparison.OrdinalIgnoreCase) ? n[4..].Trim() : n.Trim())
            .Where(n => n.Length > 2)
            .Any(n => Regex.IsMatch(text, $@"(?<!\w){Regex.Escape(n)}(?!\w)", RegexOptions.IgnoreCase));

    /// <summary>Keeps session plans in step with the GM's latest word, and flags what was built on the fact.</summary>
    internal static ThreadChange Changed(Campaign c, IPage t, Entry f, bool flag)
    {
        // It is saved with its home, whichever page the GM changed it on.
        var flagged = new HashSet<CampaignThread>();
        if (flag) Reviews.Flag(c, f.Id, null, flagged, []);
        var threads = new HashSet<IPage>(flagged) { EntryPages.Home(c, f) ?? t };

        var sessions = new HashSet<Session>();
        foreach (var s in c.Sessions)
        foreach (var piece in s.Concept?.Pieces.Where(p => p.Entry == f.Id) ?? [])
        {
            piece.Text = f.Text;
            piece.Decision = f.State switch
            {
                FactState.Prepped or FactState.Working or FactState.Canon => Decision.Accepted,
                FactState.Idea => Decision.Idea,
                _ => Decision.Dropped,
            };
            sessions.Add(s);
        }
        return new(threads, sessions);
    }

    internal static string FileName(string title, string unnamed = "thread")
    {
        var plain = new string(title.Normalize(NormalizationForm.FormD)
            .Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        var name = Regex.Replace(plain.Replace("'", ""), "[^a-z0-9]+", "-").Trim('-');
        if (name.Length > 60) name = name[..60].Trim('-');
        // Windows reserves a few names, such as con and nul.
        return name.Length == 0 ? unnamed : Regex.IsMatch(name, "^(con|prn|aux|nul|com[0-9]|lpt[0-9])$") ? $"{name}-1" : name;
    }
}
