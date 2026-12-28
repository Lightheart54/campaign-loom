using System.Text;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace CampaignLoom.Campaigns;

/// <summary>Reads and writes campaign folders: markdown files with YAML front matter.</summary>
public sealed class CampaignStore : IDisposable
{
    /// <summary>
    /// The version of the file format this app reads and writes. A campaign says which one it has in campaign.md. Raise it only when an
    /// older app would misread or damage the files, and add the step that updates older campaigns to <see cref="Updates"/>: see "The format number" in DESIGN.md.
    /// </summary>
    public const int Format = 3;

    /// <summary>The folders that hold the markdown files of a campaign.</summary>
    public static readonly string[] Kinds = ["threads", "sessions", "brainstorms", "entries"];

    /// <summary>What to tell the GM about a campaign that is in a format this app doesn't know.</summary>
    public const string Newer = "It was saved by a newer version of Campaign Loom. Update Campaign Loom on this PC to open it.";

    // Unknown keys at the top of a file are kept as extra fields. Any deeper, such as inside a debrief item, they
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
        Folders().Select(Path.GetFileName).Order().Select(s => Load(s!)!).ToList();

    /// <summary>A name that starts with a dot is a new campaign that isn't finished, or something that isn't a campaign.</summary>
    private IEnumerable<string> Folders() => Directory.GetDirectories(root).Where(d => !Path.GetFileName(d).StartsWith('.'));

    public Campaign? Load(string slug)
    {
        lock (gate)
        {
            // Matching against real folder names keeps a crafted URL from leaving the campaigns folder.
            var folder = Folders()
                .FirstOrDefault(d => string.Equals(Path.GetFileName(d), slug, StringComparison.OrdinalIgnoreCase));
            if (folder is null) return null;

            slug = Path.GetFileName(folder);
            var (name, format, problem) = ReadHead(folder);
            // Reading only the parts this app knows would show the GM a campaign with holes in it.
            var closed = format > Format ? Newer : problem is null ? Update(folder, format) : null;
            var campaign = new Campaign { Slug = slug, Name = name ?? slug, Folder = folder, Closed = closed };
            if (closed is not null) return campaign;
            if (problem is not null) campaign.Errors.Add($"campaign.md: {problem}");
            Read<CampaignThread>(campaign, "threads", (t, key, body) =>
            {
                if (!ThreadType.All.Contains(t.Type)) throw new InvalidDataException($"unknown thread type '{t.Type}'");
                // Taking these for a field of the GM's own would hide canon.
                if (t.Extra.Any(e => e.Name == "facts"))
                    throw new InvalidDataException("its facts are in the old format, and need to be moved to entries/");
                (t.Key, t.Body) = (key, body);
                campaign.Threads.Add(t);
            });
            Read<Session>(campaign, "sessions", (s, key, body) =>
            {
                foreach (var i in s.Items)
                    if (!Outcome.All.Contains(i.Outcome))
                        throw new InvalidDataException($"item {i.Id} has unknown outcome '{i.Outcome}'");
                foreach (var n in s.Log)
                    if (!NoteKind.All.Contains(n.Kind)) throw new InvalidDataException($"a table note has unknown kind '{n.Kind}'");
                foreach (var p in s.Picks)
                    if (!PickState.All.Contains(p.State))
                        throw new InvalidDataException($"pick {p.Thread} has unknown state '{p.State}'");
                foreach (var p in s.Concept?.Pieces ?? [])
                    if (!Decision.All.Contains(p.Decision))
                        throw new InvalidDataException($"concept piece {p.Id} has unknown decision '{p.Decision}'");
                (s.Key, s.Body) = (key, body);
                campaign.Sessions.Add(s);
            });
            Read<Brainstorm>(campaign, "brainstorms", (b, key, body) =>
            {
                if (b.Type != "brainstorm") throw new InvalidDataException($"unknown brainstorm type '{b.Type}'");
                (b.Key, b.Body) = (key, body);
                campaign.Brainstorms.Add(b);
            });
            ReadTopics(campaign);
            var entries = new List<Entry>();
            Read<Entry>(campaign, "entries", (e, key, body) =>
            {
                if (e.Type != "entry") throw new InvalidDataException($"unknown entry type '{e.Type}'");
                if (e.State is not null && !FactState.All.Contains(e.State)) throw new InvalidDataException($"unknown state '{e.State}'");
                if (e.Kind is not null && !EntryKind.All.Contains(e.Kind)) throw new InvalidDataException($"unknown kind '{e.Kind}'");
                (e.Id, e.Text) = (key, body.Trim());
                e.Saved = Contents(e);
                entries.Add(e);
            });
            foreach (var e in entries)
            {
                if (Place(campaign, e, entries) is { } wrong) campaign.Errors.Add($"{e.Id}.md: {wrong}");
            }
            return campaign;
        }
    }

