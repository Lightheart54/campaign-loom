using CampaignLoom.Campaigns;
using Xunit;

namespace CampaignLoom.Tests;

public sealed class FormatTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom-format").FullName;
    private readonly CampaignStore store;
    private string Head => Path.Combine(root, "g", "campaign.md");
    private string Page => Path.Combine(root, "g", "threads", "a.md");

    public FormatTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Page)!);
        File.WriteAllText(Page, "---\ntitle: A\n---\nNotes.\n");
        store = new CampaignStore(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    [Theory]
    [InlineData("# Winter Vale\n", "Winter Vale", 1)]
    [InlineData("---\nformat: 1\n---\n# Winter Vale\n", "Winter Vale", 1)]
    [InlineData("\uFEFF---\r\n# Not the name\r\nformat: 7\r\n---\r\n\r\n# Winter Vale\r\n", "Winter Vale", 7)]
    [InlineData("---\nmine: x\n---\n# Winter Vale\n", "Winter Vale", 1)]
    [InlineData("", null, 1)]
    public void The_name_and_number_are_read(string text, string? name, int format) =>
        Assert.Equal((name, format, null), CampaignStore.Head(text));

    [Theory]
    [InlineData("two")]
    [InlineData("0")]
    [InlineData("1.5")]
    [InlineData("[1]")]
    public void A_number_that_makes_no_sense_is_reported_and_the_campaign_still_opens(string format)
    {
        File.WriteAllText(Head, $"---\nformat: {format}\n---\n# G\n");
        var c = store.Load("g")!;
        Assert.Equal(("G", false), (c.Name, c.IsNewer));
        Assert.Contains("campaign.md", Assert.Single(c.Errors));
        Assert.Single(c.Threads);
    }

    [Fact]
    public void Opening_and_saving_adds_no_number_to_an_older_campaign()
    {
        File.WriteAllText(Head, "# G\n");
        var c = store.Load("g")!;
        store.Save(c, c.Threads[0]);
        Assert.Equal("# G\n", File.ReadAllText(Head));
    }

    [Fact]
    public void A_campaign_in_a_newer_format_is_never_read_or_written()
    {
        var old = store.Load("g")!;
        File.WriteAllText(Head, $"---\nformat: {CampaignStore.Format + 1}\n---\n# G\n");
        var c = store.Load("g")!;
        Assert.Equal(("G", true), (c.Name, c.IsNewer));
        Assert.Empty(c.Pages);
        Assert.Empty(c.Errors);

        // A page that was open before the campaign changed still has the old one.
        var before = File.ReadAllText(Page);
        old.Threads[0].Title = "Changed";
        Assert.Throws<IOException>(() => store.Save(old, old.Threads[0]));
        Assert.Throws<IOException>(() => store.SaveNotes(old, old.Threads[0], "New notes", "Notes.\n"));
        Assert.Throws<IOException>(() => store.SaveTopics(old));
        Assert.Throws<IOException>(() => store.Create(old, new CampaignThread { Key = "threads/b", Title = "B" }));
        Assert.Equal(before, File.ReadAllText(Page));
        Assert.Equal(["a.md"], Directory.GetFiles(Path.GetDirectoryName(Page)!).Select(Path.GetFileName));
    }
}
