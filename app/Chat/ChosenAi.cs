using System.Runtime.CompilerServices;
using System.Text.Json;
using CampaignLoom.Modules;

namespace CampaignLoom.Chat;

/// <summary>A model the GM can choose in a chat. Note is what helps to choose, such as its price. One that isn't Usual is only shown when the GM searches.</summary>
public sealed record AiModel(string Id, string Name, string? Note = null, bool Usual = true)
{
    /// <summary>
    /// True if every word is in one of the texts. Only letters and digits count, so "gpt5" finds GPT-5.
    /// </summary>
    public static bool Fits(string? search, params string[] texts)
    {
        var plain = texts.Select(Plain).ToList();
        return (search ?? "").Split(' ').Select(Plain).All(w => plain.Any(t => t.Contains(w, StringComparison.Ordinal)));
    }

    private static string Plain(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}

/// <summary>The models an AI has now, or why they can't be listed.</summary>
public sealed record AiOffer(IReadOnlyList<AiModel> Models, string? Problem = null);

/// <summary>An AI that a module adds, with the models the GM can choose from.</summary>
public interface IAi : IChatProvider
{
    /// <summary>What ai.json calls it, and a conversation that it keeps. It can't change.</summary>
    string Id { get; }
    /// <summary>What its models have in common, above their list.</summary>
    string Title { get; }
    /// <summary>True if it can be asked something: it is set up and has a model.</summary>
    bool Chosen { get; }
    /// <summary>True if the GM can choose from its models.</summary>
    bool Offered { get; }
    /// <summary>What the screens call it, and what is saved with what it writes. Short, and it can be the start of a sentence.</summary>
    string Name { get; }
    /// <summary>The same with its model, where the GM chooses.</summary>
    string Label => Name;
    /// <summary>Where that model comes from, which is shown beside it.</summary>
    string Source => Title;
    /// <summary>The address of the page with its settings.</summary>
    string Settings { get; }
    /// <summary>The id of the model it answers with.</summary>
    string? Model { get; }
    Task<AiOffer> Offer(CancellationToken cancel);
    /// <summary>Answers with this one of its models from now on.</summary>
    void Use(string model);
}

/// <summary>Claude was the only AI at first, so what is saved without a name is from it.</summary>
public static class FirstAi
{
    public const string Id = "claude-code";
    public const string Name = "Claude";
}

/// <summary>
/// The AI that the GM uses: the one they chose last, of those from modules that are on. The choice is for the whole app, in ai.json
/// with its own settings. It can change while the app runs.
/// </summary>
public sealed class ChosenAi : IChatProvider
{
    private sealed record Saved(string? Answers);

    private readonly Features features;
    private readonly IEnumerable<IAi> all;
    private readonly string? file;
    private string? last;

    /// <summary>Without a folder, the choice is forgotten when the app stops.</summary>
    public ChosenAi(Features features, IEnumerable<IAi> all, string? folder = null)
    {
        (this.features, this.all) = (features, all);
        if (folder is null) return;
        file = Path.Combine(Path.GetFullPath(folder), "ai.json");
        try { if (File.Exists(file)) last = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file))?.Answers; }
        // The file is only replaced when the GM chooses something.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The GM chose another AI or model.</summary>
    public event Action? Changed;

    private IEnumerable<IAi> Here => all.Where(a => features.Owner(a.GetType()) is not { } m || features.On(m));

    /// <summary>
    /// The one the GM chose stays the one, even if it can't answer now. It then says why, and no other one gets their words instead.
    /// </summary>
    private IAi? Now => (last is null ? null : Here.FirstOrDefault(a => a.Id == last)) ?? Here.FirstOrDefault(a => a.Chosen);

    /// <summary>True if the app shows what uses an AI.</summary>
    public bool On => Now is not null;

    /// <summary>What the screens call the one that answers now. What it wrote earlier can be from another: see <see cref="Campaigns.Entry.Writer"/>.</summary>
    public string Name => Now?.Name ?? "AI";
    public string Label => Now?.Label ?? "AI";
    public string? Source => Now?.Source;

    /// <summary>Where the GM can put a problem with it right.</summary>
    public string Settings => Now?.Settings ?? "/features";

    /// <summary>The id of the one that answers now.</summary>
    public string? Id => Now?.Id;

    /// <summary>What the GM can choose from.</summary>
    public IReadOnlyList<IAi> Offered => Here.Where(a => a.Offered).ToList();

    /// <summary>Lets this one answer from now on, with the model it had, or with another of its models.</summary>
    public void Choose(string id, string? model = null)
    {
        if (model is not null) all.First(a => a.Id == id).Use(model);
        if (file is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(new Saved(id)));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        last = id;
        Changed?.Invoke();
    }

    public async IAsyncEnumerable<ChatEvent> Send(ChatQuestion question, [EnumeratorCancellation] CancellationToken cancel)
    {
        if (Now is not { } ai) { yield return new ChatFailed("No AI is in use. Turn one on under Features."); yield break; }
        await foreach (var e in ai.Send(question, cancel)) yield return e;
    }
}
