using MudBlazor;

namespace GmStudio.Components;

/// <summary>The app's look. app.css reads these colors, so they are only written here.</summary>
public static class Theme
{
    private static readonly string[] Sans = ["Segoe UI", "system-ui", "sans-serif"];

    public static readonly MudTheme Studio = new()
    {
        PaletteDark = new PaletteDark
        {
            Background = "#101516", Surface = "#182022", BackgroundGray = "#202a2c",
            AppbarBackground = "#101516", DrawerBackground = "#182022",
            Primary = "#4dd5d5", PrimaryContrastText = "#062324", Secondary = "#9fb0b0", SecondaryContrastText = "#101516",
            Warning = "#f0c078", WarningContrastText = "#101516", Error = "#f2a7a0", ErrorContrastText = "#3a2220",
            TextPrimary = "#e3e9e8", TextSecondary = "#9fb0b0", TextDisabled = "#7b8a8c",
            ActionDefault = "#e3e9e8", ActionDisabled = "#7b8a8c", ActionDisabledBackground = "#202a2c",
            LinesDefault = "#334043", LinesInputs = "#64777b", Divider = "#334043",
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
