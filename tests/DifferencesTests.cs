using FractalStories.Campaigns;
using Xunit;

namespace FractalStories.Tests;

public sealed class DifferencesTests
{
    private static string Shown(string? before, string? after) => string.Join("\n", Differences.Between(before, after).Select(l => l.Kind switch
    {
        DiffLine.Gap => $"~{l.Skipped}", DiffLine.Added => "+", DiffLine.Removed => "-", _ => " ",
    } + string.Concat(l.Parts.Select(p => p.Changed ? $"[{p.Text}]" : p.Text))));

    [Fact]
    public void Only_the_lines_around_a_change_are_shown_and_the_changed_words_are_marked() =>
        Assert.Equal("~3\n 4\n 5\n-The [old] lord waits.\n+The [young] lord waits.\n 7\n 8",
            Shown("1\n2\n3\n4\n5\nThe old lord waits.\n7\n8\n", "1\n2\n3\n4\n5\nThe young lord waits.\n7\n8\n"));

    [Fact]
    public void A_line_that_was_written_anew_has_no_words_marked() =>
        Assert.Equal("-Speaks quickly.\n+A map of the pier", Shown("Speaks quickly.", "A map of the pier"));

    [Theory, InlineData("a\r\nb\r\n", "a\nb"), InlineData("", null), InlineData(null, null)]
    public void Line_endings_are_not_a_change(string? before, string? after) => Assert.Empty(Differences.Between(before, after));

    [Fact]
    public void A_new_or_removed_file_is_all_one_kind()
    {
        Assert.Equal("+a\n+b", Shown(null, "a\nb\n"));
        Assert.Equal("-a\n-b", Shown("a\nb\n", null));
    }

    [Fact]
    public void A_huge_change_is_still_shown_in_full()
    {
        string Text(string word) => string.Join("\n", Enumerable.Range(0, 4000).Select(n => $"{word}{n}"));
        Assert.Equal(8000, Differences.Between(Text("a"), Text("b")).Count);
    }
}
