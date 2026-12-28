using CampaignLoom.Campaigns;

namespace CampaignLoom.Modules.Brainstorming;

public static class StormUrls
{
    public static string New(Campaign c, IPage? from = null) => $"/b/{Uri.EscapeDataString(c.Slug)}/new{(from is null ? "" : $"?from={Uri.EscapeDataString(from.Key)}")}";
    public static string Organize(Campaign c, IPage from) => $"/organize/{Uri.EscapeDataString(c.Slug)}?from={Uri.EscapeDataString(from.Key)}";
}
