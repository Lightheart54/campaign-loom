using CampaignLoom.Campaigns;
using CampaignLoom.Modules;
using CampaignLoom.Modules.Brainstorming;
using CampaignLoom.Chat;
using Xunit;

namespace CampaignLoom.Tests.Modules.Brainstorming;

public sealed class BrainstormTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private readonly CampaignStore store;
    private string G => Path.Combine(root, "g");

    public BrainstormTests()
    {
        foreach (var kind in new[] { "threads", "entries", "sessions" }) Directory.CreateDirectory(Path.Combine(G, kind));
        File.WriteAllText(Path.Combine(G, "campaign.md"), "---\nformat: 2\n---\n# G\n");
        Put("threads/ferry", "---\ntitle: The empty ferry\n---\nMy notes.\n");
        Put("threads/cass", "---\ntype: npc\ntitle: Cass Reed\nsummary: Runs the ferry.\n---\n");
        Put("threads/wren", "---\ntype: npc\ntitle: Wren Tull\n---\n");
        Put("entries/fact", "---\ntype: entry\non: [threads/cass]\nstate: canon\nsession: s1\n---\nCass was seen at dusk.\n");
        Put("entries/maybe", "---\ntype: entry\non: [threads/cass]\nstate: idea\n---\nCass has a twin.\n");
        Put("entries/start", "---\ntype: entry\non: [threads/ferry]\nstate: idea\n---\nThe rope was cut.\n");
        store = new(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    private void Put(string key, string text) => File.WriteAllText(Path.Combine(G, key + ".md"), text);
    private Campaign Load() => store.Load("g")!;

    /// <summary>A saved brainstorm with these parts. One that starts with "claude:" is Claude's.</summary>
    private Brainstorm Storm(string? on, params string[] parts)
    {
        var c = Load();
        var b = Brainstorms.New(c, on);
        c.Brainstorms.Add(b);
        foreach (var p in parts) Brainstorms.Say(c, b, p.StartsWith("claude:") ? p[7..] : p, p.StartsWith("claude:") ? "claude" : "gm");
        store.Save(c, b);
        return b;
    }

    [Fact]
    public void An_older_campaign_gets_the_number_and_nothing_else_changes()
    {
        var before = Directory.GetFiles(G, "*.md", SearchOption.AllDirectories).Where(f => !f.EndsWith("campaign.md")).ToDictionary(f => f, File.ReadAllText);
        Assert.Empty(Load().Errors);
        Assert.Equal("---\nformat: 3\n---\n# G\n", File.ReadAllText(Path.Combine(G, "campaign.md")));
        Assert.All(before, f => Assert.Equal(f.Value, File.ReadAllText(f.Key)));
    }

    [Fact]
    public void Each_part_keeps_its_place_and_who_wrote_it()
    {
        var b = Storm("threads/ferry", "What if **Cass** cut the rope herself?", "claude:Then who paid her?", "Wren did.");
        var c = Load();
        Assert.Empty(c.Errors);
        var read = Assert.Single(c.Brainstorms);
        Assert.Equal((b.Key, "What if Cass cut the rope herself?", "threads/ferry"), (read.Key, read.Title, read.StartedOn));
        Assert.Equal([("What if **Cass** cut the rope herself?", "gm"), ("Then who paid her?", "claude"), ("Wren did.", "gm")], Brainstorms.Parts(read).Select(e => (e.Text, e.Source!)));
        Assert.Equal([read], Links.Resolve(c, "What if Cass cut the rope herself?"));
        // The name the GM gave it stays.
        read.Title = "The rope";
        Brainstorms.Say(c, read, "And another thing.", "gm");
        Assert.Equal("The rope", read.Title);
        Assert.Null(Brainstorms.Say(c, read, "  \n", "gm"));
    }

    [Fact]
    public void Two_started_in_the_same_minute_are_two_files()
    {
        var c = Load();
        var first = Brainstorms.New(c, "threads/gone");
        c.Brainstorms.Add(first);
        Assert.NotEqual(first.Key, Brainstorms.New(c).Key);
        Assert.Null(first.StartedOn);
    }

    [Fact]
    public void Words_taken_from_it_go_to_a_thread_and_keep_who_said_them()
    {
        Storm("threads/ferry", "Hm.", "claude:Wren took the oil. Nobody saw.");
        var c = Load();
        var b = c.Brainstorms[0];
        var part = Brainstorms.Parts(b)[1];
        var made = Journal.Promote(c, c.Threads.Single(t => t.Name == "wren"), part, 0, 18, FactState.Prepped).Made!;
        store.Save(c, b);
        store.Save(c, c.Threads.Single(t => t.Name == "wren"));

        c = Load();
        Assert.Empty(c.Errors);
        made = Assert.Single(Brainstorms.CameOut(c, c.Brainstorms[0]));
        Assert.Equal(("Wren took the oil.", "claude", FactState.Prepped, "threads/wren"), (made.Text, made.Source, made.State, made.On[0]));
        // Claude is told the new version instead of the words, and only once.
        Assert.Equal("Nobody saw.", Brainstorms.Said(c.Brainstorms[0])[1].Text);
        Assert.Single(ChatContext.For(c, c.Brainstorms[0]), p => p.Entry == made);
    }

    [Fact]
    public void Nothing_in_it_is_a_fact_until_it_is_on_a_thread()
    {
        Storm(null, "Wren did it.");
        var c = Load();
        var part = c.Brainstorms[0].Entries[0];
        Assert.False(ThreadEditor.CanSetState(c, part, FactState.Canon));
        part.State = FactState.Idea;
        store.Save(c, c.Brainstorms[0]);
        Assert.Contains("not on a brainstorm", Assert.Single(Load().Errors));
    }

    [Fact]
    public void Claude_sees_where_it_started_and_the_pages_the_gm_names()
    {
        Storm("threads/ferry", "Cass did it.", "claude:Or Wren Tull did.");
        var c = Load();
        var b = c.Brainstorms[0];
        var texts = ChatContext.For(c, b).Select(p => p.Text).ToList();
        Assert.Contains("The rope was cut.", texts);
        Assert.Contains("Your notes on The empty ferry", texts);
        Assert.Contains("Cass was seen at dusk.", texts);
        // A page that is only named brings what is settled or planned. Claude naming one brings nothing.
        Assert.DoesNotContain("Cass has a twin.", texts);
        Assert.DoesNotContain("What Wren Tull is", texts);

        var brief = Brief.Storm(c, b);
        Assert.Contains("threads/cass: Cass Reed", brief);
        Assert.Contains("- Wren Tull [npc]", brief);
        Assert.DoesNotContain("Cass has a twin.", brief);
        // What was said is sent as the conversation, so it isn't in here a second time.
        Assert.DoesNotContain("Or Wren Tull did.", brief);
    }

    [Fact]
    public void A_page_that_was_taken_out_stays_out_until_it_is_added_again()
    {
        Storm("threads/ferry", "Cass did it.");
        var c = Load();
        var (b, cass, picks) = (c.Brainstorms[0], c.Threads.Single(t => t.Name == "cass"), new ChatPicks());
        List<string> On(IPage p) => ChatContext.For(c, b, picks).Where(x => !x.Fixed && x.Page == p).Select(x => x.Text).ToList();

        ChatContext.RemovePage(picks, cass, ChatContext.For(c, b, picks).Where(p => p.Page == cass));
        Entry.New(c, cass, "Cass owes money.", "gm", FactState.Prepped);
        Assert.Empty(On(cass));
        Assert.Contains("- Cass Reed [npc]", Brief.Storm(c, b, picks));
        ChatContext.RemovePage(picks, c.Threads.Single(t => t.Name == "ferry"), []);
        Assert.Empty(On(c.Threads.Single(t => t.Name == "ferry")));

        ChatContext.Add(picks, cass.Key);
        Assert.Contains("Cass owes money.", On(cass));
        // Added by hand, so now everything on it.
        Assert.Contains("Cass has a twin.", On(cass));
    }

    [Fact]
    public void Other_chats_see_a_brainstorm_only_if_the_gm_adds_it()
    {
        Storm("threads/cass", "The oil was hers.", "claude:It burned for a week.");
        var c = Load();
        var (b, cass) = (c.Brainstorms[0], c.Threads.Single(t => t.Name == "cass"));
        Assert.DoesNotContain("The oil was hers.", Brief.Ideation(c, cass));
        Assert.Contains(ChatContext.Options(c, [], "brainstorm"), o => o.Key == b.Key);

        var picks = new ChatPicks();
        ChatContext.Add(picks, b.Key);
        foreach (var brief in new[] { Brief.Ideation(c, cass, picks), Brief.Added(c, picks) })
        {
            Assert.Contains("The oil was hers.", brief);
            Assert.Contains($"{b.Key}, written by Claude] It burned for a week.", brief);
        }
    }

    [Fact]
    public void An_archived_one_keeps_everything_and_is_active_again_once_something_is_added()
    {
        var file = Path.Combine(G, Storm(null, "Wren did it.").Key + ".md");
        var before = File.ReadAllText(file);
        var c = Load();
        var b = c.Brainstorms[0];
        b.Archived = true;
        store.Save(c, b);
        Assert.Contains("archived: true\n", File.ReadAllText(file));
        c = Load();
        b = c.Brainstorms[0];
        Assert.True(b.Archived);
        Assert.Equal([b], Links.Resolve(c, "Wren did it."));
        Assert.Single(Brainstorms.Parts(b));
        Brainstorms.Say(c, b, "Or not.", "gm");
        store.Save(c, b);
        Assert.Equal(before, File.ReadAllText(file));
    }

    [Fact]
    public void A_chat_can_be_made_a_brainstorm()
    {
        var c = Load();
        var chat = new ChatLog { Title = "New chat", Messages = [new("gm", "Does it fit?"), new("claude", "FIT: explain\nOnly if she had help."), new("gm", "Good.")] };
        store.Save(c, Brainstorms.From(c, chat, "threads/cass"));
        var b = Assert.Single(Load().Brainstorms);
        Assert.Equal(("A chat about Cass Reed", "threads/cass"), (b.Title, b.StartedOn));
        Assert.Equal(["Does it fit?", "**Fits with an explanation.** Only if she had help.", "Good."], Brainstorms.Parts(b).Select(e => e.Text));
        Assert.Equal(["gm", "claude", "gm"], Brainstorms.Parts(b).Select(e => e.Source));
        Assert.Equal(3, chat.Messages.Count);
    }

    [Fact]
    public void A_part_can_show_on_a_thread_and_be_dropped_and_brought_back()
    {
        Storm(null, "Wren rows at night.");
        var c = Load();
        var (b, wren) = (c.Brainstorms[0], c.Threads.Single(t => t.Name == "wren"));
        var part = b.Entries[0];
        Assert.Equal([wren], EntryPages.Named(c, part));
        store.Save(c, EntryPages.Put(c, part, wren)!);
        c = Load();
        part = c.Brainstorms[0].Entries[0];
        Assert.Contains(part, EntryPages.On(c, c.Threads.Single(t => t.Name == "wren")));
        Assert.True(ThreadEditor.ChangeNote(c.Brainstorms[0], part, part.Text, true));
        Assert.Empty(Brainstorms.Parts(c.Brainstorms[0]));
        Assert.True(ThreadEditor.ChangeNote(c.Brainstorms[0], part, part.Text));
        Assert.Single(Brainstorms.Parts(c.Brainstorms[0]));
    }
}
