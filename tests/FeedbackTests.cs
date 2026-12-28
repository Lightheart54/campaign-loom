using Xunit;

namespace CampaignLoom.Tests;

public sealed class FeedbackTests
{
    private const string List = "https://github.com/someone/app/issues";

    [Fact]
    public void A_bug_is_filled_in_on_GitHubs_page_with_the_versions()
    {
        var bug = new Feedback(FeedbackKind.Bug, " Sync & save #1 ", "It stopped.\nTwice.", "Chose Sync");
        Assert.True(bug.Ready);
        Assert.Equal("Bug: Sync & save #1", bug.Subject);
        Assert.Equal($"It stopped.\nTwice.\n\n**What I did before it happened**\n\nChose Sync\n\n{Feedback.About}", bug.Body);
        Assert.StartsWith("Campaign Loom ", Feedback.About);
        Assert.Equal($"{List}/new?title={Uri.EscapeDataString(bug.Subject)}&body={Uri.EscapeDataString(bug.Body)}", bug.Url(List));
        Assert.DoesNotContain("#", bug.Url(List));
    }

    [Fact]
    public void An_idea_holds_only_what_the_GM_wrote() =>
        Assert.Equal("A dice roller.", new Feedback(FeedbackKind.Idea, "Dice", "A dice roller.", "Typed while it was still a bug").Body);

    [Fact]
    public void It_needs_a_title_and_a_text()
    {
        Assert.False(new Feedback(FeedbackKind.Bug, " ", "It stopped.").Ready);
        Assert.False(new Feedback(FeedbackKind.Bug, "Sync", null).Ready);
    }

    [Fact]
    public void Text_that_is_too_long_for_an_address_gives_none()
    {
        Assert.NotNull(new Feedback(FeedbackKind.Idea, "Long", string.Concat(Enumerable.Repeat("words ", 500))).Url(List));
        Assert.Null(new Feedback(FeedbackKind.Idea, "Long", new string('x', 8000)).Url(List));
        // Signed out, GitHub puts the address inside another one, where each of these takes 10 characters.
        Assert.Null(new Feedback(FeedbackKind.Idea, "Long", new string('é', 800)).Url(List));
    }
}
