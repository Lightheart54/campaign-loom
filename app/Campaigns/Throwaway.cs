namespace CampaignLoom.Campaigns;

/// <summary>
/// A copy of one campaign in a temporary library of its own, for tests and for trying things out. The original is only
/// read. The copy has no Git history, so nothing in it can be synced.
/// </summary>
public sealed class Throwaway : IDisposable
{
    /// <summary>The temporary library, with the copy as its only campaign.</summary>
    public string Library { get; } = Directory.CreateTempSubdirectory("campaign-loom-copy-").FullName;
    public string Slug { get; }

    public Throwaway(string campaign)
    {
        var from = new DirectoryInfo(campaign);
        Slug = from.Name;
        try
        {
            if (!File.Exists(Path.Combine(from.FullName, "campaign.md")))
                throw new DirectoryNotFoundException($"There is no campaign to copy in {from.FullName}. See \"Trying things out\" in DESIGN.md.");
            Copy(from, Path.Combine(Library, Slug));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Moves the newest session to a point where there is something to try: "planning", "table" or "debrief". Returns false for anything else.
    /// </summary>
    public static bool StartAt(CampaignStore store, string slug, string point)
    {
        if (point is not ("planning" or "table" or "debrief") || store.Load(slug) is not { } c || c.Sessions.MaxBy(s => s.Number) is not { } s) return false;
        if (point == "planning")
        {
            (s.Step, s.Concept) = ("interview", null);
            if (s.Direction is not null) s.Direction.Confirmed = false;
            foreach (var picks in new System.Collections.IList[] { s.Picks, s.Scenes, s.SuggestedScenes }) picks.Clear();
        }
        else
        {
            foreach (var beat in s.Scenes.Take(2).SelectMany(x => x.Beats.Take(2)).Where(b => !b.Happened).ToList()) Table.Mark(s, beat);
            Table.Note(s, "Something nobody had planned.");
            if (s.Scenes.FirstOrDefault()?.Secrets.FirstOrDefault() is { } id && c.Entries.FirstOrDefault(e => e.Id == id) is { } secret)
                Table.Note(s, secret.Text, NoteKind.Revealed, secret);
            s.Step = "run";
            if (point == "debrief") Table.StartDebrief(c, s);
        }
        store.Save(c, s);
        return true;
    }

    private static void Copy(DirectoryInfo from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in from.EnumerateFiles().Where(f => f.Name != ".git")) file.CopyTo(Path.Combine(to, file.Name)).IsReadOnly = false;
        foreach (var folder in from.EnumerateDirectories().Where(d => d.Name is not (".git" or ".studio"))) Copy(folder, Path.Combine(to, folder.Name));
    }

    public void Dispose()
    {
        // A file that is still open is left for Windows to clear out with the other temporary files.
        try { Directory.Delete(Library, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
