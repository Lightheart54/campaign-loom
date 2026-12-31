namespace CampaignLoom.Modules.Players;

/// <summary>Giving handouts to the players' phones, and getting their notes back. See "Players" in DESIGN.md.</summary>
public sealed class PlayersModule : Module
{
    public override string Id => "players";
    public override string Name => "Players";
    public override string About => "Give handouts to your players' phones and get their notes back, with or without internet, and read photos of notes on paper. Players see only what you hand them.";
    public override bool Trial => true;
    public override IReadOnlyDictionary<Place, Type> Adds { get; } = new Dictionary<Place, Type> { [Place.TopBar] = typeof(PlayersLink), [Place.EntryTop] = typeof(ShowLink), [Place.PictureMenu] = typeof(ReadItem) };
    public override void Register(IServiceCollection services, Installed app) =>
        services.AddSingleton(s => new TableServer(s.GetRequiredService<Campaigns.CampaignStore>(), app.Config.GetValue("PlayersPort", 5213), s.GetRequiredService<Features>()));

    public static string Url(Campaigns.Campaign c) => $"/c/{Uri.EscapeDataString(c.Slug)}/players";
}
