using CampaignLoom.Campaigns;
using Xunit;

namespace CampaignLoom.Tests;

public sealed class FormatTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom-format").FullName;
    private readonly CampaignStore store;
    private string Head => Path.Combine(root, "g", "campaign.md");
    private string Backups => Path.Combine(root, "g", ".studio", "backups");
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
    [InlineData("# Winter Vale\n", "Winter Vale", 0)]
    [InlineData("---\nformat: 1\n---\n# Winter Vale\n", "Winter Vale", 1)]
    [InlineData("\uFEFF---\r\n# Not the name\r\nformat: 7\r\n---\r\n\r\n# Winter Vale\r\n", "Winter Vale", 7)]
    [InlineData("---\nmine: x\n---\n# Winter Vale\n", "Winter Vale", 0)]
    [InlineData("", null, 0)]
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
        Assert.Equal(("G", null), (c.Name, c.Closed));
        Assert.Contains("campaign.md", Assert.Single(c.Errors));
        Assert.Single(c.Threads);
    }

    [Theory]
    [InlineData("# G\n\nWords.\n", "---\nformat: 2\n---\n# G\n\nWords.\n")]
    [InlineData("# G\r\nWords.", "---\r\nformat: 2\r\n---\r\n# G\r\nWords.")]
    [InlineData("---\nmine: x\n---\n# G\n", "---\nformat: 2\nmine: x\n---\n# G\n")]
    [InlineData("", "---\nformat: 2\n---\n")]
    public void An_older_campaign_is_updated_when_it_is_opened_and_only_once(string before, string after)
    {
        File.WriteAllText(Head, before);
        var page = File.ReadAllText(Page);
        var c = Assert.Single(store.List());
        Assert.Null(c.Closed);
        Assert.Empty(c.Errors);
        Assert.Single(c.Threads);
        Assert.Equal((after, page), (File.ReadAllText(Head), File.ReadAllText(Page)));
        store.Load("g");
        var backup = Assert.Single(Directory.GetDirectories(Backups));
        Assert.Equal((before, page), (File.ReadAllText(Path.Combine(backup, "campaign.md")), File.ReadAllText(Path.Combine(backup, "threads", "a.md"))));
    }

    [Fact]
    public void A_folder_without_a_campaign_file_is_left_alone()
    {
        Assert.Single(store.Load("g")!.Threads);
        Assert.Equal(["threads"], Directory.GetFileSystemEntries(Path.Combine(root, "g")).Select(Path.GetFileName));
    }

    [Fact]
    public void Every_format_has_the_step_that_leads_to_it() => Assert.True(CampaignStore.Format == Updates.Steps.Count, "Raise CampaignStore.Format and add the step to Updates.Steps together.");

    [Fact]
    public void Later_formats_are_reached_one_step_at_a_time()
    {
        File.WriteAllText(Head, "# G\n");
        var folder = Path.Combine(root, "g");
        void Add(string f, string word) => File.AppendAllText(Path.Combine(f, "threads", "a.md"), word);
        Action<string>[] steps = [_ => { }, f => Add(f, "two "), f => Add(f, "three ")];
        Assert.Null(Updates.Run(folder, 0, steps));
        Assert.Equal(3, CampaignStore.Head(File.ReadAllText(Head)).Format);
        Assert.EndsWith("Notes.\ntwo three ", File.ReadAllText(Page));

        File.WriteAllText(Head, "---\nformat: 2\n---\n# G\n");
        Assert.Null(Updates.Run(folder, 2, steps));
        Assert.Equal("---\nformat: 3\n---\n# G\n", File.ReadAllText(Head));
        Assert.EndsWith("two three three ", File.ReadAllText(Page));
    }

    [Fact]
    public void A_failed_update_puts_every_file_back()
    {
        File.WriteAllText(Head, "# G\n");
        var (folder, page) = (Path.Combine(root, "g"), File.ReadAllText(Page));
        var problem = Updates.Run(folder, 0, [_ => { }, f =>
        {
            File.Delete(Path.Combine(f, "threads", "a.md"));
            File.WriteAllText(Path.Combine(f, "threads", "new.md"), "half");
            throw new InvalidOperationException("Something broke.");
        }]);
        Assert.Contains("put back as they were. Something broke.", problem);
        Assert.Equal(("# G\n", page), (File.ReadAllText(Head), File.ReadAllText(Page)));
        Assert.Equal(["a.md"], Directory.GetFiles(Path.Combine(folder, "threads")).Select(Path.GetFileName));
    }

    [Fact]
    public void A_campaign_that_cant_be_updated_isnt_opened_and_is_tried_only_once()
    {
        File.WriteAllText(Head, "# G\n");
        // A file where the backups go.
        File.WriteAllText(Path.Combine(root, "g", ".studio"), "");
        Assert.Contains("nothing was changed", store.Load("g")!.Closed);
        File.Delete(Path.Combine(root, "g", ".studio"));
        Assert.NotNull(store.Load("g")!.Closed);
        Assert.Equal("# G\n", File.ReadAllText(Head));
        using var restarted = new CampaignStore(root);
        Assert.Null(restarted.Load("g")!.Closed);
    }

    [Fact]
    public void A_campaign_in_a_newer_format_is_never_read_or_written()
    {
        var old = store.Load("g")!;
        File.WriteAllText(Head, $"---\nformat: {CampaignStore.Format + 1}\n---\n# G\n");
        var c = store.Load("g")!;
        Assert.Equal(("G", CampaignStore.Newer), (c.Name, c.Closed));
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
