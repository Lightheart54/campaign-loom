using MudBlazor;

namespace FractalStories.Components;

/// <summary>A MudBlazor text box with the app's settings. Saves when the GM leaves it, unless Immediate is set.</summary>
public class TextBox : MudTextField<string>
{
    public TextBox() => (Variant, Margin, ShrinkLabel) = (Variant.Outlined, Margin.Dense, true);
}

/// <summary>A text box for several lines, which grows with its text.</summary>
public class TextArea : TextBox
{
    public TextArea() => Sizing = InputSizing.Auto;
}

/// <summary>A MudBlazor drop-down with the app's settings.</summary>
public class Picker : MudSelect<string>
{
    public Picker() => (Variant, Margin, ShrinkLabel, Dense) = (Variant.Outlined, Margin.Dense, true, true);
}

/// <summary>A MudBlazor button with the app's settings.</summary>
public class Btn : MudButton
{
    public Btn() => (Variant, DropShadow, Size) = (Variant.Outlined, false, Size.Small);
}

/// <summary>The one button a page wants pressed next.</summary>
public class MainBtn : MudButton
{
    public MainBtn() => (Variant, Color, DropShadow, Size) = (Variant.Filled, Color.Primary, false, Size.Small);
}
