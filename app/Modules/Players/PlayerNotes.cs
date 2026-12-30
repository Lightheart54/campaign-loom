using System.Text.RegularExpressions;
using CampaignLoom.Campaigns;

namespace CampaignLoom.Modules.Players;

/// <summary>
/// Puts what a player wrote in the journal of a session, as an entry from the table without a status. It is what a player thinks, so it is never canon by itself.
/// </summary>
public static partial class PlayerNotes
{
    /// <summary>False if the session is gone. Throws if it can't be saved, so the player's phone keeps trying.</summary>
    public static bool Add(CampaignStore store, string slug, string sessionId, string name, IEnumerable<(string Text, IReadOnlyList<byte[]> Photos)> notes) => store.Locked(() =>
    {
        if (store.Load(slug) is not { Closed: null } c || c.Sessions.FirstOrDefault(s => s.Id == sessionId) is not { } session) return false;
        var text = string.Join("\n\n", notes.SelectMany(n => new[] { Harmless(n.Text.Trim()) }.Concat(n.Photos.Select(p => Keep(c, p)))).Where(n => n.Length > 0));
        if (text.Length == 0) return true;
        Entry.New(c, session, $"**Notes from {Harmless(OneLine().Replace(name, " ").Trim())}**\n\n{text}", "table", null);
        store.Save(c, session);
        return true;
    });

    // The app names a picture by the millisecond.
    private static string Keep(Campaign c, byte[] photo)
    {
        for (var again = 0; ; again++)
        {
            try { return Images.Save(c, photo) ?? "(A photo that couldn't be read)"; }
            catch (IOException) when (again < 5) { Thread.Sleep(3); }
        }
    }

    /// <summary>What the players' page shared, with the name from its first line. Anything else is kept as it is.</summary>
    public static (string? Name, string Text) Read(string pasted)
    {
        var m = Heading().Match(pasted);
        return m.Success ? (m.Groups[1].Value.Trim(), pasted[m.Length..].Trim()) : (null, pasted.Trim());
    }

    // Links, pictures and HTML in it stay plain text. A player can't know the names of the campaign's pages, and shouldn't be able to point at one.
    private static string Harmless(string text) => Special().Replace(text.ReplaceLineEndings("\n"), m => $"\\{m.Value}").Replace("\n", "  \n");

    [GeneratedRegex(@"[\\\[\]<`#|~*_&]")] private static partial Regex Special();
    [GeneratedRegex(@"\s+")] private static partial Regex OneLine();
    // play.js writes this line.
    [GeneratedRegex(@"^\s*Notes from (.{1,60}), \w+ \d{1,2}[ \t]*(?:\r?\n|$)")] private static partial Regex Heading();
}
