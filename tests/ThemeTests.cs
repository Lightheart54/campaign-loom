using FractalStories.Campaigns;
using FractalStories.Components;
using Xunit;

namespace FractalStories.Tests;

public sealed class ThemeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("fractal-stories").FullName;
    public void Dispose() => Directory.Delete(root, true);

    private static readonly string[] Words = [Theme.Text, Theme.Quiet, Theme.Accent, Theme.Warning, Theme.Problem, .. FactState.All];
    private static readonly string[] Screen = [Theme.Background, Theme.Panel, Theme.Raised];

    [Fact]
    public void The_usual_theme_is_the_approved_look_untouched()
    {
        var theme = new Theme();
        foreach (var part in Theme.Groups.SelectMany(g => g.Parts)) Assert.Equal(part.Usual, theme[part.Key]);
        foreach (var rule in new[]
        {
            "--bg:#101516;", "--panel:#182022;", "--raised:#202a2c;", "--line:#334043;", "--text:#e3e9e8;", "--quiet:#9fb0b0;", "--accent:#4dd5d5;",
            "--prepped:#f0c078;", "--on-accent:#062324;", "--on-prepped:#062324;", "--soft:#263234;", "--canon-soft:#173b3e;", "--taken:#d2bd95;", "color-scheme:dark",
        }) Assert.Contains(rule, theme.Css);
        Assert.Empty(theme.Changed);
        foreach (var (_, color) in ColorField.Suggested) Assert.Equal(color, theme.Name(color));
    }

    [Fact]
    public void Ready_made_themes_need_no_adjusting()
    {
        foreach (var (name, colors) in Theme.Presets)
        {
            var theme = new Theme(colors);
            Assert.False(theme.Clashes, name);
            foreach (var key in Words) Assert.True(theme.Chosen(key) == theme[key], $"{name}: {key} {theme.Chosen(key)} is shown as {theme[key]}");
        }
        Assert.Contains("color-scheme:light", new Theme(Theme.Presets.Single(p => p.Name == "Parchment").Colors).Css);
    }

    [Fact]
    public void Any_color_can_be_read_in_every_ready_made_theme()
    {
        foreach (var (_, colors) in Theme.Presets)
        for (var n = 0; n < 0x1000; n += 7)
        {
            var color = $"#{n:x3}";
            var theme = new Theme(new Dictionary<string, string>(colors) { [Theme.Text] = color, [Theme.Accent] = color });
            foreach (var behind in Screen)
            {
                Assert.True(Shade.Contrast(theme.Name(color)!, theme[behind]) >= Shade.Enough, $"{color} on {theme[behind]}");
                Assert.True(Shade.Contrast(theme[Theme.Text], theme[behind]) >= Shade.Enough);
            }
            Assert.True(Shade.Contrast(Shade.On(color = Shade.Clean(color)!), color) >= Shade.Enough);
        }
    }

    [Fact]
    public void Backgrounds_no_text_can_be_read_on_are_reported()
    {
        Assert.True(new Theme(new Dictionary<string, string> { [Theme.Background] = "#000000", [Theme.Panel] = "#ffffff" }).Clashes);
    }

    [Theory]
    [InlineData("#4DD5D5", "#4dd5d5"), InlineData("abc", "#aabbcc"), InlineData(" #123456 ", "#123456")]
    [InlineData("blue", null), InlineData("", null), InlineData(null, null), InlineData("#12345", null), InlineData("#fff;background:url(x)", null)]
    public void Only_a_real_color_gets_through(string? text, string? expected) => Assert.Equal(expected, Shade.Clean(text));

    [Fact]
    public void Colors_are_saved_beside_the_campaigns_and_only_where_they_differ()
    {
        var store = new ThemeStore(root);
        var told = 0;
        store.Changed += () => told++;
        store.Set(Theme.Accent, "#ff0000");
        store.Set(Theme.Text, "#e3e9e8");
        store.Set(Theme.Panel, "nonsense");
        Assert.Equal(3, told);
        Assert.Equal(new Dictionary<string, string> { [Theme.Accent] = "#ff0000" }, new ThemeStore(root).Current.Changed);

        store.Set(Theme.Accent, null);
        Assert.Empty(new ThemeStore(root).Current.Changed);

        File.WriteAllText(Path.Combine(root, "theme.json"), "{ broken");
        Assert.Empty(new ThemeStore(root).Current.Changed);
    }

    [Fact]
    public void A_page_keeps_its_color_and_one_without_keeps_its_file()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "my game", "threads")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.md"), "---\ntitle: A\n---\n");
        File.WriteAllText(Path.Combine(folder, "b.md"), "---\ntitle: B\ncolor: \"#62a8ff\"\n---\nSee [[A]].\n");
        File.WriteAllText(Path.Combine(folder, "c.md"), "---\ntitle: C\ncolor: teal-ish\n---\n");
        using var campaigns = new CampaignStore(root);
        var tints = new ThemeStore(root);
        var c = campaigns.Load("my game")!;
        CampaignThread Get(string name) => c.Threads.Single(t => t.Title == name);

        Assert.Empty(c.Errors);
        Assert.Null(tints.Style(Get("A")));
        Assert.Null(tints.Style(Get("C")));
        Assert.Equal("--who:#62a8ff", tints.Style(Get("B")));

        foreach (var t in c.Threads) campaigns.Save(c, t);
        Assert.DoesNotContain("color", File.ReadAllText(Path.Combine(folder, "a.md")));
        Assert.Contains("color: teal-ish", File.ReadAllText(Path.Combine(folder, "c.md")));

        Get("A").Color = "#ff7fae";
        campaigns.Save(c, Get("A"));
        c = campaigns.Load("my game")!;
        Assert.Equal("#ff7fae", Get("A").Color);

        // A link in the notes takes the color of the page it leads to, and one that leads nowhere has none.
        var html = Links.Html(c, "[[A]] and [[C]] and [[Nobody]]", (_, _) => "/x", tints.Style);
        Assert.Contains("<a class=\"wiki tinted\" style=\"--who:#ff7fae\" href=\"/x\">A</a>", html);
        Assert.Contains("<a class=\"wiki\" href=\"/x\">C</a>", html);
        Assert.Contains("<a class=\"wiki missing\" href=\"/x\">Nobody</a>", html);
        Assert.DoesNotContain("ff7fae", Brief.Ideation(c, Get("A")));
    }
}
