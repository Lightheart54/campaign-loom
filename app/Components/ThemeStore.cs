using System.Text.Json;
using CampaignLoom.Campaigns;

namespace CampaignLoom.Components;

/// <summary>The GM's colors for the app. They are for every campaign on this PC, in theme.json with the app's own settings.</summary>
public sealed class ThemeStore
{
    private readonly string path;

    /// <summary>Old is where the colors were kept until December 2026. They are copied from there once.</summary>
    public ThemeStore(string folder, string? old = null)
    {
        path = Path.Combine(Path.GetFullPath(folder), "theme.json");
        try
        {
            if (old is not null && !File.Exists(path) && Path.Combine(old, "theme.json") is var before && File.Exists(before)) File.Copy(before, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try { if (File.Exists(path)) Current = new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))); }
        // The app is still usable in its usual colors, and the file is only replaced when the GM picks new ones.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
    }

    public Theme Current { get; private set; } = new();

    public event Action? Changed;

    /// <summary>Changes one color. Null puts back the usual one.</summary>
    public void Set(string key, string? color)
    {
        var colors = Current.Changed.ToDictionary();
        colors.Remove(key);
        if (color is not null) colors[key] = color;
        Use(colors);
    }

    /// <summary>Replaces all the colors. Any that aren't listed go back to the usual one.</summary>
    public void Use(IReadOnlyDictionary<string, string> colors)
    {
        var next = new Theme(colors);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(next.Changed, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, overwrite: true);
        Current = next;
        Changed?.Invoke();
    }

    /// <summary>The style for anything with the class "tinted" or "tinted-card" that stands for this page. Null if it has no color.</summary>
    public string? Style(IPage? page) => Current.Name((page as CampaignThread)?.Color ?? (page as Entry)?.Color) is { } color ? $"--who:{color}" : null;

    /// <summary>Adds a class only if the page has a color.</summary>
    public string? Class(IPage? page, string name = "tinted") => Style(page) is null ? null : name;
}
