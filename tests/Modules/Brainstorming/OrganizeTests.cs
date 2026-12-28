using CampaignLoom.Campaigns;
using CampaignLoom.Modules;
using CampaignLoom.Modules.Brainstorming;
using Xunit;

namespace CampaignLoom.Tests.Modules.Brainstorming;

public sealed class OrganizeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private readonly CampaignStore store;
    private string G => Path.Combine(root, "g");

    public OrganizeTests()
    {
        foreach (var kind in new[] { "threads", "entries", "sessions" }) Directory.CreateDirectory(Path.Combine(G, kind));
        File.WriteAllText(Path.Combine(G, "campaign.md"), $"---\nformat: {CampaignStore.Format}\n---\n# G\n");
        Put("threads/ferry", "---\ntitle: The empty ferry\n---\n");
        Put("threads/oil", "---\ntitle: The lamp oil\n---\n");
        Put("threads/cass", "---\ntype: npc\ntitle: Cass Reed\n---\n");
        Put("threads/edda", "---\ntype: npc\ntitle: Edda Pike\n---\n");
        Put("threads/taste", "---\ntype: taste\ntitle: What they like\n---\n");
        Put("entries/seen", "---\ntype: entry\non: [threads/cass]\nstate: canon\nsession: s1\n---\nCass was seen at dusk.\n");
        Put("entries/took", "---\ntype: entry\non: [threads/oil, threads/cass]\nstate: idea\nknown_by: [threads/cass]\n---\nLisbet took the lamp oil.\n");
        Put("entries/plan", "---\ntype: entry\non: [threads/oil]\nstate: prepped\ndepends_on: [entries/took]\n---\nThe tower is lit.\n");
        store = new(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    private void Put(string key, string text) => File.WriteAllText(Path.Combine(G, key + ".md"), text);
    private Campaign Load() => store.Load("g")!;
    private static Entry At(Campaign c, string id) => c.Entries.Single(e => e.Id == "entries/" + id);

    private Brainstorm Storm(Campaign c, params string[] parts)
    {
        var b = Brainstorms.New(c, "threads/ferry");
        c.Brainstorms.Add(b);
        foreach (var p in parts) Brainstorms.Say(c, b, p.StartsWith("claude:") ? p[7..] : p, p.StartsWith("claude:") ? "claude" : "gm");
        store.Save(c, b);
        return b;
    }

    /// <summary>Accepts it the way the page does, and reads everything again.</summary>
    private Campaign Accept(Campaign c, Organizing plan, Placing t)
    {
        var placed = plan.Accept(c, t);
        Assert.Null(placed.Problem);
        foreach (var page in placed.New ?? []) Assert.True(store.Create(c, page));
        foreach (var page in placed.Pages ?? []) store.Save(c, page);
        plan.Done(c, t);
        c = Load();
        Assert.Empty(c.Errors);
        return c;
    }

    private static Placing Add(Campaign c, Organizing plan, Entry part, string words)
    {
        var at = part.Text.IndexOf(words, StringComparison.Ordinal);
        Assert.Null(plan.Add(c, part, at, at + words.Length));
        return plan.Things[^1];
    }

    [Fact]
    public void Selected_words_go_on_the_pages_they_name_and_nothing_is_saved_until_accepted()
    {
        var c = Load();
        var b = Storm(c, "What if Edda saw it? So Cass owes Edda for keeping quiet. Not sure where Lisbet went.");
        var files = Directory.GetFiles(G, "*.md", SearchOption.AllDirectories).Length;
        var plan = new Organizing();
        var t = Add(c, plan, b.Entries[0], "So Cass owes Edda for keeping quiet.");
        // The page the brainstorm started on isn't filled in.
        Assert.Equal(["threads/cass", "threads/edda"], t.On);
        Assert.Equal(FactState.Idea, t.State);
        Assert.Equal("Some of those words are already on the list.", plan.Add(c, b.Entries[0], 25, 40));
        plan.Save(c, b);
        Assert.Equal(files, Directory.GetFiles(G, "*.md", SearchOption.AllDirectories).Length);
        Assert.Equal(t.Words, Organizing.Load(c, b).Things.Single().Words);

        t.Text = "Cass owes Edda for keeping quiet about the rope.";
        c = Accept(c, plan, t);
        var made = c.Entries.Single(e => e.Text == t.Text);
        Assert.Equal(["threads/cass", "threads/edda"], made.On);
        Assert.Equal(("idea", "gm", b.Entries[0].Id), (made.State, made.Source, made.From));
        Assert.Equal($"What if Edda saw it? ~~So Cass owes Edda for keeping quiet.~~ [[{made.Id}]] Not sure where Lisbet went.", c.Brainstorms[0].Entries[0].Text);
        Assert.Empty(plan.Things);
        Assert.Empty(plan.Firmer);
    }

    [Fact]
    public void A_new_page_is_made_with_the_first_thing_that_needs_it()
    {
        var c = Load();
        var b = Storm(c, "Wren Tull keeps the bell. Later Wren Tull lies about it.");
        var plan = new Organizing();
        var one = Add(c, plan, b.Entries[0], "Wren Tull keeps the bell.");
        Assert.Empty(one.On);
        Assert.Equal("Choose a page for it first.", plan.Accept(c, one).Problem);
        plan.PutNew(c, one, "Wren Tull", ThreadType.Npc);
        // A page that is only on the list is recognized too.
        var two = Add(c, plan, b.Entries[0], "Later Wren Tull lies about it.");
        Assert.Equal(one.On, two.On);
        Assert.DoesNotContain(c.Threads, t => t.Title == "Wren Tull");

        two.State = FactState.Prepped;
        c = Accept(c, plan, one);
        var wren = c.Threads.Single(t => t.Title == "Wren Tull");
        Assert.Equal(ThreadType.Npc, wren.Type);
        Assert.Equal([wren.Key], two.On);
        c = Accept(c, plan, two);
        Assert.Equal(2, EntryPages.On(c, c.Threads.Single(t => t.Title == "Wren Tull")).Count);
        // Prep can change what the summary should say. An idea can't.
        Assert.Equal([wren.Key], plan.Firmer);
    }

    [Fact]
    public void Something_close_can_be_the_same_replaced_or_kept_beside()
    {
        var c = Load();
        var b = Storm(c, "Lisbet took the lamp oil.");
        var plan = new Organizing();
        var t = Add(c, plan, b.Entries[0], "Lisbet took the lamp oil.");
        Assert.Equal(("entries/took", Clash.Same), (t.Existing, t.Choice));
        var before = c.Entries.Count();
        c = Accept(c, plan, t);
        Assert.Equal(before, c.Entries.Count());
        Assert.Contains("[[entries/took]]", c.Brainstorms[0].Entries[0].Text);

        b = Storm(c, "It was Cass who took the lamp oil.");
        t = Add(c, plan, b.Entries[0], "It was Cass who took the lamp oil.");
        (t.Existing, t.Choice) = ("entries/took", Clash.Replace);
        c = Accept(c, plan, t);
        var made = c.Entries.Single(e => e.Replaces == "entries/took");
        Assert.Equal(FactState.Retired, At(c, "took").State);
        // What was built on it follows, and asks for a check.
        Assert.Equal([made.Id], At(c, "plan").DependsOn);
        Assert.True(At(c, "plan").Review);
    }

    [Fact]
    public void What_play_established_is_never_replaced()
    {
        var c = Load();
        var b = Storm(c, "Cass was never there.");
        var plan = new Organizing();
        var t = Add(c, plan, b.Entries[0], "Cass was never there.");
        Assert.DoesNotContain(Organizing.Replaceable(c, t), e => e.Id == "entries/seen");
        (t.Existing, t.Choice) = ("entries/seen", Clash.Replace);
        c = Accept(c, plan, t);
        Assert.Equal(FactState.Canon, At(c, "seen").State);
        Assert.DoesNotContain(c.Entries, e => e.Replaces is not null);
    }

    [Fact]
    public void Canon_marked_here_is_not_in_play_yet()
    {
        var c = Load();
        var b = Storm(c, "Edda is a smuggler.");
        var plan = new Organizing();
        var t = Add(c, plan, b.Entries[0], "Edda is a smuggler.");
        t.State = FactState.Canon;
        var made = Accept(c, plan, t).Entries.Single(e => e.Text == "Edda is a smuggler.");
        Assert.True(made.Early);
        Assert.Null(made.Session);
        Assert.Empty(made.KnownBy);
    }

    [Fact]
    public void A_journal_entry_is_organized_from_its_own_page()
    {
        var c = Load();
        var note = Journal.Write(c, c.Threads.Single(t => t.Key == "threads/cass"), "She hides. Edda helps her.")!;
        store.Save(c, note);
        Assert.Same(note, Organizing.Source(c, note.Id));
        Assert.Null(Organizing.Source(c, "entries/took"));
        var plan = new Organizing();
        var t = Add(c, plan, note, "Edda helps her.");
        Assert.Equal(["threads/cass", "threads/edda"], t.On);
        c = Accept(c, plan, t);
        Assert.Single(Organizing.CameOut(c, Organizing.Source(c, note.Id)!));
    }

    private const string Swarm = "<div class=\"stat-block\">\n\n### Mudlark swarm\n**AC** 12 **HP** 22\n\n</div>";

    [Fact]
    public void Claude_only_fills_the_list_and_what_it_gets_wrong_is_left_out()
    {
        var c = Load();
        var b = Storm(c, "Maybe **Wren Tull** took the oil, not Lisbet. Cass was seen at dusk.", $"claude:A swarm would do.\n\n{Swarm}");
        var parts = Organizing.Parts(b);
        var plan = new Organizing();
        // Quoted without the bold, as Claude may do.
        var answer = """
            {"things": [
              {"part": 1, "words": "Maybe Wren Tull took the oil, not Lisbet.", "text": "Wren Tull took the lamp oil.", "on": ["threads/oil", "Wren Tull", "threads/taste", "Nobody Known"], "clash": "entries/took", "reason": "Only one of them took it."},
              {"part": 2, "words": "Mudlark swarm AC 12 HP 22", "text": "", "on": ["threads/ferry"], "kind": "stat-block", "name": "Mudlark swarm"},
              {"part": 9, "words": "x", "text": "No such part.", "on": []},
              {"part": 1, "words": "", "text": "", "on": []}, null],
             "newPages": [{"title": "Wren Tull", "type": "npc"}, {"title": "Unused", "type": "npc"}],
             "undecided": ["Whether Edda knows."],
             "already": [{"text": "Cass was seen.", "entry": "entries/seen"}, {"text": "Made up.", "entry": "entries/none"}]}
            """;
        var before = c.Entries.Count();
        Assert.Equal(2, plan.Read(c, parts, answer));
        Assert.Equal(before, c.Entries.Count());
        Assert.Equal(["Wren Tull"], plan.Pages.Select(p => p.Title));
        Assert.Equal(["entries/seen"], plan.Already.Select(a => a.Entry));
        Assert.Equal(["Whether Edda knows."], plan.Undecided);
        var (oil, swarm) = (plan.Things[0], plan.Things[1]);
        Assert.Equal(["threads/oil", "new:Wren Tull"], oil.On);
        Assert.Equal(("entries/took", Clash.Replace, FactState.Idea), (oil.Existing, oil.Choice, oil.State));
        Assert.Equal(Swarm, swarm.Text);
        // Asked again, it adds nothing that is on the list, also if the GM skipped it.
        oil.Skipped = true;
        Assert.Equal(0, plan.Read(c, parts, answer));
        oil.Skipped = false;

        c = Accept(c, plan, swarm);
        var block = c.Entries.Single(e => e.Kind == EntryKind.StatBlock);
        Assert.Equal(("Mudlark swarm", "claude", "idea"), (block.Title, block.Source, block.State));
        c = Accept(c, plan, oil);
        Assert.Equal("gm", c.Entries.Single(e => e.Replaces == "entries/took").Source);
        Assert.Contains("~~Maybe **Wren Tull** took the oil, not Lisbet.~~", c.Brainstorms[0].Entries.Single(e => e.Source == "gm").Text);
        Assert.Null(plan.Read(c, parts, "not json"));
        Assert.Null(plan.Read(c, parts, null));
    }

    [Fact]
    public void Claude_gets_the_pages_that_are_named_with_ids_and_only_the_names_of_the_rest()
    {
        var c = Load();
        var b = Storm(c, "Cass lies. ~~Old words.~~ [[entries/took]]");
        var plan = new Organizing { Things = [new() { Text = "Skipped one.", Skipped = true }, new() { Text = "Listed one." }] };
        var brief = StormBrief.Organize(c, b, Organizing.Parts(b), plan);
        Assert.Contains("- entries/seen [canon, happened in play] Cass was seen at dusk.", brief);
        Assert.Contains("- entries/took [idea]", brief);
        Assert.DoesNotContain("The tower is lit", brief);
        Assert.Contains("- threads/oil: The lamp oil", brief);
        Assert.DoesNotContain("What they like", brief);
        Assert.Contains("[part 1, written by the GM]\nCass lies.\n", brief);
        Assert.DoesNotContain("Old words", brief);
        Assert.Contains("SKIPPED BY THE GM: do not suggest these again.\n- Skipped one.", brief);
        Assert.Contains("ALREADY ON THE LIST: do not suggest these again.\n- Listed one.", brief);
        // A page the GM took out of the brainstorm stays out here.
        var picks = new ChatPicks();
        ChatContext.RemovePage(picks, c.Threads.Single(t => t.Key == "threads/cass"), []);
        Assert.DoesNotContain("seen at dusk", StormBrief.Organize(c, b, Organizing.Parts(b), plan, picks));
    }

    [Fact]
    public void Passages_on_the_list_are_pointed_out_and_keep_their_places()
    {
        var c = Load();
        const string text = "One & two. Cass Reed hid it. Three.";
        var html = Links.JournalHtml(c, text, (_, f) => f.Count == 1 ? "/x" : "", _ => "");
        var marked = Links.Marked(html, [new(4, 28, 3)]);
        Assert.Contains("<mark class=\"placing\"><span data-at=\"4\">&amp; two. </span></mark>", marked);
        Assert.Contains("<mark class=\"placing\" data-n=\"3\"><span data-at=\"20\"> hid it.</span></mark><span data-at=\"28\"> Three.</span>", marked);
        static string Bare(string h) => System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(h, "<[^>]*>", ""));
        Assert.Equal(Bare(html), Bare(marked));
        Assert.Equal(html, Links.Marked(html, []));
    }

    [Fact]
    public void Replacing_a_whole_entry_keeps_the_old_one_and_moves_the_plan_along()
    {
        var c = Load();
        var s = new Session { Id = "s1", Key = "sessions/s1", Scenes = [new() { Title = "Tower", Secrets = ["entries/took"] }] };
        c.Sessions.Add(s);
        var (made, change) = Versions.Write(c, At(c, "took"), "Cass took it.");
        foreach (var page in change.Threads.Concat<IPage>(change.Sessions)) store.Save(c, page);
        c = Load();
        made = At(c, made!.Name);
        Assert.Equal(("entries/took", "idea"), (made.Replaces, made.State));
        Assert.Equal(["threads/oil", "threads/cass"], made.On);
        // Who knew the old one may not know the new one.
        Assert.Empty(made.KnownBy);
        Assert.Equal(("Lisbet took the lamp oil.", "retired"), (At(c, "took").Text, At(c, "took").State));
        Assert.Equal([made.Id], c.Sessions.Single().Scenes[0].Secrets);
        Assert.True(At(c, "plan").Review);
        // The old one can come back only once the new one is dropped.
        Assert.False(ThreadEditor.CanSetState(c, At(c, "took"), FactState.Idea));
        ThreadEditor.SetState(c, EntryPages.Home(c, made)!, made, FactState.Retired);
        Assert.True(ThreadEditor.CanSetState(c, At(c, "took"), FactState.Idea));
        Assert.False(Versions.CanReplace(At(c, "seen")));
    }

    [Fact]
    public void A_copy_leaves_the_original_live_until_the_GM_picks_it()
    {
        var c = Load();
        var plan = At(c, "plan");
        var copy = Versions.Fork(c, plan)!;
        store.Save(c, copy);
        c = Load();
        (plan, copy) = (At(c, "plan"), At(c, copy.Name));
        Assert.Equal(("prepped", "idea", plan.Id, plan.Text), (plan.State, copy.State, copy.ForkOf, copy.Text));
        Assert.Equal(["entries/took"], copy.DependsOn);
        copy.Text = "The tower is dark.";
        foreach (var page in Versions.UseInstead(c, copy).Threads) store.Save(c, page);
        c = Load();
        // The plan still relies on it, so it stays prep.
        Assert.Equal(("retired", "prepped", plan.Id), (At(c, "plan").State, At(c, copy.Name).State, At(c, copy.Name).Replaces));

        // What play established can be tried another way, but not replaced.
        var seen = Versions.Fork(c, At(c, "seen"))!;
        Assert.Equal((FactState.Idea, false, null), (seen.State, seen.Settled, seen.Session));
        Assert.Empty(Versions.UseInstead(c, seen).Threads);
        Assert.Equal(FactState.Canon, At(c, "seen").State);
    }

    [Fact]
    public void A_copy_of_a_stat_block_gets_a_name_of_its_own()
    {
        var c = Load();
        var block = Entry.New(c, c.Threads[0], "AC 13", "gm", null, "Reedback");
        block.Kind = EntryKind.StatBlock;
        Assert.Equal(("Reedback (copy)", "stat-block", null), (Versions.Fork(c, block)!.Title, Versions.Fork(c, block)!.Kind, block.State));
        Assert.Single(Links.Resolve(c, "Reedback"));
        Assert.Equal(["Reedback", "Reedback (copy)", "Reedback (copy 2)"], c.Named.Select(e => e.Title));
    }
}
