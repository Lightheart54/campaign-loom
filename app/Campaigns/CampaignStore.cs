using System.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace GmStudio.Campaigns;

/// <summary>Reads and writes campaign folders: markdown files with YAML front matter.</summary>
public sealed class CampaignStore : IDisposable
{
    // Unknown keys are an error on purpose. Ignoring them would delete them on the next save.
    private static readonly IDeserializer Reader = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance).Build();

    private static readonly ISerializer Writer = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitDefaults | DefaultValuesHandling.OmitEmptyCollections)
        .Build();

    private readonly string root;
    private readonly object gate = new();
    private readonly FileSystemWatcher watcher;

    /// <summary>Raised when a campaign file changes on disk, whoever changed it.</summary>
    public event Action? Changed;

    public CampaignStore(string root)
    {
        this.root = Path.GetFullPath(root);
        Directory.CreateDirectory(this.root);
        watcher = new FileSystemWatcher(this.root, "*.md") { IncludeSubdirectories = true };
        watcher.Changed += OnChange;
        watcher.Created += OnChange;
        watcher.Deleted += OnChange;
        watcher.Renamed += OnChange;
        watcher.EnableRaisingEvents = true;
    }

    private void OnChange(object sender, FileSystemEventArgs e)
    {
        if (!e.FullPath.Contains(".studio")) Changed?.Invoke();
    }

    public IReadOnlyList<Campaign> List() =>
        Directory.GetDirectories(root).Select(Path.GetFileName).Order().Select(s => Load(s!)!).ToList();

    public Campaign? Load(string slug)
    {
        lock (gate)
        {
            // Matching against real folder names keeps a crafted URL from leaving the campaigns folder.
            var folder = Directory.GetDirectories(root)
                .FirstOrDefault(d => string.Equals(Path.GetFileName(d), slug, StringComparison.OrdinalIgnoreCase));
            if (folder is null) return null;

            slug = Path.GetFileName(folder);
            var campaign = new Campaign { Slug = slug, Name = ReadName(folder) ?? slug, Folder = folder };
            Read<CampaignThread>(campaign, "threads", (t, key, body) =>
            {
                if (!ThreadType.All.Contains(t.Type)) throw new InvalidDataException($"unknown thread type '{t.Type}'");
                foreach (var f in t.Facts)
                    if (!FactState.All.Contains(f.State))
                        throw new InvalidDataException($"fact {f.Id} has unknown state '{f.State}'");
                (t.Key, t.Body) = (key, body);
                campaign.Threads.Add(t);
            });
            Read<Session>(campaign, "sessions", (s, key, body) =>
            {
                foreach (var i in s.Items)
                    if (!Outcome.All.Contains(i.Outcome))
                        throw new InvalidDataException($"item {i.Id} has unknown outcome '{i.Outcome}'");
                foreach (var p in s.Picks)
                    if (!PickState.All.Contains(p.State))
                        throw new InvalidDataException($"pick {p.Thread} has unknown state '{p.State}'");
                foreach (var p in s.Concept?.Pieces ?? [])
                    if (!Decision.All.Contains(p.Decision))
                        throw new InvalidDataException($"concept piece {p.Id} has unknown decision '{p.Decision}'");
                (s.Key, s.Body) = (key, body);
                campaign.Sessions.Add(s);
            });
            return campaign;
        }
    }

    public void Save(Campaign c, CampaignThread t) => Write(c, t.Key, t, t.Body);
    public void Save(Campaign c, Session s) => Write(c, s.Key, s, s.Body);

    /// <summary>Saves something new. False if its file exists, even one that couldn't be read.</summary>
    public bool Create(Campaign c, Session s) => Create(c, s.Key, () => Save(c, s));
    public bool Create(Campaign c, CampaignThread t) => Create(c, t.Key, () => Save(c, t));

    private bool Create(Campaign c, string key, Action save)
    {
        lock (gate)
        {
            var path = PathFor(c, key);
            if (File.Exists(path)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            save();
            return true;
        }
    }

    /// <summary>Copies threads and sessions aside so a codify or an approval can be undone by hand.</summary>
    public string Backup(Campaign c)
    {
        lock (gate)
        {
            var target = Path.Combine(c.Folder, ".studio", "backups", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            foreach (var kind in new[] { "threads", "sessions" })
            {
                var from = Path.Combine(c.Folder, kind);
                if (!Directory.Exists(from)) continue;
                Directory.CreateDirectory(Path.Combine(target, kind));
                foreach (var file in Directory.GetFiles(from, "*.md"))
                    File.Copy(file, Path.Combine(target, kind, Path.GetFileName(file)));
            }
            return target;
        }
    }

    public static (string Yaml, string Body) Split(string text)
    {
        text = text.Replace("\r\n", "\n").TrimStart('\uFEFF');
        if (!text.StartsWith("---\n")) throw new InvalidDataException("no front matter");
        var end = text.IndexOf("\n---\n", 3, StringComparison.Ordinal);
        if (end < 0 && text.EndsWith("\n---")) end = text.Length - 4;
        if (end < 0) throw new InvalidDataException("front matter is not closed with ---");
        return (text[4..Math.Max(4, end + 1)], end + 5 <= text.Length ? text[(end + 5)..] : "");
    }

    private static void Read<T>(Campaign c, string kind, Action<T, string, string> add)
    {
        var folder = Path.Combine(c.Folder, kind);
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder, "*.md").Order())
        {
            var key = $"{kind}/{Path.GetFileNameWithoutExtension(file)}";
            try
            {
                var (yaml, body) = Split(File.ReadAllText(file));
                add(Reader.Deserialize<T>(yaml) ?? throw new InvalidDataException("empty front matter"), key, body);
            }
            catch (Exception e)
            {
                c.Errors.Add($"{key}.md: {e.InnerException?.Message ?? e.Message}");
            }
        }
    }

    private static string PathFor(Campaign c, string key) =>
        Path.Combine(c.Folder, key.Replace('/', Path.DirectorySeparatorChar) + ".md");

    private void Write(Campaign c, string key, object data, string body)
    {
        lock (gate)
        {
            var path = PathFor(c, key);
            var temp = path + ".tmp";
            File.WriteAllText(temp, $"---\n{Writer.Serialize(data).Replace("\r\n", "\n")}---\n{body}", new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
    }

    private static string? ReadName(string folder)
    {
        var file = Path.Combine(folder, "campaign.md");
        return File.Exists(file)
            ? File.ReadLines(file).FirstOrDefault(l => l.StartsWith("# "))?[2..].Trim()
            : null;
    }

    public void Dispose() => watcher.Dispose();
}
