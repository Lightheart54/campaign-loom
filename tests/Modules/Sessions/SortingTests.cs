using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.AtTheTable;
using CampaignLoom.Modules.Sessions.Debriefing;
using Xunit;

namespace CampaignLoom.Tests.Modules.Sessions;

public class SortingTests
{
    private const string Plan = "entries/guide";

    private static (Campaign, Session) Setup()
    {
        var c = new Campaign { Slug = "t", Name = "Test" };
        c.Threads.Add(new() { Key = "threads/cass", Title = "Cass Reed", Type = ThreadType.Npc, Entries = [new() { Id = Plan, On = ["threads/cass"], Text = "Cass offers to guide the party to the tower, and takes the long way around.", State = FactState.Prepped }] });
        c.Threads.Add(new() { Key = "threads/bell", Title = "The sunken bell", Entries = [new() { Id = "entries/bell", On = ["threads/bell"], Text = "The bell is wedged in the channel.", State = FactState.Prepped }] });
        var s = new Session
        {
            Id = "s1", Key = "sessions/s1", Title = "One", Step = "run",
            Concept = new() { Approved = true, Pieces = [new() { Id = "p1", Text = "x", Thread = "threads/cass", Entry = Plan, Decision = Decision.Accepted }, new() { Id = "p2", Text = "y", Thread = "threads/bell", Entry = "entries/bell", Decision = Decision.Accepted }] },
            Scenes = [new() { Title = "Landing", Beats = [new() { Text = "Cass offers to guide the party." }], Cast = [new() { Thread = "threads/cass" }, new() { Thread = "threads/bell" }] }],
        };
        c.Sessions.Add(s);
        return (c, s);
    }

    private static Sorting List(Campaign c, Session s)
    {
        Table.StartDebrief(c, s);
        var list = new Sorting();
        list.Follow(c, s);
        return list;
    }

    [Fact]
    public void A_ticked_beat_is_matched_with_the_plan_and_only_once()
    {
        var (c, s) = Setup();
        Table.Mark(s, s.Scenes[0].Beats[0]);
        var list = List(c, s);
        list.Follow(c, s);
        var t = Assert.Single(list.Waiting);
        Assert.Equal((Plan, Clash.Same), (t.Existing, t.Choice));
        Assert.Equal(["threads/cass"], t.On);
        Assert.Equal("entries/bell", Assert.Single(list.NotUsed(c, s)).Entry);
    }

    [Fact]
    public void Accepting_it_makes_the_plan_canon_in_the_words_the_gm_accepted()
    {
        var (c, s) = Setup();
        Table.Mark(s, s.Scenes[0].Beats[0]);
        var list = List(c, s);
        var t = list.Things[0];
        t.Text = "Cass guided the party.";
        t.On.Add("threads/bell");
        Assert.Null(list.Accept(c, s, t).Problem);
        list.Done(c, t);
        var e = c.Entries.Single(x => x.Id == Plan);
        Assert.Equal((FactState.Canon, "Cass guided the party.", "s1"), (e.State, e.Text, e.Session));
        Assert.Equal(["threads/cass", "threads/bell"], e.On);
        Assert.Equal((true, Plan), (s.Log[0].Sorted, s.Log[0].Entry));
        Assert.Single(s.Items, i => i.Codified);
        list.Follow(c, s);
        Assert.Empty(list.Things);
    }

    [Fact]
    public void A_quick_note_goes_on_the_pages_it_names_or_the_story_of_its_scene()
    {
        var (c, s) = Setup();
        Table.Mark(s, s.Scenes[0].Beats[0]);
        Table.Note(s, "Cass lied about the post.");
        Table.Note(s, "They burned the boat.");
        var list = List(c, s);
        Assert.Equal(["threads/cass"], list.Things[1].On);
        Assert.Equal(["threads/bell"], list.Things[2].On);
        Assert.Null(list.Things[1].Existing);
    }

    [Fact]
    public void Something_that_went_differently_retires_the_plan_and_crosses_out_what_was_told()
    {
        var (c, s) = Setup();
        var told = Journal.Say(c, s, "They cut the bell loose. Then they ran.", "gm")!;
        var list = List(c, s);
        Assert.Null(list.Add(c, s, told, 0, 24));
        var t = list.Things[0];
        Assert.Equal(new Links.Mark(0, 24, t.Number), Assert.Single(list.Marks(told)));
        (t.Existing, t.Choice) = ("entries/bell", Clash.Replace);
        Assert.Equal("Choose a page for it first.", list.Accept(c, s, t).Problem);
        t.On.Add("threads/bell");
        Assert.Null(list.Accept(c, s, t).Problem);
        Assert.Equal(FactState.Retired, c.Entries.Single(e => e.Id == "entries/bell").State);
        var made = c.Entries.Single(e => e.Replaces == "entries/bell");
        Assert.Equal((FactState.Canon, "They cut the bell loose."), (made.State, made.Text));
        Assert.Equal(made.Id, Assert.Single(Links.TakenIn(told.Text)).Became);
    }

