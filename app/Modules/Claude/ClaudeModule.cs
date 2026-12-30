using CampaignLoom.Chat;

namespace CampaignLoom.Modules.Claude;

/// <summary>Lets Claude answer, through the Claude Code on this PC and the GM's own account.</summary>
public sealed class ClaudeModule : Module
{
    public override string Id => "claude";
    public override string Name => "Claude";
    public override string About => "Use Claude, an AI made by Anthropic, with your own Claude account. Once it is on, set it up from the first page.";
    public override string Settings => ClaudePage.Address;
    public override bool Usual(string settings) => !ClaudeSetup.WasOff(settings);
    public override IReadOnlyDictionary<Place, Type> Adds { get; } = new Dictionary<Place, Type> { [Place.Start] = typeof(StartLine) };

    public override void Register(IServiceCollection services, Installed app)
    {
        services.AddSingleton(new ClaudeSetup(app.Settings, app.Config));
        services.AddSingleton<ClaudeCode>();
        services.AddSingleton<IAi>(s => s.GetRequiredService<ClaudeCode>());
    }
}