    /// <summary>Puts an entry on its home. Returns what stops that, or null.</summary>
    private static string? Place(Campaign c, Entry e, List<Entry> all)
    {
        var first = e.On.FirstOrDefault();
        if (first is null && e.Kind is not null) { c.Unplaced.Entries.Add(e); return null; }
        var home = c.Pages.FirstOrDefault(p => p.Key == first);
        // A PC with an older version can still send an entry for a page that has become an entry here. It goes where that one is.
        if (home is null && first is not null && all.FirstOrDefault(x => x.Was == first && x != e) is { } moved && c.Threads.FirstOrDefault(t => t.Key == moved.On.FirstOrDefault()) is { } now)
        {
            e.On = [.. e.On.Skip(1).Prepend(now.Key).Distinct()];
            home = now;
        }
        if (home is null) return $"its page '{first}' wasn't found";
        if (EntryPages.OnlyWords(home) && e.State is not null and not FactState.Retired) return $"an idea, prep or canon has to be on a thread, not on a {Links.Label(home).ToLowerInvariant()}";
        home.Entries.Add(e);
        return null;
    }

    /// <summary>
    /// Saves a page, and its entries that have changed. The notes are left as they are in the
    /// file, because only <see cref="SaveNotes"/> writes them.
    /// </summary>
    public void Save(Campaign c, IPage page)
    {
        lock (gate)
        {
            Check(c);
            // An entry with a name can be linked to and renamed like a page, but it is saved with the page it is on.
            if (page is Entry entry) page = EntryPages.Home(c, entry) ?? throw new IOException($"{entry.Id} isn't in this campaign anymore.");
            foreach (var e in page.Entries) SaveEntry(c, page, e);
            if (page is Unplaced) return;
            Directory.CreateDirectory(Path.GetDirectoryName(PathFor(c, page.Key))!);
            // The notes may have been saved since this page was loaded, so the file has the latest.
            var path = PathFor(c, page.Key);
            var body = File.Exists(path) ? Split(File.ReadAllText(path)).Body : page.Body;
            Write(path, FrontMatter(page) + $"---\n{body}");
        }
    }

