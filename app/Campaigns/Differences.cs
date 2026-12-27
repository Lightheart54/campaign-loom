using System.Text.RegularExpressions;

namespace FractalStories.Campaigns;

/// <summary>One line of a comparison. Parts are its text, with the words that changed marked. A Skipped line stands for that many unchanged ones.</summary>
public sealed record DiffLine(string Kind, List<(string Text, bool Changed)> Parts, int Skipped = 0)
{
    public const string Same = "same", Removed = "removed", Added = "added", Gap = "gap";
}

/// <summary>Compares two versions of a text for the GM to read.</summary>
public static partial class Differences
{
    private const int Around = 2;
    // Beyond this the comparison would take too much memory, and the whole middle counts as changed.
    private const long Most = 9_000_000;

    [GeneratedRegex(@"\w+|\s+|[^\w\s]")] private static partial Regex Words();

    public static string[] Lines(string? text) => string.IsNullOrWhiteSpace(text) ? [] : text.Replace("\r\n", "\n").TrimEnd().Split('\n');

    /// <summary>What to walk through to get from one list to the other. A side is -1 where that list has nothing.</summary>
    public static List<(int A, int B)> Steps(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var steps = new List<(int, int)>();
        var (start, endA, endB) = (0, a.Count, b.Count);
        while (start < endA && start < endB && a[start] == b[start]) { steps.Add((start, start)); start++; }
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }

        var (n, m) = (endA - start, endB - start);
        var same = (long)n * m <= Most ? new int[n + 1, m + 1] : null;
        if (same is not null)
            for (var i = n - 1; i >= 0; i--)
                for (var j = m - 1; j >= 0; j--)
                    same[i, j] = a[start + i] == b[start + j] ? same[i + 1, j + 1] + 1 : Math.Max(same[i + 1, j], same[i, j + 1]);
        for (int i = 0, j = 0; i < n || j < m;)
        {
            if (same is not null && i < n && j < m && a[start + i] == b[start + j]) steps.Add((start + i++, start + j++));
            else if (j >= m || i < n && (same is null || same[i + 1, j] >= same[i, j + 1])) steps.Add((start + i++, -1));
            else steps.Add((-1, start + j++));
        }
        for (; endA < a.Count; endA++, endB++) steps.Add((endA, endB));
        return steps;
    }

    /// <summary>The changed lines with a little around them. Empty if only spaces at the end or line endings differ.</summary>
    public static List<DiffLine> Between(string? before, string? after)
    {
        var (a, b) = (Lines(before), Lines(after));
        var all = new List<DiffLine>();
        var (gone, come) = (new List<string>(), new List<string>());
        void Flush()
        {
            var pairs = gone.Count == come.Count ? gone.Zip(come, Reworded).ToList() : null;
            all.AddRange(gone.Select((l, n) => new DiffLine(DiffLine.Removed, pairs?[n].Before ?? [(l, false)])));
            all.AddRange(come.Select((l, n) => new DiffLine(DiffLine.Added, pairs?[n].After ?? [(l, false)])));
            gone.Clear();
            come.Clear();
        }
        foreach (var (i, j) in Steps(a, b))
        {
            if (j < 0) gone.Add(a[i]);
            else if (i < 0) come.Add(b[j]);
            else { Flush(); all.Add(new(DiffLine.Same, [(b[j], false)])); }
        }
        Flush();
        if (all.All(l => l.Kind == DiffLine.Same)) return [];

        var near = new bool[all.Count];
        for (var n = 0; n < all.Count; n++)
            if (all[n].Kind != DiffLine.Same)
                for (var k = Math.Max(0, n - Around); k <= Math.Min(all.Count - 1, n + Around); k++) near[k] = true;
        var shown = new List<DiffLine>();
        for (var n = 0; n < all.Count;)
        {
            if (near[n]) { shown.Add(all[n++]); continue; }
            var from = n;
            while (n < all.Count && !near[n]) n++;
            // A single hidden line would take as much room as the note about it.
            shown.Add(n - from == 1 ? all[from] : new(DiffLine.Gap, [], n - from));
        }
        return shown;
    }

    /// <summary>Marks the words that differ, so one word in a long paragraph can be found. Nothing is marked in lines with little in common.</summary>
    private static (List<(string, bool)> Before, List<(string, bool)> After) Reworded(string before, string after)
    {
        string[] Split(string s) => Words().Matches(s).Select(x => x.Value).ToArray();
        var (a, b) = (Split(before), Split(after));
        var steps = Steps(a, b);
        var kept = steps.Where(s => s.A >= 0 && s.B >= 0).Sum(s => string.IsNullOrWhiteSpace(a[s.A]) ? 0 : a[s.A].Length);
        if (kept * 3 < Math.Max(before.Length, after.Length)) return ([(before, false)], [(after, false)]);

        static List<(string, bool)> Join(IEnumerable<(string Text, bool Changed)> parts)
        {
            var joined = new List<(string Text, bool Changed)>();
            foreach (var p in parts)
                if (joined.Count > 0 && joined[^1].Changed == p.Changed) joined[^1] = (joined[^1].Text + p.Text, p.Changed);
                else joined.Add(p);
            return joined;
        }
        return (Join(steps.Where(s => s.A >= 0).Select(s => (a[s.A], s.B < 0))), Join(steps.Where(s => s.B >= 0).Select(s => (b[s.B], s.A < 0))));
    }
}
