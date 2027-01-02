using System.Text.Json;

namespace CampaignLoom.Modules.Sessions.Debriefing;

/// <summary>Whether the GM tells a session and sorts it on two pages, or side by side. It is for every campaign on this PC, in debrief.json with the app's own settings.</summary>
public sealed class DebriefLayout
{
    private sealed record Saved(bool SideBySide);

    private readonly string file;

    public DebriefLayout(string folder)
    {
        file = Path.Combine(Path.GetFullPath(folder), "debrief.json");
        try { if (File.Exists(file)) SideBySide = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file))?.SideBySide == true; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
    }

    public bool SideBySide { get; private set; }

    public void Use(bool sideBySide)
    {
        SideBySide = sideBySide;
        // It still works until the app is closed if it can't be kept.
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(new Saved(sideBySide)));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