    [Fact]
    public void Accepting_one_thing_leaves_the_other_answers_alone()
    {
        var (c, s) = Setup();
        Table.Mark(s, s.Scenes[0].Beats[0]);
        s.Items.Add(new() { Id = "i9", Text = "They bribed the clerk", Thread = "threads/bell", Outcome = Outcome.Happened });
        var list = List(c, s);
        Assert.Equal(2, list.Waiting.Count());
        list.Accept(c, s, list.Things.Single(t => t.Existing == Plan));
        Assert.False(s.Items.Single(i => i.Id == "i9").Codified);
    }

    [Fact]
    public void What_was_not_used_can_be_kept_or_dropped()
    {
        var (c, s) = Setup();
        var list = List(c, s);
        var unused = list.NotUsed(c, s);
        Assert.Equal(2, unused.Count);
        Assert.Null(Sorting.Answer(c, s, unused[0], Outcome.NotYet).Problem);
        Assert.Null(Sorting.Answer(c, s, unused[1], Outcome.Dropped).Problem);
        Assert.Equal((FactState.Prepped, true), (c.Entries.ElementAt(0).State, c.Entries.ElementAt(0).Shelved));
        Assert.Equal(FactState.Retired, c.Entries.ElementAt(1).State);
        Assert.Empty(list.NotUsed(c, s));
    }

    [Fact]
    public void Skipping_something_planned_puts_it_back_with_what_was_not_used()
    {
        var (c, s) = Setup();
        Table.Note(s, "Cass offers", NoteKind.Revealed, c.Entries.ElementAt(0));
        var list = List(c, s);
        Assert.Single(list.NotUsed(c, s));
        Assert.True(Sorting.Skip(s, list.Things[0]));
        list.Follow(c, s);
        Assert.Empty(list.Waiting);
        Assert.Equal(2, list.NotUsed(c, s).Count);
    }

    [Fact]
    public void An_ai_improves_what_is_there_but_not_what_the_gm_changed_and_settles_nothing()
    {
        var (c, s) = Setup();
        Table.Mark(s, s.Scenes[0].Beats[0]);
        Table.Note(s, "burned boat");
        Journal.Say(c, s, "They cut the bell loose and met Wren.", "gm");
        var list = List(c, s);
        list.Things[1].Edited = true;
        var parts = Sorting.Parts(c, s);
        Assert.Equal(3, parts.Count);
        var brief = SessionBrief.Sort(c, s, parts);
        Assert.Contains("[Part 3, told by the GM]", brief);
        Assert.Contains($"- {Plan}:", brief);
        Assert.Equal(2, list.Read(c, s, parts, """
            {"things":[{"part":1,"words":"","text":"Cass guided them.","on":["threads/cass"],"plan":"entries/guide","differently":false,"secret":false},
            {"part":2,"words":"","text":"The boat burned.","on":["threads/bell"],"plan":null,"differently":false,"secret":false},
            {"part":3,"words":"They cut the bell loose","text":"The party cut the bell loose.","on":["threads/bell","Wren"],"plan":"entries/bell","differently":true,"secret":false}],
            "newPages":[{"title":"Wren","type":"npc"}],"undecided":["Whether Wren lied."]}
            """));
        Assert.Equal(["Cass guided them.", "burned boat", "The party cut the bell loose."], list.Things.Select(t => t.Text));
        Assert.Equal(("entries/bell", Clash.Replace), (list.Things[2].Existing, list.Things[2].Choice));
        Assert.Equal(["threads/bell", "new:Wren"], list.Things[2].On);
        Assert.All(c.Entries.Where(e => e.State is not null), e => Assert.Equal(FactState.Prepped, e.State));
        var done = list.Accept(c, s, list.Things[2]);
        Assert.Equal("Wren", Assert.Single(done.New!).Title);
        Assert.Null(list.Read(c, s, parts, "not json"));
    }

    [Fact]
    public void The_layout_is_kept()
    {
        var folder = Directory.CreateTempSubdirectory("loom-layout").FullName;
        try
        {
            Assert.False(new DebriefLayout(folder).SideBySide);
            new DebriefLayout(folder).Use(true);
            Assert.True(new DebriefLayout(folder).SideBySide);
        }
        finally { Directory.Delete(folder, true); }
    }
}
