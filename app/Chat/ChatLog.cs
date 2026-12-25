using System.Text.Json;

namespace GmStudio.Chat;

public record ChatMessage(string Role, string Text, int Proposed = 0);

/// <summary>One conversation per session step, so no step inherits another step's chatter.</summary>
public class ChatLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string? SessionId { get; set; }
    public string? LastBrief { get; set; }
    /// <summary>What the GM wrote but Claude hasn't answered, so leaving the page doesn't lose it.</summary>
    public string? Draft { get; set; }
    public List<ChatMessage> Messages { get; set; } = [];

    private static string PathFor(string folder, string session, string step) =>
        Path.Combine(folder, ".studio", "chats", $"{session}-{step}.json");

    public static ChatLog Load(string folder, string session, string step)
    {
        var path = PathFor(folder, session, step);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<ChatLog>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    public void Save(string folder, string session, string step)
    {
        var path = PathFor(folder, session, step);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }
}
