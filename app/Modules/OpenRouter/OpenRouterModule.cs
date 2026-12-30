using CampaignLoom.Chat;
using Microsoft.AspNetCore.DataProtection;

namespace CampaignLoom.Modules.OpenRouter;

/// <summary>Lets the GM use models from many companies instead of Claude Code, with their own OpenRouter account.</summary>
public sealed class OpenRouterModule : Module
{
    public override string Id => "openrouter";
    public override string Name => "OpenRouter";
    public override string About => "Use AI models from Anthropic, OpenAI, Google and others with your own OpenRouter account. You pay OpenRouter for what you use. Once it is on, set it up from the first page.";
    public override bool Trial => true;
    public override string Settings => OpenRouterPage.Address;
    public override IReadOnlyDictionary<Place, Type> Adds { get; } = new Dictionary<Place, Type> { [Place.Start] = typeof(StartLine) };

    public override void Register(IServiceCollection services, Installed app)
    {
        services.AddSingleton(s => new OpenRouterAccount(OpenRouterAccount.Direct(), s.GetRequiredService<IDataProtectionProvider>(), app.Settings));
        services.AddSingleton<OpenRouterAnswers>();
        services.AddSingleton<IAi>(s => s.GetRequiredService<OpenRouterAnswers>());
    }
}
