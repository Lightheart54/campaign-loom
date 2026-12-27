using FractalStories.Campaigns;
using MudBlazor;

namespace FractalStories.Components;

/// <summary>One color the GM can change.</summary>
public record ThemePart(string Key, string Label, string About, string Usual);

/// <summary>
/// The app's look. Both app.css and MudBlazor get their colors from here, so they are only written here. The GM
/// picks the parts, and everything else is worked out from them. Text is made lighter or darker if it couldn't be read.
/// </summary>
public sealed class Theme
{
    public const string Background = "background", Panel = "panel", Raised = "raised", Line = "line",
        Text = "text", Quiet = "quiet", Accent = "accent", Warning = "warning", Problem = "problem";

    public static readonly IReadOnlyList<(string Name, ThemePart[] Parts)> Groups =
    [
        ("The screen",
        [
            new(Background, "Background", "Behind everything", "#101516"),
            new(Panel, "Panels", "The side columns and cards", "#182022"),
            new(Raised, "Boxes", "Buttons, boxes to write in and the open page", "#202a2c"),
            new(Line, "Lines", "Borders between things", "#334043"),
        ]),
        ("Text",
        [
            new(Text, "Main text", "", "#e3e9e8"),
            new(Quiet, "Quiet text", "Labels, dates and hints", "#9fb0b0"),
            new(Accent, "Links and buttons", "Also marks what is selected", "#4dd5d5"),
            new(Warning, "Warnings", "", "#f0c078"),
            new(Problem, "Problems", "Also links that lead nowhere", "#f2a7a0"),
        ]),
        ("How settled something is",
        [
            new(FactState.Idea, "Idea", "", "#c3a6ff"),
            new(FactState.Prepped, "Prep", "", "#f0c078"),
            new(FactState.Working, "Working canon", "", "#8fe0a8"),
            new(FactState.Canon, "Canon", "", "#4dd5d5"),
            new(FactState.Retired, "Dropped", "", "#f2a7a0"),
        ]),
    ];

    private static readonly Dictionary<string, string> Usual = Groups.SelectMany(g => g.Parts).ToDictionary(p => p.Key, p => p.Usual);