    private static void SaveEntry(Campaign c, IPage home, Entry e)
    {
        if (e.On.Count == 0 && home is not Unplaced) e.On.Add(home.Key);
        var contents = Contents(e);
        if (contents == e.Saved) return;
        var path = PathFor(c, e.Id);
        if (e.Saved is null && File.Exists(path)) throw new IOException($"{e.Id}.md already exists, so it was left alone.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Write(path, contents);
        e.Saved = contents;
    }

    private static string FrontMatter(ICampaignFile file) =>
        "---\n" + Writer.Serialize(file).Replace("\r\n", "\n") + string.Concat(file.Extra.Select(e => e.Raw));

    private static string Contents(Entry e) => $"{FrontMatter(e)}---\n{e.Text.Trim()}\n";

    /// <summary>
    /// Saves a page's notes and leaves the rest of its file as it is. If the notes in the file are not the
    /// ones the GM started from, nothing is written and the file's version is returned.
    /// </summary>
    public string? SaveNotes(Campaign c, IPage page, string text, string basedOn)
    {
        lock (gate)
        {
            Check(c);
            text = text.Replace("\r\n", "\n");
            var path = PathFor(c, page.Key);
            var (yaml, body) = Split(File.ReadAllText(path));
            if (body != text)
            {
                if (body != basedOn) return body;
                Write(path, $"---\n{yaml}---\n{text}");
            }
            page.Body = text;
            return null;
        }
    }

    /// <summary>True if a field with this name can be added without clashing with one the app uses.</summary>
    public static bool CanAddField(IPage page, string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && !name.Trim().Equals("facts", StringComparison.OrdinalIgnoreCase)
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
            Check(c);
            var path = PathFor(c, page.Key);
            if (File.Exists(path)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Save(c, page);
            return true;
        }
    }

    private class TopicsFile { public List<Folder> Folders { get; set; } = []; }

    private static void ReadTopics(Campaign c)
    {
        var path = PathFor(c, "topics");
        if (!File.Exists(path)) return;
        try { c.Topics = Reader.Deserialize<TopicsFile>(Split(File.ReadAllText(path)).Yaml)?.Folders ?? []; }
        catch (Exception e) { c.Errors.Add($"topics.md: {e.InnerException?.Message ?? e.Message}"); }
    }

    /// <summary>Saves the folders of the left column. False if their file couldn't be read, because saving would lose it.</summary>
    public bool SaveTopics(Campaign c)
    {
        lock (gate)
        {
            Check(c);
            if (c.Errors.Any(e => e.StartsWith("topics.md:"))) return false;
            var yaml = Writer.Serialize(new TopicsFile { Folders = c.Topics }).Replace("\r\n", "\n");
            Write(PathFor(c, "topics"), $"---\n{yaml}---\n");
        }
        // Not left to the file watcher, so the column never lags behind the hand that moved something.
        Changed?.Invoke();
        return true;
    }

    /// <summary>Tells every open page that a whole campaign came or went. The file watcher doesn't notice a folder that is moved.</summary>
    public void Announce() => Changed?.Invoke();

    /// <summary>Runs something while nothing else in the app writes to the files.</summary>
    public T Locked<T>(Func<T> work)
    {
        lock (gate) return work();
    }

    /// <summary>True if a file's front matter can be read. Text that was put together by a merge might not be.</summary>
    public static bool IsReadable(string text)
    {
        try { return Parse(Split(text).Yaml) is not null; }
        catch (Exception e) when (e is InvalidDataException or YamlDotNet.Core.YamlException) { return false; }
    }

    /// <summary>Copies every page and entry aside so a codify or an approval can be undone by hand.</summary>
    public string Backup(Campaign c)
    {
        lock (gate)
        {
            var target = Path.Combine(c.Folder, ".studio", "backups", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            foreach (var kind in Kinds)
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

    /// <summary>Every field in some front matter, each with its own lines.</summary>
    internal static List<ExtraField> Fields(string yaml) => TakeExtra(yaml, typeof(object)).Extra;

    /// <summary>The words in a field: one, or a list of them.</summary>
    internal static List<string> Values(ExtraField field) => Parse(field.Raw)?.Children.Select(p => p.Value).FirstOrDefault() switch
    {
        YamlSequenceNode list => list.Children.OfType<YamlScalarNode>().Select(n => n.Value?.Trim() ?? "").Where(v => v.Length > 0).ToList(),
        YamlScalarNode { Value.Length: > 0 } one => [one.Value.Trim()],
        _ => [],
    };

    /// <summary>Every "thread" in some YAML, however deep.</summary>
    internal static List<string> Threads(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        return stream.Documents.SelectMany(d => d.AllNodes).OfType<YamlMappingNode>()
            .SelectMany(m => m.Children).Where(p => p.Key is YamlScalarNode { Value: "thread" }).Select(p => (p.Value as YamlScalarNode)?.Value).OfType<string>().Distinct().ToList();
    }

    internal static HashSet<string> Known(Type type) =>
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

    private static void Read<T>(Campaign c, string kind, Action<T, string, string> add) where T : class, ICampaignFile, new()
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
                if (page is IPage p and not Entry { Kind: null } && string.IsNullOrWhiteSpace(p.Title)) p.Title = Path.GetFileNameWithoutExtension(file);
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

    internal static void Write(string path, string contents)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, contents, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Stops an old page from writing to a campaign that has changed to a newer format since it was opened.</summary>
    private static void Check(Campaign c)
    {
        if (ReadHead(c.Folder).Format > Format) throw new IOException($"Nothing was saved in {c.Name}. {Newer}");
    }

    /// <summary>What went wrong with an update. It is tried again when the app is restarted, and not each time a page is drawn.</summary>
    private readonly Dictionary<string, string> stuck = [];

    /// <summary>Brings an older campaign up to date. Returns why it can't be opened, or null if it can.</summary>
    private string? Update(string folder, int format)
    {
        if (format == Format) return null;
        if (stuck.TryGetValue(folder, out var before)) return before;
        return Updates.Run(folder, format, Updates.Steps) is { } problem
            ? stuck[folder] = $"It couldn't be updated for this version of Campaign Loom. {problem} Restart Campaign Loom to try again." : null;
    }

    private static (string? Name, int Format, string? Problem) ReadHead(string folder)
    {
        var file = Path.Combine(folder, "campaign.md");
        return File.Exists(file) ? Head(File.ReadAllText(file)) : (null, Format, null);
    }

    /// <summary>
    /// The name and format in the text of a campaign.md. Without a number the format is 0, because campaigns had none at first.
    /// </summary>
    public static (string? Name, int Format, string? Problem) Head(string text)
    {
        var (body, format, problem) = (text, 0, (string?)null);
        if (text.TrimStart('\uFEFF').StartsWith("---"))
            try
            {
                (var yaml, body) = Split(text);
                if (Parse(yaml)?.Children.FirstOrDefault(p => p.Key is YamlScalarNode { Value: "format" }).Value is { } value
                    && !(int.TryParse((value as YamlScalarNode)?.Value, out format) && format > 0))
                    (format, problem) = (0, "its format has to be a whole number, such as 1");
            }
            catch (Exception e) when (e is InvalidDataException or YamlDotNet.Core.YamlException) { problem = e.Message; }
        return (body.Split('\n').FirstOrDefault(l => l.StartsWith("# "))?[2..].Trim(), format, problem);
    }

    public void Dispose() => watcher.Dispose();
}
