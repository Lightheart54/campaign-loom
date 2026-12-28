using CampaignLoom.Campaigns;
using CampaignLoom.Components;

namespace CampaignLoom.Modules.Sessions;

public static class SessionUrls
{
    public static string StepUrl(this Session s, Campaign c, string step) => $"{s.Url(c)}/{step}";
    /// <summary>The step it is on.</summary>
    public static string NowUrl(this Session s, Campaign c) => s.StepUrl(c, StepFor(s));

    /// <summary>The step a session is on. One that was only imported to be debriefed has no planning steps.</summary>
    public static string StepFor(Session s) => s.Step switch
    {
        "interview" or "threads" or "concept" or "prep" => s.Step, "run" => "prep", _ => "debrief",
    };
}
