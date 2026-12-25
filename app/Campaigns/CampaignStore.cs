using System.Text;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace GmStudio.Campaigns;

/// <summary>Reads and writes campaign folders: markdown files with YAML front matter.</summary>
public sealed class CampaignStore : IDisposable
{
    // Unknown keys at the top of a file are kept as extra fields. Any deeper, such as inside a fact, they
    // are an error on purpose: ignoring them would delete them on the next save.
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

    /// <summary>Saves everything except the notes, which are only written by <see cref="SaveNotes"/>.</summary>
    public void Save(Campaign c, IPage page)
    {
        lock (gate)
        {
            // The notes may have been saved since this page was loaded, so the file has the latest.
            var path = PathFor(c, page.Key);
            var body = File.Exists(path) ? Split(File.ReadAllText(path)).Body : page.Body;
            Write(path, Writer.Serialize(page).Replace("\r\n", "\n") + string.Concat(page.Extra.Select(e => e.Raw)), body);
        }
    }

    /// <summary>
    /// Saves a page's notes and leaves the rest of its file as it is. If the notes in the file are not the
    /// ones the GM started from, nothing is written and the file's version is returned.
    /// </summary>
    public string? SaveNotes(Campaign c, IPage page, string text, string basedOn)
    {
        lock (gate)
        {
            text = text.Replace("\r\n", "\n");
            var path = PathFor(c, page.Key);
            var (yaml, body) = Split(File.ReadAllText(path));
            if (body != text)
            {
                if (body != basedOn) return body;
                Write(path, yaml, text);
            }
            page.Body = text;
            return null;
        }
    }

    /// <summary>True if a field with this name can be added without clashing with one the app uses.</summary>
    public static bool CanAddField(IPage page, string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && !Known(page.GetType()).Contains(name.Trim(), StringComparer.OrdinalIgnoreCase)
        && !page.Extra.Any(e => e.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static ExtraField Field(string name, string value) => new()
    {
        Name = name.Trim(), Value = value,
        Raw = Writer.Serialize(new Dictionary<string, string> { [name.Trim()] = value }).Replace("\r\n", "\n"),
    };

    /// <summary>Saves something new. False if its file exists, even one that couldn't be read.</summary>
    public bool Create(Campaign c, IPage page)
    {
        lock (gate)
        {
            var path = PathFor(c, page.Key);
            if (File.Exists(path)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Save(c, page);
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

    private static HashSet<string> Known(Type type) =>
        type.GetProperties().Where(p => p.CanWrite && !p.IsDefined(typeof(YamlIgnoreAttribute), true))
            .Select(p => UnderscoredNamingConvention.Instance.Apply(p.Name)).ToHashSet();

    /// <summary>Takes the fields the app doesn't know out of the front matter, word for word.</summary>
    private static (string Yaml, List<ExtraField> Extra) TakeExtra(string yaml, Type type)
    {
        var root = Parse(yaml);
        if (root is null) return (yaml, []);
        var known = Known(type);
        var fields = root.Children.Select(p => (Name: (p.Key as YamlScalarNode)?.Value ?? "", p.Value, Line: (int)p.Key.Start.Line - 1)).ToList();
        if (fields.All(f => known.Contains(f.Name))) return (yaml, []);

        var lines = yaml.TrimEnd('\n').Split('\n');
        var (rest, extra) = (string.Concat(lines.Take(fields[0].Line).Select(l => l + "\n")), new List<ExtraField>());
        for (var n = 0; n < fields.Count; n++)
        {
            var end = n + 1 < fields.Count ? fields[n + 1].Line : lines.Length;
            if (end <= fields[n].Line) throw new InvalidDataException("put each field on a line of its own");
            var raw = string.Concat(lines[fields[n].Line..end].Select(l => l + "\n"));
            if (known.Contains(fields[n].Name)) { rest += raw; continue; }
            // Fails here, rather than on a later save, if the field leans on something elsewhere in the file.
            Parse(raw);
            extra.Add(new() { Name = fields[n].Name, Raw = raw, Value = (fields[n].Value as YamlScalarNode)?.Value });
        }
        return (rest, extra);
    }

    private static YamlMappingNode? Parse(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        return stream.Documents.FirstOrDefault()?.RootNode as YamlMappingNode;
    }

    private static void Read<T>(Campaign c, string kind, Action<T, string, string> add) where T : class, IPage, new()
    {
        var folder = Path.Combine(c.Folder, kind);
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder, "*.md").Order())
        {
            var key = $"{kind}/{Path.GetFileNameWithoutExtension(file)}";
            try
            {
                var (yaml, body) = Split(File.ReadAllText(file));
                (yaml, var extra) = TakeExtra(yaml, typeof(T));
                var page = Reader.Deserialize<T>(yaml) ?? (extra.Count > 0 ? new T() : throw new InvalidDataException("empty front matter"));
                page.Extra = extra;
                if (string.IsNullOrWhiteSpace(page.Title)) page.Title = Path.GetFileNameWithoutExtension(file);
                add(page, key, body);
            }
            catch (Exception e)
            {
                c.Errors.Add($"{key}.md: {e.InnerException?.Message ?? e.Message}");
            }
        }
    }

    private static string PathFor(Campaign c, string key) =>
        Path.Combine(c.Folder, key.Replace('/', Path.DirectorySeparatorChar) + ".md");

    private static void Write(string path, string yaml, string body)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, $"---\n{yaml}---\n{body}", new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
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
