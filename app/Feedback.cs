using System.Reflection;
using System.Runtime.InteropServices;

namespace CampaignLoom;

public enum FeedbackKind { Bug, Idea }

/// <summary>
/// A bug or an idea, for the app's list on GitHub. The app sends nothing itself: it fills in GitHub's own page for a new issue,
/// and the GM sends that with their own account. So it holds only what the GM wrote, and for a bug the versions of the app and
/// the system. Nothing from a campaign may ever be added, because anyone can read that list.
/// </summary>
public sealed record Feedback(FeedbackKind Kind, string? Title, string? Text, string? Steps = null)
{
    // GitHub refuses an address of about 8,000 characters.
    private const int Longest = 7500;

    /// <summary>With "-preview.4" and the like. .NET adds the commit after a plus sign.</summary>
    private static string Version => typeof(Feedback).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    public static string About => $"Campaign Loom {Version}, {RuntimeInformation.OSDescription.Trim()}";

    public bool Ready => !string.IsNullOrWhiteSpace(Title) && !string.IsNullOrWhiteSpace(Text);

    public string Subject => $"{Kind}: {Title?.Trim()}";

    public string Body => string.Join("\n\n", new[]
    {
        Text?.Trim(),
        Kind == FeedbackKind.Bug && !string.IsNullOrWhiteSpace(Steps) ? $"**What I did before it happened**\n\n{Steps.Trim()}" : null,
        Kind == FeedbackKind.Bug ? About : null,
    }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>GitHub's page for a new issue, filled in. Null if there is too much text for an address.</summary>
    public string? Url(string list)
    {
        var url = $"{list}/new?title={Uri.EscapeDataString(Subject)}&body={Uri.EscapeDataString(Body)}";
        // Someone who isn't signed in goes past GitHub's sign-in first, which holds this address inside its own.
        return Uri.EscapeDataString(url).Length <= Longest ? url : null;
    }
}
