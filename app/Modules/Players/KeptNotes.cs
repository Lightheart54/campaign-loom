namespace CampaignLoom.Modules.Players;

/// <summary>
/// A copy of what is on the players' phones, sent or not. A phone forgets its notes if its browser was private or belonged to the camera, or if the laptop
/// got another address. Then the player gets them back from here. It is only in memory, and the GM is told how many there are but not what is in them.
/// </summary>
public sealed class KeptNotes
{
    public sealed record Note(string Id, double At, string Text, bool Sent, int Photos = 0);
    public sealed record Phone(string Id, string? Name, string? Draft, List<Note>? Notes);
    public sealed record Offer(string Id, string Name, int Notes);
    public sealed record Back(string Id, string Name, string Draft, IEnumerable<BackNote> Notes);
    public sealed record BackNote(string Id, double At, string Text, bool Sent, IReadOnlyList<byte[]>? Photos);

    private const long Most = 300_000_000;
    private static readonly TimeSpan Away = TimeSpan.FromSeconds(12);
    private sealed class Held(Phone phone) { public Phone Phone = phone; public DateTime Seen = DateTime.UtcNow; public readonly Dictionary<string, List<byte[]>> Photos = []; }
    private readonly Dictionary<string, Held> phones = [];

    public void Clear() { lock (phones) phones.Clear(); }

    /// <summary>A phone with this copy is still there, so nobody else gets it.</summary>
    public void Seen(string id) { lock (phones) if (phones.TryGetValue(id, out var h)) h.Seen = DateTime.UtcNow; }

    /// <summary>Takes the place of what this phone gave before. Gives the notes whose photos aren't here yet, or null if this isn't a phone's copy.</summary>
    public IReadOnlyList<string>? Keep(Phone? p)
    {
        if (p is not { Id.Length: > 9 and <= 40, Notes.Count: <= 1000 } || p.Name?.Length > 60 || p.Draft?.Length > 100_000 || p.Notes.Any(n => n is not { Id.Length: > 0 and <= 80, Text.Length: < 100_000 })) return null;
        lock (phones)
        {
            if (!phones.TryGetValue(p.Id, out var h))
            {
                if (phones.Count >= 100) return null;
                phones[p.Id] = h = new(p);
            }
            (h.Phone, h.Seen) = (p, DateTime.UtcNow);
            foreach (var gone in h.Photos.Keys.Except(p.Notes.Select(n => n.Id)).ToList()) h.Photos.Remove(gone);
            return [.. p.Notes.Where(n => n.Photos > 0 && !h.Photos.ContainsKey(n.Id)).Select(n => n.Id)];
        }
    }

    public bool KeepPhotos(string phone, string note, List<byte[]> photos)
    {
        lock (phones)
        {
            if (photos.Count > 20 || !phones.TryGetValue(phone, out var h) || h.Phone.Notes!.All(n => n.Id != note)) return false;
            if (phones.Values.Sum(x => x.Photos.Values.Sum(l => l.Sum(b => (long)b.Length))) + photos.Sum(b => (long)b.Length) > Most) return false;
            h.Photos[note] = photos;
            return true;
        }
    }

    /// <summary>What can be given back. Not that of a phone that is still there: one player shouldn't read another's notes.</summary>
    public IReadOnlyList<Offer> Offers(string but)
    {
        lock (phones) return [.. phones.Values.Where(h => h.Phone.Id != but && Lost(h) && Count(h.Phone) > 0).OrderBy(h => h.Phone.Name).Select(h => new Offer(h.Phone.Id, h.Phone.Name ?? "", Count(h.Phone)))];
    }

    public Back? Give(string id)
    {
        lock (phones)
        {
            if (!phones.TryGetValue(id, out var h) || !Lost(h)) return null;
            h.Seen = DateTime.UtcNow;
            return new(id, h.Phone.Name ?? "", h.Phone.Draft ?? "", [.. h.Phone.Notes!.Select(n => new BackNote(n.Id, n.At, n.Text, n.Sent, h.Photos.GetValueOrDefault(n.Id)))]);
        }
    }

    /// <summary>Who has notes that the GM doesn't have yet, and how many.</summary>
    public IReadOnlyList<(string Name, int Notes)> Unsent()
    {
        lock (phones) return [.. phones.Values.Select(h => (Name: string.IsNullOrWhiteSpace(h.Phone.Name) ? "Someone" : h.Phone.Name, Notes: h.Phone.Notes!.Count(n => !n.Sent) + Draft(h.Phone))).Where(x => x.Notes > 0).OrderBy(x => x.Name)];
    }

    private static bool Lost(Held h) => DateTime.UtcNow - h.Seen > Away;
    private static int Draft(Phone p) => string.IsNullOrWhiteSpace(p.Draft) ? 0 : 1;
    private static int Count(Phone p) => p.Notes!.Count + Draft(p);

    /// <summary>For the tests: as if this phone was last here long ago.</summary>
    internal void Leave(string id) { lock (phones) phones[id].Seen = DateTime.MinValue; }
}
