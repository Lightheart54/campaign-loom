using CampaignLoom.Modules;

namespace CampaignLoom.Chat;

/// <summary>An AI that a module adds. While the GM has chosen it, it answers instead of Claude.</summary>
public interface IOtherAi : IChatProvider
{
    bool Chosen { get; }
    /// <summary>What the screens call it. Short, and it can be the start of a sentence.</summary>
    string Name { get; }
    /// <summary>The address of the page with its settings.</summary>
    string Settings { get; }
}

/// <summary>
/// The AI that the GM uses: one from a module that is on, if they chose it, and otherwise Claude. It can change while the app runs.
/// </summary>
public sealed class ChosenAi(ClaudeSetup setup, ClaudeCode claude, Features features, IEnumerable<IOtherAi> others) : IChatProvider
{
    private IOtherAi? Other => features.Using(others.Where(o => o.Chosen));

    /// <summary>True if the app shows what uses an AI.</summary>
    public bool On => Other is not null || setup.On;

    /// <summary>What the screens call the one that answers now. What it wrote earlier can be from another: see <see cref="Campaigns.Entry.Writer"/>.</summary>
    public string Name => Other?.Name ?? ClaudeCode.Name;

    /// <summary>Where the GM can put a problem with it right.</summary>
    public string Settings => Other?.Settings ?? "/claude";

    public IAsyncEnumerable<ChatEvent> Send(ChatQuestion question, CancellationToken cancel) => (Other ?? (IChatProvider)claude).Send(question, cancel);
}
