using System.Text;
using System.Text.Json.Nodes;
using CampaignLoom.Campaigns;

namespace CampaignLoom.Chat;

/// <summary>
/// What an AI can look up by itself while it answers one question. It can only read, and it gets the same as when the GM names a page: no ideas,
/// journals or retired facts, and nothing the GM took out of the chat. Each AI has its own way to call these, and the answers all come from here.
/// </summary>
public sealed class Lookups(Campaign c, ChatPicks? picks = null)
{
    public sealed record Tool(string Name, string About, string Input, string InputAbout)
    {
        /// <summary>What it needs, as a JSON schema.</summary>
        public JsonObject Schema => new()
        {
            ["type"] = "object", ["required"] = new JsonArray(Input), ["properties"] = new JsonObject { [Input] = new JsonObject { ["type"] = "string", ["description"] = InputAbout } },
        };
    }

    public static readonly IReadOnlyList<Tool> Tools =
    [
        new("search", "Finds pages, facts, items, creatures and scenes of any session that use these words. Gives short excerpts with the key of each page.", "words", "A few words, such as a name or a place."),
        new("read_page", "Reads one page: a character, place, item, storyline, creature or session.", "page", "Its key, such as threads/example or sessions/s3, or its name."),
    ];

    /// <summary>Goes with the instructions of the step, for an AI that gets these.</summary>
    public const string Instructions = """


        You can look things up in the campaign with the tools search and read_page. What they return counts as part of the brief, and says how
        certain each thing is. When the question is about something the brief doesn't say, look before you answer that you don't know it. Don't
        look up what the brief already says, and a few lookups are enough. If you find nothing, say so, and don't fill the gap with something made up.
        """;

    /// <summary>The most that one answer holds, in characters.</summary>
    private const int Most = 20_000;

    /// <summary>What the GM reads about it.</summary>
    public string Say(string tool, JsonNode? input) => tool switch
    {
        "search" => $"searched for “{Word(input, "words")}”",
        "read_page" => $"read {Find(Word(input, "page"))?.Title ?? Word(input, "page")}",
        _ => tool,
    };

    public string Run(string tool, JsonNode? input)
    {
        try
        {
            var said = tool switch { "search" => Search(Word(input, "words")), "read_page" => Read(Word(input, "page")), _ => "There is no such tool." };
            return said.Length > Most ? said[..Most] + "\n… The rest is left out because it is too long." : said;
        }
        // The GM can change something on the page at this moment.
        catch (InvalidOperationException) { return "The campaign was just being changed. Try again."; }
    }

    private static string Word(JsonNode? input, string name) => input is JsonObject o && o[name] is JsonValue v && v.TryGetValue(out string? s) ? s.Trim() : "";

    private bool Out(IPage p) => picks is not null && (ChatContext.IsOut(picks, p) || picks.Hidden.Contains(p.Key)) || p is CampaignThread { Type: ThreadType.Taste };

    private IPage? Find(string name) => c.Find(name) is { } known ? known : c.Sessions.FirstOrDefault(s => s.Key == name)
        ?? c.Threads.Concat<IPage>(c.Named).Concat(c.Sessions).Where(p => p.Names.Contains(name, StringComparer.OrdinalIgnoreCase)).ToList() switch { [var only] => only, _ => null };

    private string Read(string name)
    {
        if (Find(name) is not { } page || page is Brainstorm || page is Entry { State: FactState.Retired or FactState.Idea }) return $"No page is called {name}, or several are. Search for it to get its key.";
        if (Out(page)) return "The GM left this page out of the chat. Don't ask for it again.";
        return page is Session s ? Played(s) : Brief.Parts(c, new() { Named = [page.Key], Hidden = picks?.Hidden ?? [] }, $"{page.Title}. Each part says how certain it is.").Trim();
    }

