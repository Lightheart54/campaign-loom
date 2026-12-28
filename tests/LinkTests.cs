using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.Planning;
using Xunit;

namespace CampaignLoom.Tests;

public sealed class LinkTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private readonly CampaignStore store;

    public LinkTests()
    {
        Put("threads/tovin", "type: npc\ntitle: Elder Tovin\naliases: [Gran]\n", "");
        Put("threads/mirena", "title: Mirena's way out\n",
            "First line\n\n- See [[elder tovin|the elder]] and [[Nobody]].\n\n`[[Elder Tovin]]` is an example.\n");
        PutEntry("1", "threads/mirena", "canon", "Her [[gran]] waits.");
        PutEntry("2", "threads/mirena", "retired", "Old [[Elder Tovin]] plan");
        PutEntry("3", "threads/mirena", "prepped", "Ask [[Elder Tovin]]");
        Put("sessions/s2", "type: session\nid: s2\ntitle: Beneath the Anvils\n", "Met [[Elder Tovin]] and [[threads/mirena|Mirena]].\n");
        store = new CampaignStore(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    private string PathOf(string key) => Path.Combine(root, "g", key + ".md");
    private void Put(string key, string yaml, string body)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(key))!);
        File.WriteAllText(PathOf(key), $"---\n{yaml}---\n{body}");
    }
    private void PutEntry(string name, string on, string state, string text) =>
        Put($"entries/{name}", $"type: entry\non: [{on}]\nstate: {state}\n", text + "\n");
    private Campaign Load()
    {
        var c = store.Load("g")!;
        Assert.Empty(c.Errors);
        return c;
    }
    private static IPage Page(Campaign c, string key) => c.Pages.Single(p => p.Key == key);

    [Theory]
    [InlineData("ELDER TOVIN", "threads/tovin"), InlineData("gran", "threads/tovin"), InlineData("tovin", "threads/tovin")]
    [InlineData("Elder Tovin#Past", "threads/tovin"), InlineData("threads/mirena", "threads/mirena")]
    [InlineData("s2", "sessions/s2"), InlineData("Session 2", "sessions/s2"), InlineData("beneath the anvils", "sessions/s2")]
    public void A_link_finds_a_page_by_name_alias_or_file(string target, string key) =>
        Assert.Equal(key, Assert.Single(Links.Resolve(Load(), target)).Key);

    [Fact]
    public void A_name_two_pages_share_is_never_guessed_but_can_be_settled()
    {
        Put("threads/other", "title: Gran\n", "");
        Put("threads/note", "title: Note\n", "Ask [[Gran]] or [[Gran|her]].");
        var c = Load();
        Assert.Equal(2, Links.Resolve(c, "Gran").Count);
        var (notes, _) = Links.Settle(c, Page(c, "threads/note"), "Gran", Page(c, "threads/other"));
        Assert.Equal("Ask [[threads/other|Gran]] or [[threads/other|her]].", Assert.Single(notes).Notes);
        Assert.Equal("Elder Tovin", Links.TargetFor(c, Page(c, "threads/tovin"), "Elder Tovin"));
        Assert.Equal("threads/tovin", Links.TargetFor(c, Page(c, "threads/tovin"), "Gran"));
    }

    [Fact]
    public void Backlinks_show_their_line_and_skip_code_and_retired_facts()
    {
        var c = Load();
        var to = Links.To(c, Page(c, "threads/tovin"));
        Assert.Equal(["Her [[gran]] waits.", "Ask [[Elder Tovin]]", "See [[elder tovin|the elder]] and [[Nobody]].", "Met [[Elder Tovin]] and [[threads/mirena|Mirena]]."],
            to.Select(r => r.Line).OrderBy(l => l[0] switch { 'H' => 0, 'A' => 1, 'S' => 2, _ => 3 }));
        Assert.Contains(Links.All(c), r => r.Target == "Nobody" && r.Targets.Count == 0);
    }

    [Fact]
    public void Notes_render_links_and_never_raw_html()
    {
        var c = Load();
        var html = Links.Html(c, "> - [[Gran|her \"x\"]] **[[Nobody]]** <script>x</script> `[[Gran]]` [[ ]] [a](/b)", (t, f) => $"/{f.Count}");
        Assert.Contains("<a class=\"wiki\" href=\"/1\">her &quot;x&quot;</a>", html);
        Assert.Contains("<strong><a class=\"wiki missing\" href=\"/0\">Nobody</a></strong>", html);
        Assert.Contains("<code>[[Gran]]</code>", html);
        Assert.Contains("[[ ]]", html);
        Assert.DoesNotContain("<script>", html);
    }

    [Fact]
    public void Renaming_updates_links_and_leaves_canon_wording_examples_and_retired_facts()
    {
        var c = Load();
        var tovin = Page(c, "threads/tovin");
        Assert.Equal(3, Links.BrokenByRename(c, tovin, "Tovin of the Vale").Count);
        Assert.Empty(Links.BrokenByRename(c, tovin, "ELDER TOVIN"));
        var (notes, _) = Links.Rename(c, tovin, "Tovin of the Vale");
        Assert.Contains(notes, n => n.Notes.Contains("See [[Tovin of the Vale|the elder]] and [[Nobody]]") && n.Notes.Contains("`[[Elder Tovin]]`"));
        Assert.Contains(notes, n => n.Notes == "Met [[Tovin of the Vale]] and [[threads/mirena|Mirena]].\n");
        Assert.Equal(["Her [[gran]] waits.", "Old [[Elder Tovin]] plan", "Ask [[Tovin of the Vale]]"], ((CampaignThread)Page(c, "threads/mirena")).Entries.Select(f => f.Text));

        var canon = ((CampaignThread)Page(c, "threads/mirena")).Entries[0];
        canon.Text = "Her [[Tovin of the Vale]] waits.";
        Links.Rename(c, tovin, "M");
        Assert.Equal("Her [[M|Tovin of the Vale]] waits.", canon.Text);
        Assert.Equal(FactState.Canon, canon.State);
        // A name that can't go in a link, or that another page has, uses the file instead.
        Links.Rename(c, tovin, "What [now]?");
        Assert.Equal("Her [[threads/tovin|Tovin of the Vale]] waits.", canon.Text);
    }

    [Fact]
    public void Unknown_fields_survive_a_save_word_for_word()
    {
        const string extra = "tags: [a, 'b']   # mine\nvoice: \"007\"\nstats:\n  hp: 12\n  # inner\n  ac: 5\nstory: |\n  one\n\n  two\n";
        Put("threads/x", $"title: X\n{extra}status: dormant\n", "Body  \n\n");
        var c = Load();
        var x = (CampaignThread)Page(c, "threads/x");
        Assert.Equal(("dormant", "007", null), (x.Status, x.Extra[1].Value, x.Extra[2].Value));
        x.Title = "Y";
        store.Save(c, x);
        store.Save(c, Page(Load(), "threads/x"));
        var text = File.ReadAllText(PathOf("threads/x"));
        Assert.Contains(extra, text);
        Assert.Contains("title: Y\n", text);
        Assert.EndsWith("---\nBody  \n\n", text);
    }

    [Fact]
    public void Custom_fields_can_be_added_but_not_over_the_apps_own()
    {
        var c = Load();
        var tovin = Page(c, "threads/tovin");
        foreach (var name in new[] { "title", "Known", "last_touched", "facts", " " }) Assert.Equal(name == "Known", CampaignStore.CanAddField(tovin, name));
        tovin.Extra.Add(CampaignStore.Field("home: town", "yes: #1\nline"));
        store.Save(c, tovin);
        var saved = Assert.Single(Page(Load(), "threads/tovin").Extra);
        Assert.Equal(("home: town", "yes: #1\nline"), (saved.Name, saved.Value));
        Assert.False(CampaignStore.CanAddField(tovin, "HOME: town"));
    }

    [Fact]
    public void A_field_that_leans_on_another_leaves_the_file_alone()
    {
        Put("threads/x", "title: &t X\nmine: *t\n", "");
        Assert.Contains(store.Load("g")!.Errors, e => e.StartsWith("threads/x.md"));
        Put("threads/x", "{title: X, mine: 1}\n", "");
        Assert.Contains(store.Load("g")!.Errors, e => e.StartsWith("threads/x.md"));
    }

    [Fact]
    public void Saving_notes_touches_nothing_else_and_never_overwrites_someone_elses()
    {
        Put("threads/x", "# mine\ntitle:   X\n", "One");
        var c = Load();
        var x = Page(c, "threads/x");
        Assert.Null(store.SaveNotes(c, x, "Two", "One"));
        Assert.Equal("---\n# mine\ntitle:   X\n---\nTwo", File.ReadAllText(PathOf("threads/x")));
        Assert.Equal("Two", store.SaveNotes(c, x, "Three", "One"));
        Assert.Null(store.SaveNotes(c, x, "Two", "One"));
        // A page loaded before the notes changed must not put the old notes back.
        x.Body = "stale";
        store.Save(c, x);
        Assert.EndsWith("---\nTwo", File.ReadAllText(PathOf("threads/x")));
    }

    [Fact]
    public void Claude_sees_links_as_words_notes_as_unconfirmed_and_nothing_retired()
    {
        var c = Load();
        var mirena = (CampaignThread)Page(c, "threads/mirena");
        var brief = Brief.Ideation(c, mirena);
        Assert.DoesNotContain("[[", brief);
        Assert.Contains("the elder (elder tovin)", brief);
        Assert.True(brief.IndexOf("unconfirmed. Not canon") < brief.IndexOf("First line"));
        Assert.DoesNotContain("Old Elder Tovin plan", brief);
        // A link in a sentence joins the two threads, whichever one it is in.
        Assert.Contains("threads/mirena", Brief.Ideation(c, (CampaignThread)Page(c, "threads/tovin")).Split("CANON")[0]);
        Assert.DoesNotContain("First line", Brief.Ideation(c, (CampaignThread)Page(c, "threads/tovin")));

        var s = Planner.Next(c) ?? (Session)Page(c, "sessions/s2");
        foreach (var step in new[] { SessionBrief.Interview(c, s), SessionBrief.Threads(c, s), SessionBrief.Concept(c, s), SessionBrief.Debrief(c, s) }) Assert.DoesNotContain("First line", step);
    }

    [Fact]
    public void A_retired_fact_does_not_join_threads()
    {
        Put("threads/old", "title: Old\n", "");
        PutEntry("4", "threads/old", "retired", "With [[Gran]]");
        var c = Load();
        Assert.DoesNotContain(ThreadEditor.Related(c, (CampaignThread)Page(c, "threads/tovin")), t => t.Title == "Old");
    }
}
