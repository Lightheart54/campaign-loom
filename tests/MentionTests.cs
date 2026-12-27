using System.Text.RegularExpressions;
using FractalStories.Campaigns;
using Xunit;

namespace FractalStories.Tests;

public class MentionTests
{
    private static Campaign Setup(params (string Type, string Title, string[] Aliases)[] pages)
    {
        var c = new Campaign { Slug = "t", Name = "Test" };
        foreach (var (type, title, aliases) in pages) c.Threads.Add(new() { Key = $"threads/p{c.Threads.Count}", Type = type, Title = title, Aliases = [.. aliases] });
        return c;
    }

    private static readonly (string, string, string[])[] Usual =
    [
        (ThreadType.Npc, "Cass Reed", ["the Heron"]), (ThreadType.Npc, "Elder Tovin", []), (ThreadType.Npc, "Old Tom", []), (ThreadType.Pc, "Hope", []),
        (ThreadType.Story, "The Ledger", []), (ThreadType.Story, "Missing ferry", []), (ThreadType.Npc, "Ana Voss", []), (ThreadType.Npc, "Ana Pike", []),
    ];

    [Theory]
    [InlineData("Then cass met Cass.", "Cass"), InlineData("CASS REED'S boat", "CASS REED"), InlineData("Cassandra and Tomas", "")]
    [InlineData("Tovin and Tom, not an elder or old", "Tovin|Tom"), InlineData("I hope Hope comes", "Hope"), InlineData("Ask the Heron about the Ledger", "Heron|Ledger")]
    [InlineData("The Missing ferry; a missing ferry", "Missing ferry"), InlineData("Missing papers", ""), InlineData("Ana is here. Ana Voss isn't.", "Ana Voss"), InlineData("", "")]
    public void Titles_aliases_and_first_names_are_found_as_whole_words(string text, string expected) =>
        Assert.Equal(expected, string.Join("|", Mentions.In(Setup(Usual), text).Select(m => text.Substring(m.Start, m.Length))));

    [Fact]
    public void A_page_isnt_pointed_out_on_itself_and_a_rename_is_followed()
    {
        var c = Setup(Usual);
        Assert.Empty(Mentions.In(c, "Cass Reed", c.Threads[0]));
        c.Threads[0].Title = "Bo Reed";
        Assert.Empty(Mentions.In(c, "Cass"));
        Assert.Single(Mentions.In(c, "Bo Reed"));
        Assert.Empty(Mentions.In(new Campaign(), "Cass"));
        c.Threads.Add(new() { Key = "threads/x", Title = "Bo Reed" });
        Assert.Equal(2, Mentions.In(c, "Bo Reed").Single().Pages.Count);
    }

    [Fact]
    public void Names_in_notes_are_marked_but_links_and_code_are_left_alone()
    {
        var html = Links.Html(Setup(Usual), "**Cass** & [[Cass Reed]], `Cass`, [Cass](http://x) <DC 15>", (_, _) => "/x", _ => "--who:#ff7fae");
        Assert.Single(Regex.Matches(html, "class=\"mention tinted\""));
        Assert.Contains("title=\"Cass Reed, NPC\"", html);
        Assert.Contains("&lt;DC 15&gt;", html);
        Assert.Contains("<span class=\"mention\"", Links.Html(Setup(Usual), "Cass", (_, _) => ""));
    }

    [Fact]
    public void Every_piece_of_an_entry_still_says_where_it_is_in_the_file()
    {
        const string text = "The rope Cass cut was old.\n\nHope *and Tom* saw it, \\* twice.";
        var html = Links.JournalHtml(Setup(Usual), text, (_, _) => "/x", _ => "/e");
        var pieces = Regex.Matches(html, "data-at=\"(\\d+)\"[^>]*>([^<]*)<").Select(m => (At: int.Parse(m.Groups[1].Value), Text: m.Groups[2].Value)).ToList();
        Assert.Contains((9, "Cass"), pieces);
        Assert.Contains(pieces, p => p.Text == "Tom");
        foreach (var p in pieces) Assert.Equal(p.Text, text.Substring(p.At, p.Text.Length));
    }
}
