using CampaignLoom.Campaigns;

namespace CampaignLoom.Components;

/// <summary>Files that changed, with what the GM is told about them.</summary>
public sealed record ChangeList(string Title, string Hint, SyncPart Part, List<SyncChange> Items)
{
    public static ChangeList Unsaved(SyncState s) => new("Not saved yet", "Open one to see what changed, or to undo it.", SyncPart.Unsaved, s.Unsaved);
}
