using System.Text;

namespace GmStudio.Campaigns;

/// <summary>Decides what Claude is told. Ideas and retired facts are left out.</summary>
public static class Brief
{
    public static string Build(Campaign c, Session session)
    {
        var b = new StringBuilder($"Campaign: {c.Name}\nSession: {session.Id}, {session.Title}\n");
        Section(b, c, "CANON: happened in play. Treat as fact.", f => f.State == FactState.Canon);
        Section(b, c, "PREPPED: the GM's current plan. Not established, may change.", f => f.State == FactState.Prepped);

        b.Append("\nTHREADS\n");
        foreach (var t in c.Threads)
            b.Append($"- {t.Key}: {t.Title} ({t.Status}, last touched {t.LastTouched ?? "never"})\n");

        b.Append("\nDEBRIEF LIST: unconfirmed unless the GM has given an outcome.\n");
        foreach (var i in session.Items)
        {
            b.Append($"- [{i.Outcome}] {i.Text} ({i.Thread ?? "no thread"}, from {i.Source ?? "unknown"})");
            if (i.Outcome == Outcome.Changed) b.Append($" What happened instead: {i.Actual}");
            b.Append('\n');
        }
        return b.ToString();
    }

    private static void Section(StringBuilder b, Campaign c, string title, Func<Fact, bool> include)
    {
        b.Append($"\n{title}\n");
        var any = false;
        foreach (var t in c.Threads)
        foreach (var f in t.Facts.Where(include))
        {
            any = true;
            b.Append($"- {f.Text} ({t.Key}");
            if (f.Session is not null) b.Append($", {f.Session}");
            if (!f.KnownBy.Contains("party")) b.Append(", party does not know");
            if (f.Review) b.Append(", needs review: something it was built on changed");
            b.Append(")\n");
        }
        if (!any) b.Append("- none recorded\n");
    }
}
