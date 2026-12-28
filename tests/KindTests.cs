using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions.AtTheTable;
using Xunit;

namespace CampaignLoom.Tests;

/// <summary>Stat blocks, tables, maps, handouts and rules as entries, and the update that makes the old pages into them.</summary>
public sealed class KindTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private string G => Path.Combine(root, "g");
    private CampaignStore store;

    public KindTests()
    {
        foreach (var kind in new[] { "threads", "entries", "sessions" }) Directory.CreateDirectory(Path.Combine(G, kind));
        File.WriteAllText(Path.Combine(G, "campaign.md"), "---\nformat: 1\n---\n# G\n");
        Put("threads/marsh", "---\ntype: location\ntitle: The marsh\n---\n");
        Put("threads/hob", "---\ntype: npc\ntitle: Old Hob\nlinks: [threads/hound]\n---\nHe keeps [[The list]].\n");
        Put("threads/hound", "---\ntype: stat-block\ntitle: Marsh Hound\naliases: [Mudjaw]\ncolor: '#62a8ff'\nsummary: Big, wet dog.\nstatus: open\nsource: Page 12\nstate: angry\nmood: sour\nlinks: [threads/marsh, threads/map]\n---\n**AC** 13\n");
        Put("threads/list", "---\ntype: handout\ntitle: The list\n---\nThree names.\n");
        Put("threads/tide", "---\ntype: rules\ntitle: Rising water\n---\n| 1 | 2 |\n|:--|:--|\n| a | b |\n");
        Put("threads/map", "---\ntype: map\ntitle: The map\nlinks: [threads/marsh]\n---\n");
        Put("entries/drawn", "---\ntype: entry\non: [threads/map]\nstate: canon\nsession: s1\n---\nHob drew it.\n");
        Put("entries/mine", "---\ntype: entry\non: [threads/hob]\nkind: rumor\ntitle: Mine\n---\nSee [[Rising water]] and [[Marsh Hound]].\n");
        Put("entries/late", "---\ntype: entry\non: [threads/hob, threads/hound]\nstate: idea\n---\nIt was his dog.\n");
        Put("sessions/s1", "---\nid: s1\ntitle: Session 1\nscenes:\n- title: One\n  cast:\n  - thread: threads/hound\n    note: Asleep\n---\n");
        File.WriteAllText(Path.Combine(G, "topics.md"), "---\nfolders:\n- name: Beasts\n  pages: [threads/hound]\n---\n");
        store = new(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    private string PathOf(string key) => Path.Combine(G, key + ".md");
    private void Put(string key, string text) => File.WriteAllText(PathOf(key), text);
    private Campaign Load() => store.Load("g")!;
    private static Entry E(Campaign c, string title) => c.Entries.Single(e => e.Title == title);
    private static CampaignThread T(Campaign c, string name) => c.Threads.Single(t => t.Name == name);
    private Dictionary<string, string> Files() => Directory.GetFiles(G, "*.md", SearchOption.AllDirectories).Where(f => !f.Contains(".studio")).ToDictionary(f => Path.GetRelativePath(G, f), File.ReadAllText);

    [Fact]
    public void Old_pages_become_entries_on_the_pages_they_were_linked_with()
    {
        var c = Load();
        Assert.Null(c.Closed);
        Assert.Empty(c.Errors);
        Assert.Equal(["threads/hob", "threads/map", "threads/marsh"], c.Threads.Select(t => t.Key).Order());

        var hound = E(c, "Marsh Hound");
        Assert.Equal((EntryKind.StatBlock, "entries/hound", "threads/hound", null, "#62a8ff"), (hound.Kind, hound.Id, hound.Was, hound.State, hound.Color));
        Assert.Equal(["threads/marsh", "threads/hob"], EntryPages.Of(c, hound).Select(p => p.Key));
        Assert.Equal(["Marsh Hound", "Mudjaw"], hound.Names);
        // Fields that mean something else on an entry are kept as words, and the others as fields.
        Assert.Equal("Big, wet dog.\n\n**AC** 13\n\nsource: Page 12\n\nstate: angry", hound.Text);
        Assert.Equal("mood", Assert.Single(hound.Extra).Name);
        // Linked in the text only.
        Assert.Equal(["threads/hob"], EntryPages.Of(c, E(c, "The list")).Select(p => p.Key));
        Assert.Equal(["threads/hob"], EntryPages.Of(c, E(c, "Rising water")).Select(p => p.Key));
    }

    [Fact]
    public void A_page_with_canon_of_its_own_stays_until_the_gm_moves_that()
    {
        var c = Load();
        Assert.Equal(0, KindsOfEntry.Convert(G, "threads/map"));
        var drawn = c.Entries.Single(e => e.Id == "entries/drawn");
        store.Save(c, EntryPages.Put(c, drawn, T(c, "hob"))!);
        store.Save(c, EntryPages.TakeOff(c, drawn, T(c, "map"))!);
        Assert.Equal(1, KindsOfEntry.Convert(G, "threads/map"));
        c = Load();
        Assert.Empty(c.Errors);
        Assert.Equal(["threads/marsh"], EntryPages.Of(c, E(c, "The map")).Select(p => p.Key));
        Assert.Equal(FactState.Canon, c.Entries.Single(e => e.Id == "entries/drawn").State);
    }

    [Fact]
    public void What_points_at_an_old_page_still_finds_it_and_isnt_rewritten()
    {
        var before = Files();
        var c = Load();
        Assert.All(new[] { "threads/hob.md", "threads/marsh.md", "sessions/s1.md", "topics.md", "entries/late.md" }, f => Assert.Equal(before[f.Replace('/', Path.DirectorySeparatorChar)], Files()[f.Replace('/', Path.DirectorySeparatorChar)]));
        var hound = E(c, "Marsh Hound");
        Assert.Same(hound, c.Find(c.Sessions[0].Scenes[0].Cast[0].Thread));
        Assert.All(new[] { "Marsh Hound", "mudjaw", "threads/hound", "entries/hound" }, n => Assert.Same(hound, Assert.Single(Links.Resolve(c, n))));
        Assert.Same(hound, Assert.Single(Topics.Own(c)[0].Pages));
        Assert.True(Topics.Move(c, "entries/hound", null));
        Assert.Empty(c.Topics[0].Pages);
        Assert.Same(hound, Table.StatBlock(c, T(c, "hob")));
    }

    [Fact]
    public void The_gms_own_fields_dont_turn_into_the_apps()
    {
        var mine = Load().Entries.Single(e => e.Id == "entries/mine");
        Assert.Equal((null, null), (mine.Kind, mine.Title));
        Assert.Equal(["my_kind", "my_title"], mine.Extra.Select(x => x.Name));
    }

    [Fact]
    public void An_update_that_was_cut_off_can_be_finished()
    {
        var (old, hound) = (File.ReadAllText(Path.Combine(G, "campaign.md")), File.ReadAllText(PathOf("threads/hound")));
        Load();
        var after = Files();
        // Everything was written, but one page wasn't removed yet and neither was the number.
        File.WriteAllText(Path.Combine(G, "campaign.md"), old);
        Put("threads/hound", hound);
        Assert.Empty(Load().Errors);
        Assert.Equal(after, Files());
    }

    [Fact]
    public void An_entry_from_a_pc_that_wasnt_updated_goes_where_its_page_went()
    {
        Load();
        Put("entries/sent", "---\ntype: entry\non: [threads/hound]\nstate: canon\n---\nIt fears bells.\n");
        Put("entries/lost", "---\ntype: entry\non: [threads/nowhere]\nstate: canon\n---\nLost.\n");
        var c = Load();
        Assert.Contains("entries/lost.md", Assert.Single(c.Errors));
        Assert.Contains(T(c, "marsh").Entries, e => e.Text == "It fears bells.");
    }

    [Fact]
    public void One_can_wait_without_a_page_and_be_put_on_one()
    {
        var c = Load();
        var made = Entry.New(c, c.Unplaced, "", "gm", null, "Harbor watch");
        made.Kind = EntryKind.StatBlock;
        store.Save(c, c.Unplaced);
        c = Load();
        made = Assert.Single(c.Unplaced.Entries);
        Assert.EndsWith("harbor-watch", made.Id);
        Assert.Empty(EntryPages.Of(c, made));
        foreach (var p in ThreadEditor.SetState(c, c.Unplaced, made, FactState.Prepped).Threads) store.Save(c, p);
        c = Load();
        made = Assert.Single(c.Unplaced.Entries);
        Assert.Equal(FactState.Prepped, made.State);
        store.Save(c, EntryPages.Put(c, made, T(c, "marsh"))!);
        c = Load();
        Assert.Empty(c.Unplaced.Entries);
        made = E(c, "Harbor watch");
        Assert.Equal(["threads/marsh"], EntryPages.Of(c, made).Select(p => p.Key));
        // Only something with a kind can lose its last page.
        store.Save(c, EntryPages.TakeOff(c, made, T(c, "marsh"))!);
        c = Load();
        Assert.Single(c.Unplaced.Entries);
        var idea = c.Entries.Single(e => e.Id == "entries/late");
        Assert.Null(EntryPages.TakeOff(c, idea, T(c, "hob")));
    }

    [Fact]
    public void Renaming_one_updates_its_links()
    {
        var c = Load();
        var hound = E(c, "Marsh Hound");
        Assert.Single(Links.BrokenByRename(c, hound, "Bog Hound"));
        var (_, pages) = Links.Rename(c, hound, "Bog Hound");
        store.Save(c, hound);
        foreach (var p in pages) store.Save(c, p);
        c = Load();
        Assert.Contains("[[Bog Hound]]", c.Entries.Single(e => e.Id == "entries/mine").Text);
        Assert.Same(E(c, "Bog Hound"), Assert.Single(Links.Resolve(c, "Bog Hound")));
    }

    [Fact]
    public void Claude_is_told_its_name_and_that_it_isnt_canon()
    {
        var c = Load();
        var brief = Brief.Ideation(c, T(c, "marsh"));
        Assert.Contains("AT HAND", brief);
        Assert.Contains("Marsh Hound [stat block]: ", brief);
        Assert.DoesNotContain("GM'S JOURNAL", brief);
        E(c, "Marsh Hound").State = FactState.Prepped;
        brief = Brief.Ideation(c, T(c, "marsh"));
        Assert.DoesNotContain("AT HAND", brief);
        Assert.Contains("Marsh Hound [stat block]: ", brief[brief.IndexOf("PREPPED")..]);
        // It isn't something the party could find out.
        c.Sessions[0].Scenes[0].Secrets.Clear();
        Assert.DoesNotContain(Table.Secrets(c, c.Sessions[0]), e => e.Kind is not null);
    }
}
