namespace FractalStories.Campaigns;

/// <summary>
/// A copy of one campaign in a temporary library of its own, for tests and for trying things out. The original is only
/// read. The copy has no Git history, so nothing in it can be synced.
/// </summary>
public sealed class Throwaway : IDisposable
{
    /// <summary>The temporary library, with the copy as its only campaign.</summary>
    public string Library { get; } = Directory.CreateTempSubdirectory("fractal-stories-copy-").FullName;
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
