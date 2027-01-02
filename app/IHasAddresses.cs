namespace CampaignLoom;

/// <summary>A service of a module that answers requests at addresses of its own, besides the module's pages. Register it as this too.</summary>
public interface IHasAddresses
{
    void Map(WebApplication app);
}