    /// <summary>Ready-made themes. Each lists only what differs from the usual colors.</summary>
    public static readonly IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Colors)> Presets =
    [
        ("Studio", new Dictionary<string, string>()),
        ("Ember", new Dictionary<string, string>
        {
            [Background] = "#171210", [Panel] = "#211a17", [Raised] = "#2c2320", [Line] = "#463831",
            [Text] = "#f0e8e2", [Quiet] = "#bba99e", [Accent] = "#ff9d6e",
        }),
        ("Parchment", new Dictionary<string, string>
        {
            [Background] = "#f6f0e2", [Panel] = "#fdf9ef", [Raised] = "#ece3cf", [Line] = "#cfc2a6",
            [Text] = "#2b2620", [Quiet] = "#655a4a", [Accent] = "#17666b", [Warning] = "#875200", [Problem] = "#a5352b",
            [FactState.Idea] = "#6b46b8", [FactState.Prepped] = "#875200", [FactState.Working] = "#276b3d", [FactState.Canon] = "#17666b", [FactState.Retired] = "#a5352b",
        }),
    ];

    private static readonly string[] Sans = ["Segoe UI", "system-ui", "sans-serif"];

    private readonly Dictionary<string, string> chosen;
    private readonly List<string> behind;

    public Theme(IReadOnlyDictionary<string, string>? colors = null)
    {
        chosen = new(Usual);
        foreach (var (key, color) in colors ?? new Dictionary<string, string>())
            if (Usual.ContainsKey(key) && Shade.Clean(color) is { } clean) chosen[key] = clean;

        var soft = new Dictionary<string, string>
        {
            ["soft"] = Tint(Quiet, "#263234", .12), ["accent-soft"] = Tint(Accent, "#174448", .2), ["warning-soft"] = Tint(Warning, "#3b2f1b", .16), ["problem-soft"] = Tint(Problem, "#3a2220", .16),
            ["idea-soft"] = Tint(FactState.Idea, "#2f2942", .16), ["prepped-soft"] = Tint(FactState.Prepped, "#3b2f1b", .16),
            ["working-soft"] = Tint(FactState.Working, "#1f3829", .16), ["canon-soft"] = Tint(FactState.Canon, "#173b3e", .16),
        };
        behind = [chosen[Background], chosen[Panel], chosen[Raised], .. soft.Values];
        Css = MakeCss(soft);
        Mud = MakeMud();
    }

    /// <summary>The colors that differ from the usual ones, which is all that has to be saved.</summary>
    public IReadOnlyDictionary<string, string> Changed => chosen.Where(c => Usual[c.Key] != c.Value).ToDictionary();

    /// <summary>The variables app.css uses.</summary>
    public string Css { get; }
    public MudTheme Mud { get; }

    /// <summary>Every background text can be on.</summary>
    public IReadOnlyCollection<string> Behind => behind;

    /// <summary>True if the backgrounds are so far apart that no color can be read on all of them.</summary>
    public bool Clashes => Shade.Worst(this[Text], behind) < Shade.Enough;

    public string Chosen(string key) => chosen[key];

    /// <summary>The color as it is shown.</summary>
    public string this[string key] => key is Background or Panel or Raised or Line ? chosen[key] : Shade.Readable(chosen[key], behind);

    /// <summary>A page's own color, as it can be read in this theme. Null if it has none, or it isn't a color.</summary>
    public string? Name(string? color) => Shade.Clean(color) is { } clean ? Shade.Readable(clean, [chosen[Background], chosen[Panel], chosen[Raised]]) : null;

    /// <summary>A background with a little of a color in it. The usual theme's were picked by hand, from the mockups.</summary>
    private string Tint(string key, string usual, double much) =>
        chosen[key] == Usual[key] && chosen[Panel] == Usual[Panel] ? usual : Shade.Mix(chosen[Panel], chosen[key], much);

    private string MakeCss(Dictionary<string, string> soft)
    {
        var colors = new Dictionary<string, string>(soft)
        {
            ["bg"] = this[Background], ["panel"] = this[Panel], ["raised"] = this[Raised], ["line"] = this[Line],
            ["accent-strong"] = Tint(Accent, "#1d5558", .3), ["taken"] = chosen[Warning] == Usual[Warning] && !Moved ? "#d2bd95" : Shade.Readable(Shade.Mix(chosen[Warning], chosen[Quiet], .4), behind),
        };
        foreach (var key in (string[])[Text, Quiet, Accent, Warning, Problem, .. FactState.All]) colors[key] = this[key];
        // Text for a solid patch of each color.
        foreach (var key in (string[])[Quiet, Accent, .. FactState.All]) colors[$"on-{key}"] = Shade.On(this[key]);
        return $":root{{color-scheme:{(Shade.IsDark(chosen[Background]) ? "dark" : "light")};{string.Concat(colors.Select(c => $"--{c.Key}:{c.Value};"))}}}";
    }

    /// <summary>The GM changed a background.</summary>
    private bool Moved => new[] { Background, Panel, Raised }.Any(k => chosen[k] != Usual[k]);

    private MudTheme MakeMud()
    {
        var (bg, panel, raised, line, text, quiet) = (this[Background], this[Panel], this[Raised], this[Line], this[Text], this[Quiet]);
        var usualQuiet = !Moved && chosen[Quiet] == Usual[Quiet] && chosen[Line] == Usual[Line];
        var disabled = usualQuiet ? "#7b8a8c" : Shade.Mix(quiet, bg, .3);
        return new()
        {
            // Always MudBlazor's dark set, even for a light theme, so there is one set to fill in.
            PaletteDark = new PaletteDark
            {
                Background = bg, Surface = panel, BackgroundGray = raised, AppbarBackground = bg, DrawerBackground = panel,
                Primary = this[Accent], PrimaryContrastText = Shade.On(this[Accent]), Secondary = quiet, SecondaryContrastText = Shade.On(quiet),
                Warning = this[Warning], WarningContrastText = Shade.On(this[Warning]), Error = this[Problem], ErrorContrastText = Shade.On(this[Problem]),
                TextPrimary = text, TextSecondary = quiet, TextDisabled = disabled,
                ActionDefault = text, ActionDisabled = disabled, ActionDisabledBackground = raised,
                LinesDefault = line, LinesInputs = usualQuiet ? "#64777b" : Shade.Mix(line, quiet, .5), Divider = line,
            },
            LayoutProperties = new() { DefaultBorderRadius = "8px" },
            Typography = new()
            {
                Default = new DefaultTypography { FontFamily = Sans, FontSize = ".9375rem", LineHeight = "1.5", LetterSpacing = "normal" },
                Body1 = new Body1Typography { FontFamily = Sans, FontSize = ".9375rem", LineHeight = "1.5", LetterSpacing = "normal" },
                Body2 = new Body2Typography { FontFamily = Sans, FontSize = ".87rem", LineHeight = "1.5", LetterSpacing = "normal" },
                Button = new ButtonTypography { FontFamily = Sans, FontSize = ".9rem", FontWeight = "500", LetterSpacing = "normal", TextTransform = "none" },
            },
        };
    }
}
