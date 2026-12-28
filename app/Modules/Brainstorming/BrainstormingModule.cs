namespace CampaignLoom.Modules.Brainstorming;

/// <summary>Writing down whatever comes up, and putting it in its place afterwards.</summary>
public sealed class BrainstormingModule : Module
{
    public override string Id => "brainstorming";
    public override string Name => "Brainstorming";
    public override string About => "Write down whatever comes up, alone or with Claude, and use Organize to put it on the right pages afterwards.";
    public override IReadOnlyDictionary<Place, Type> Adds { get; } = new Dictionary<Place, Type>
    {
        [Place.TopBar] = typeof(NewButton), [Place.Topics] = typeof(StormList), [Place.Connected] = typeof(StartedHere),
        [Place.EntryMenu] = typeof(OrganizeItem), [Place.Chat] = typeof(KeepChat),
    };
}
