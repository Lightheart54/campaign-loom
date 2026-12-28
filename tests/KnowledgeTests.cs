using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Sessions;
using CampaignLoom.Modules.Sessions.AtTheTable;
using CampaignLoom.Modules.Sessions.Debriefing;
using Xunit;

namespace CampaignLoom.Tests;

public class KnowledgeTests
{
    private static (Campaign C, CampaignThread Bran, CampaignThread Isolde, Entry Canon) Setup(params string[] knownBy)
    {
        var c = new Campaign { Slug = "t", Name = "Test" };
        var bran = new CampaignThread { Key = "threads/bran", Type = ThreadType.Pc, Title = "Bran" };
        var isolde = new CampaignThread { Key = "threads/isolde", Type = ThreadType.Pc, Title = "Isolde Vane", Aliases = ["Izzy"] };
        var story = new CampaignThread { Key = "threads/story", Title = "Story", Links = ["threads/bran"] };
        story.Entries.Add(new() { Id = "entries/a", Text = "The bell is hollow.", State = FactState.Canon, Session = "s1", KnownBy = [.. knownBy] });
        c.Threads.AddRange([bran, isolde, story, new() { Key = "threads/cass", Type = ThreadType.Npc, Title = "Cass" }]);
        c.Sessions.Add(new() { Id = "s1", Key = "sessions/s1", Title = "One" });
        return (c, bran, isolde, story.Entries[0]);
    }

    [Fact]
    public void Who_knows_can_change_both_ways_without_touching_how_settled_it_is()
    {
        var (c, bran, isolde, e) = Setup();
        Assert.Equal("GM only", Knowledge.Label(c, e));
        Knowledge.TellEveryone(e);
        Assert.True(Knowledge.IsPublic(e));
        Knowledge.HideFromAll(e);
        Assert.Empty(e.KnownBy);
        Knowledge.Toggle(e, bran);
        Knowledge.Toggle(e, isolde);
        Assert.Equal(["threads/bran", "threads/isolde"], e.KnownBy);
        Assert.Equal("Bran and Isolde Vane", Knowledge.Label(c, e));
        Knowledge.TellEveryone(e);
        Knowledge.HideFromParty(e);
        Assert.Equal(2, e.KnownBy.Count);
        Knowledge.Toggle(e, bran);
        Knowledge.Toggle(e, isolde);
        Assert.Equal("GM only", Knowledge.Label(c, e));
        Assert.True(e is { Settled: true, Session: "s1" });
    }

    [Fact]
    public void Picking_a_character_means_the_whole_party_no_longer_knows()
    {
        var (_, bran, _, e) = Setup("party");
        Knowledge.Toggle(e, bran);
        Assert.Equal(["threads/bran"], e.KnownBy);
    }

    [Fact]
    public void Names_written_by_hand_are_recognized_and_unknown_ones_are_kept()
    {
        var (c, _, isolde, e) = Setup("izzy", "The Baron", "cass");
        Assert.Equal("Isolde Vane, The Baron and Cass", Knowledge.Label(c, e));
        Assert.Equal(["Bran", "Cass", "Isolde Vane"], Knowledge.Choices(c, e).Select(t => t.Title));
        Knowledge.Toggle(e, isolde);
        Assert.Equal(["The Baron", "cass"], e.KnownBy);
        Knowledge.TellEveryone(e);
        Assert.Equal("All players", Knowledge.Label(c, e));
    }

    [Theory]
    [InlineData("The bell is hollow. (threads/story, s1, only the GM knows)")]
    [InlineData("The bell is hollow. (threads/story, s1, all the players know)", "party")]
    [InlineData("The bell is hollow. (threads/story, s1, known only to Bran, not to the rest of the party)", "threads/bran")]
    public void Claude_is_told_who_knows_each_fact(string line, params string[] knownBy)
    {
        var (c, bran, _, _) = Setup(knownBy);
        foreach (var brief in new[] { SessionBrief.Debrief(c, c.Sessions[0]), SessionBrief.Interview(c, c.Sessions[0]), Brief.Ideation(c, bran) })
        {
            Assert.Contains(line, brief);
            Assert.Contains("uses only what all the players know", brief);
        }
    }

    [Fact]
    public void What_one_character_knows_is_still_a_secret_at_the_table()
    {
        Assert.True(Table.IsSecret(Setup("threads/bran").Canon));
        Assert.False(Table.IsSecret(Setup("party").Canon));
    }

    [Fact]
    public void A_debrief_can_keep_a_secret_with_the_characters_who_had_it()
    {
        var (c, _, _, e) = Setup("threads/bran", "party");
        (e.State, e.Session) = (FactState.Prepped, null);
        c.Sessions[0].Items.Add(new() { Id = "i1", Thread = "threads/story", Entry = e.Id, Outcome = Outcome.Happened, Secret = true });
        Codifier.Apply(c, c.Sessions[0]);
        Assert.Equal((FactState.Canon, "threads/bran"), (e.State!, Assert.Single(e.KnownBy)));
    }
}
