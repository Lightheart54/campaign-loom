using CampaignLoom.Chat;

namespace CampaignLoom.Modules.LocalAi;

/// <summary>Lets a model on the GM's own PC answer instead of Claude, through Ollama or LM Studio. Nothing leaves the PC.</summary>
public sealed class LocalAiModule : Module
{
    public override string Id => "local-ai";
    public override string Name => "Local AI";
    public override string About => "Use an AI model on this PC, through Ollama or LM Studio.";
    public override bool Trial => true;
    public override string Settings => LocalAiPage.Address;

    public override void Register(IServiceCollection services, Installed app)
    {
        services.AddSingleton(new LocalAiSetup(app.Settings));
        services.AddSingleton(s => new LocalAnswers(s.GetRequiredService<LocalAiSetup>(), LocalAnswers.Direct()));
        services.AddSingleton<IAi>(s => s.GetRequiredService<LocalAnswers>());
    }
}
