using CampaignLoom.Campaigns;

namespace CampaignLoom.Components;

/// <summary>
/// Saves for a screen that has no place of its own to say what went wrong. <see cref="Problems"/> shows it at the top of the page.
/// Each browser tab has its own.
/// </summary>
public sealed class Saver(CampaignStore store)
{
    public string? Problem { get; private set; }
    public event Action? Changed;

    /// <summary>False if it wasn't saved. Then nothing was, and the page starts again from the files.</summary>
    public bool Save(Campaign c, params IPage[] pages) => Try(() => store.Save(c, pages));

    public bool Try(Action save)
    {
        string? problem = null;
        try { save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { problem = $"Not saved: {e.Message}"; }
        Say(problem);
        // What the GM changed is still on the page, but not in the files. A newer version was already announced by the store.
        if (problem is not null) store.Announce();
        return problem is null;
    }

    public void Say(string? problem)
    {
        if (problem == Problem) return;
        Problem = problem;
        Changed?.Invoke();
    }
}
