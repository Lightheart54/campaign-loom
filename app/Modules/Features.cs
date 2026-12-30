using System.Text.Json;

namespace CampaignLoom.Modules;

/// <summary>
/// Which modules are on. The GM's choices are for every campaign on this PC, in features.json with the app's own settings. Turning a
/// module off only hides it: its files stay in the campaign, and are read and synced as before.
/// </summary>
public sealed class Features
{
    private readonly string file;
    private readonly IConfiguration config;
    private readonly Dictionary<string, bool> usual;
    /// <summary>Only what differs from the usual. An id this version doesn't know is kept, because a newer one may have written it.</summary>
    private Dictionary<string, bool> chosen = [];

    public Features(string folder, IConfiguration config, IReadOnlyList<Module>? modules = null)
    {
        (file, this.config, Modules) = (Path.Combine(Path.GetFullPath(folder), "features.json"), config, modules ?? Module.All);
        usual = Modules.ToDictionary(m => m.Id, m => m.Usual(folder));
        try { if (File.Exists(file)) chosen = JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(file)) ?? []; }
        // Everything is then as usual, and the file is only replaced when the GM chooses something.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
    }

    public IReadOnlyList<Module> Modules { get; }

    public event Action? Changed;

    public bool On(Module m) => Told(m) ?? (chosen.TryGetValue(m.Id, out var on) ? on : usual[m.Id]);
    public bool On<T>() where T : Module => Modules.OfType<T>().Any(On);

    /// <summary>
    /// True if the settings or the command line decide it, so the GM can't. "Features:id" is about one module. "OnlyFeatures" names every
    /// module to have on, and "none" is a name that no module has.
    /// </summary>
    public bool Fixed(Module m) => Told(m) is not null;
    private bool? Told(Module m) => bool.TryParse(config[$"Features:{m.Id}"], out var on) ? on
        : config["OnlyFeatures"] is { Length: > 0 } only ? only.Split(',', StringSplitOptions.TrimEntries).Contains(m.Id) : null;

    /// <summary>The module this page or component belongs to. Null for the app's own.</summary>
    public Module? Owner(Type type) => Modules.FirstOrDefault(m => m.Owns(type));

    /// <summary>The first of these that is the app's own, or belongs to a module that is on.</summary>
    public T? Using<T>(IEnumerable<T> parts) where T : class => parts.FirstOrDefault(p => Owner(p.GetType()) is not { } m || On(m));

    public void Use(Module m, bool on)
    {
        var next = new Dictionary<string, bool>(chosen);
        if (on == usual[m.Id]) next.Remove(m.Id); else next[m.Id] = on;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, overwrite: true);
        chosen = next;
        Changed?.Invoke();
    }
}
