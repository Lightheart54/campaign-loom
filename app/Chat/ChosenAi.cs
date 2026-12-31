using System.Runtime.CompilerServices;
using System.Text.Json;
using CampaignLoom.Modules;

namespace CampaignLoom.Chat;

/// <summary>A model the GM can choose in a chat. Note is what helps to choose, such as its price.</summary>
public sealed record AiModel(string Id, string Name, string? Note = null)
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

/// <summary>The models an AI could also use, or why they can't be listed.</summary>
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
    /// <summary>One or two sentences on where what the GM asks goes, and who can read it.</summary>
    string Goes { get; }
    /// <summary>The address of the page with its settings.</summary>
    string Settings { get; }
    /// <summary>The id of the model it answers with.</summary>
    string? Model { get; }
    /// <summary>The models the GM picked on that page. The chat offers these, so it has to know them without asking anyone.</summary>
    IReadOnlyList<AiModel> Mine { get; }
    /// <summary>What the GM can find by searching in a chat, besides those. Null if that is nothing.</summary>
    string? Findable => null;
    /// <summary>Those others. It can take a while, so it is only asked when the GM searches.</summary>
    Task<AiOffer> Find(CancellationToken cancel) => Task.FromResult(new AiOffer([]));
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
    private sealed record Saved(string? Answers, bool Off = false);

    private readonly Features features;
    private readonly IEnumerable<IAi> all;
    private readonly string? file;
    private Saved saved = new(null);

    /// <summary>Without a folder, the choice is forgotten when the app stops.</summary>
    public ChosenAi(Features features, IEnumerable<IAi> all, string? folder = null)
    {
        (this.features, this.all) = (features, all);
        if (folder is null) return;
        file = Path.Combine(Path.GetFullPath(folder), "ai.json");
        try { if (File.Exists(file)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? saved; }
        // The file is only replaced when the GM chooses something.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The GM chose another AI or model, or turned AI on or off.</summary>
    public event Action? Changed;

    private IEnumerable<IAi> Here => all.Where(a => features.Owner(a.GetType()) is not { } m || features.On(m));

    /// <summary>
    /// The one the GM chose stays the one, even if it can't answer now. It then says why, and no other one gets their words instead.
    /// </summary>
    private IAi? Now => (saved.Answers is null ? null : Here.FirstOrDefault(a => a.Id == saved.Answers)) ?? Here.FirstOrDefault(a => a.Chosen);

    /// <summary>True if the app shows what uses an AI.</summary>
    public bool On => !Off && Now is not null;
    /// <summary>The GM turned all of it off with one switch. What they set up stays as it is.</summary>
    public bool Off => saved.Off;
    /// <summary>True if there is one to turn on or off.</summary>
    public bool Any => Now is not null;
    /// <summary>True if the one that answers now can be asked something.</summary>
    public bool Ready => Now is { Chosen: true };
    public string? Goes => Now?.Goes;

    /// <summary>What the screens call the one that answers now. What it wrote earlier can be from another: see <see cref="Campaigns.Entry.Writer"/>.</summary>
    public string Name => Now?.Name ?? "AI";
    public string Label => Now?.Label ?? "AI";
    public string? Source => Now?.Source;

    /// <summary>Where the GM can put a problem with it right.</summary>
    public string Settings => Now?.Settings ?? "/ai";

    /// <summary>The id of the one that answers now.</summary>
    public string? Id => Now?.Id;

    /// <summary>The AI that this module adds, if it adds one.</summary>
    public IAi? Of(Module m) => all.FirstOrDefault(a => features.Owner(a.GetType()) == m);

    /// <summary>What the GM can choose from.</summary>
    public IReadOnlyList<IAi> Offered => Here.Where(a => a.Offered).ToList();

    /// <summary>Lets this one answer from now on, with the model it had, or with another of its models.</summary>
    public void Choose(string id, string? model = null)
    {
        if (model is not null) all.First(a => a.Id == id).Use(model);
        Save(saved with { Answers = id });
    }

    /// <summary>Turns everything that uses an AI on or off.</summary>
    public void Turn(bool on) => Save(saved with { Off = !on });

    /// <summary>After the GM changed which models one of them has. If nothing could answer yet, it does from now on.</summary>
    public void Picked(IAi ai)
    {
        if (ai.Chosen && !Ready) Choose(ai.Id);
        else Changed?.Invoke();
    }

    private void Save(Saved next)
    {
        if (file is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(next));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        saved = next;
        Changed?.Invoke();
    }

    public async IAsyncEnumerable<ChatEvent> Send(ChatQuestion question, [EnumeratorCancellation] CancellationToken cancel)
    {
        if (Off) { yield return new ChatFailed("AI is turned off."); yield break; }
        if (Now is not { } ai) { yield return new ChatFailed("No AI is in use. Set one up first."); yield break; }
        await foreach (var e in ai.Send(question, cancel)) yield return e;
    }
}