    private string Played(Session s)
    {
        var b = new StringBuilder($"{s.Id}, {s.Title}{(s.Date is null ? "" : $", {s.Date}")}\n");
        Brief.Canon(b, c, c.Threads, e => e.Session == s.Id && Open(e));
        if (s.Recaps.Count > 0) b.Append("\nWHAT HAPPENED, in the GM's words\n");
        foreach (var r in s.Recaps) b.Append($"- {r.Thread}: {Brief.Lines(r.Text)}\n");
        b.Append("\nITS SCENES, as they were planned. This doesn't say that any of it happened, unless it is marked.\n");
        foreach (var x in s.Scenes) b.Append($"- {Planned(x)}\n");
        if (s.Scenes.Count == 0) b.Append("- none\n");
        return Links.Plain(b.ToString());
    }

    private string Planned(Scene x) => $"{x.Title}. {x.ReadAloud} {string.Join(" ", x.Beats.Select(b => (b.Happened ? "[happened] " : "") + b.Text))}"
        + (x.Cast.Count == 0 ? "" : $" In it: {string.Join("; ", x.Cast.Select(p => $"{c.Find(p.Thread)?.Title ?? p.Thread} {p.Note}".Trim()))}");

    /// <summary>What an AI may find without the GM choosing it.</summary>
    private bool Open(Entry e) => (e.State is FactState.Canon or FactState.Working or FactState.Prepped || e.State is null && e.Kind is not null)
        && picks?.Hidden.Contains(e.Id) != true && !EntryPages.Of(c, e).Any(Out);

    private string Search(string words)
    {
        var wanted = words.Split([' ', ',', '.', '?', '!', '"', '“', '”'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return "Search for at least one word of three letters or more.";

        var all = new List<(string Where, string Text)>();
        foreach (var t in c.Threads.Where(t => !Out(t)))
        {
            all.Add(($"{t.Key} [{ThreadType.Label(t.Type).ToLowerInvariant()}]", $"{string.Join(", ", t.Names)}. {t.Summary}"));
            // An item or place is often described only in its notes.
            if (!ThreadType.Things.Contains(t.Type)) continue;
            if (!string.IsNullOrWhiteSpace(t.Body)) all.Add(($"{t.Key}, the GM's notes, unconfirmed", t.Body));
            all.AddRange(t.Entries.Where(e => e is { State: null, Kind: null } && picks?.Hidden.Contains(e.Id) != true).Select(e => ($"{t.Key}, the GM's journal, unconfirmed", Links.Remaining(e.Text))));
        }
        all.AddRange(c.Entries.Where(Open).Select(e => (
            $"{string.Join(" and ", EntryPages.Of(c, e).Select(p => p.Key).DefaultIfEmpty(e.Id))}, {(e.State is null ? "at hand" : e.Early ? "canon, not in play yet" : FactState.Label(e.State).ToLowerInvariant())}{(e.Session is null ? "" : $", {e.Session}")}, {Knowledge.ForClaude(c, e)}",
            (e.Title is null ? "" : $"{e.Title}: ") + e.Text)));
        foreach (var s in c.Sessions.Where(s => !Out(s)))
        {
            all.AddRange(s.Scenes.Select(x => ($"{s.Key}, a scene as it was planned", Planned(x))));
            all.AddRange(s.Recaps.Select(r => ($"{s.Key}, what happened, in the GM's words", r.Text)));
        }

        var found = all.Select(x => (x.Where, Text: Links.Plain(x.Text).ReplaceLineEndings(" "))).Select(x => (x.Where, x.Text, Fits: wanted.Count(w => x.Text.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .Where(x => x.Fits > 0).OrderByDescending(x => x.Fits).Take(12).ToList();
        return found.Count == 0 ? "Nothing in the campaign uses these words." : string.Join("\n", found.Select(x => $"- {Around(x.Text, wanted)} ({x.Where})"));
    }

    /// <summary>The part of a long text where the first of the words is.</summary>
    private static string Around(string text, List<string> wanted)
    {
        const int room = 400;
        if (text.Length <= room) return text;
        var at = wanted.Select(w => text.IndexOf(w, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).Min();
        var from = Math.Clamp(at - room / 3, 0, text.Length - room);
        return (from > 0 ? "…" : "") + text.Substring(from, room) + (from + room < text.Length ? "…" : "");
    }
}
