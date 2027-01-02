using CampaignLoom.Campaigns;

namespace CampaignLoom.Modules.Sessions;

/// <summary>Planning a session, running it at the table and debriefing it. They are one module, because each works on what the one before it left in the session's file.</summary>
public sealed class SessionsModule : Module
{
    public override string Id => "sessions";
    public override string Name => "Sessions";
    public override string About => "Plan a session, run it at the table, and debrief it afterwards. Only the debrief can confirm that something happened in play.";
    public override IReadOnlyDictionary<Place, Type> Adds { get; } = new Dictionary<Place, Type>
    {
        [Place.Opening] = typeof(NewestSession), [Place.Views] = typeof(Views), [Place.Now] = typeof(Now), [Place.FirstTopics] = typeof(SessionList),
    };
    public override void Register(IServiceCollection services, Installed app) => services.AddSingleton(_ => new Debriefing.DebriefLayout(app.Settings));
    public override bool StartAt(CampaignStore store, string slug, string point) => StartingPoints.StartAt(store, slug, point);
}
