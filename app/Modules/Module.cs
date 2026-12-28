namespace CampaignLoom.Modules;

/// <summary>Where on a screen a module can add something of its own.</summary>
public enum Place
{
    /// <summary>The bar at the top of every campaign page.</summary>
    TopBar,
    /// <summary>The left column, below the sessions.</summary>
    Topics,
    /// <summary>The column of what is connected to a page.</summary>
    Connected,
}

/// <summary>
/// A part of the app that the GM can turn on and off. All its code is in one folder under Modules, and everything in that folder's
/// namespace belongs to it, including its pages. The rest of the app doesn't know it: see "Modules" in DESIGN.md.
/// </summary>
public abstract class Module
{
    /// <summary>What features.json and the settings call it. It can't change once a version with it is out.</summary>
    public abstract string Id { get; }
    public abstract string Name { get; }
    /// <summary>One or two sentences for the GM.</summary>
    public abstract string About { get; }
    /// <summary>Still being tried out, so it is off until the GM turns it on.</summary>
    public virtual bool Trial => false;
    /// <summary>The components it adds to the app's own screens. Each gets the campaign, and the page that is open if there is one.</summary>
    public virtual IReadOnlyDictionary<Place, Type> Adds => new Dictionary<Place, Type>();

    public bool Owns(Type type) => type.Namespace is { } n && (n == GetType().Namespace || n.StartsWith(GetType().Namespace + "."));

    /// <summary>Every module there is, in the order the GM sees them.</summary>
    public static readonly IReadOnlyList<Module> All = [new Brainstorming.BrainstormingModule()];
}
