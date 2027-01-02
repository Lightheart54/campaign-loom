using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using CampaignLoom.Modules;
using CampaignLoom.Campaigns;
using CampaignLoom.Modules.Players;
using Xunit;

namespace CampaignLoom.Tests.Modules.Players;

public sealed class PlayersTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private readonly CampaignStore store;

    public PlayersTests()
    {
        foreach (var folder in new[] { "threads", "sessions", "entries", "images" }) Directory.CreateDirectory(Path.Combine(root, "g", folder));
        File.WriteAllText(Path.Combine(root, "g", "threads", "villain.md"), "---\ntype: npc\ntitle: Secret Villain\naliases: [the baker]\n---\n");
        File.WriteAllText(Path.Combine(root, "g", "sessions", "s1.md"), "---\ntype: session\nid: s1\ntitle: Session 1\nstep: prep\n---\nKeep these notes.\n");
        store = new CampaignStore(root);
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, true);
    }

    private Campaign Load() => store.Load("g")!;

    private Handout Make(string text)
    {
        var c = Load();
        return Handout.Of(c, new Entry { Id = "entries/letter-from-the-villain", Title = "A letter", Kind = "handout", Text = text });
    }

    [Theory]
    [InlineData("Meet [[Secret Villain|the stranger]] at dusk.")]
    [InlineData("Ask the baker about bread.")]
    [InlineData("Come alone. <!-- Secret Villain waits -->")]
    [InlineData("<div class=\"read-aloud\" title=\"Secret Villain\" style=\"color:red\">The seal is broken.</div>")]
    [InlineData("[here](https://example.com/Secret-Villain \"Secret Villain\")")]
    [InlineData("![Secret Villain](images/villain.png)")]
    [InlineData("<script>Secret Villain</script>Hello")]
    [InlineData("~~Secret Villain~~ [[entries/old]] Hello")]
    public void Players_get_only_the_words_they_can_read(string text)
    {
        var h = Make(text);
        Assert.DoesNotContain("villain", h.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("=\"", h.Html.Replace("class=\"read-aloud\"", ""));
        Assert.DoesNotContain("villain", h.Id, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_look_and_the_pictures_of_a_handout_go_along()
    {
        var h = Make("<div class=\"read-aloud big\">The **seal** is broken.</div>\n\n![](images/map.png)\n\n- one\n- two");
        Assert.Contains("<div class=\"read-aloud\">", h.Html);
        Assert.Contains("<li>one</li>", h.Html);
        Assert.Equal(["/image/g/map.png"], h.Pictures);
    }

    [Fact]
    public void What_a_player_writes_is_a_note_from_the_table_and_nothing_more()
    {
        Assert.True(PlayerNotes.Add(store, "g", "s1", "Sam\n# x", [("I trust [[Secret Villain]] <b>not</b>\n![x](http://example.com/a.png)", []), (" ", [])]));
        var c = Load();
        var e = Assert.Single(c.Sessions[0].Entries);
        Assert.Equal(("table", null, 0), (e.Source, e.State, e.KnownBy.Count));
        Assert.Empty(Links.All(c));
        Assert.Contains("I trust [[Secret Villain]] <b>not</b>", Links.Said(e.Text));
        Assert.DoesNotContain("<img", Links.Html(c, e.Text, (_, _) => ""));
        Assert.False(PlayerNotes.Add(store, "g", "s9", "Sam", [("Hello", [])]));
    }

    [Fact]
    public void Shared_notes_say_who_wrote_them()
    {
        Assert.Equal(("Sam, the tall", "One\n\nTwo"), PlayerNotes.Read("Notes from Sam, the tall, December 30\n\nOne\n\nTwo\n"));
        Assert.Equal((null, "Just words"), PlayerNotes.Read(" Just words "));
    }

    [Fact]
    [Trait(Also.On, Also.Windows), Trait(Also.On, Also.Mac)]
    public async Task Phones_need_the_key_and_get_handouts_and_send_notes_once()
    {
        int port;
        using (var free = new TcpListener(IPAddress.Loopback, 0)) { free.Start(); port = ((IPEndPoint)free.LocalEndpoint).Port; }
        await using var server = new TableServer(store, port);
        Assert.Null(await server.Start("g", "s1"));
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new($"http://127.0.0.1:{port}/") };
        Assert.Contains("play.js", await http.GetStringAsync(""));
        foreach (var path in new[] { "live", "handouts/x" }) Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("notes", new { name = "Sam", notes = new[] { new { id = "1", text = "Hi" } } })).StatusCode);
        foreach (var path in new[] { "c/g", "appsettings.json", "image/g/map.png", "run" }) Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(path)).StatusCode);

        http.DefaultRequestHeaders.Add("X-Table", server.Key);
        // Another site's name that leads here.
        var foreign = new HttpRequestMessage(HttpMethod.Get, "live") { Headers = { Host = "example.com" } };
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(foreign)).StatusCode);

        server.Send("a", "Old", [1]);
        server.Send("a", "New", [1, 2, 3]);
        var version = Assert.Single((await http.GetFromJsonAsync<Live>("live"))!.Handouts);
        Assert.Equal([1, 2, 3], await http.GetByteArrayAsync($"handouts/{version}"));
        Assert.Equal(["New"], server.Titles);
        Assert.Single(server.Here);

        // The answer can get lost, and then the phone sends it again.
        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("notes", new { name = "Sam", notes = new[] { new { id = "1", text = "Hi" } } })).StatusCode);
        Assert.Single(Load().Sessions[0].Entries);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("notes", new { name = "", notes = new object?[] { null } })).StatusCode);

        await server.Stop();
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("live"));
    }

    [Fact]
    public async Task It_is_off_at_first_and_turning_it_off_stops_the_page_for_phones()
    {
        var features = new Features(root, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        var players = features.Modules.OfType<PlayersModule>().Single();
        Assert.False(features.On(players));
        features.Use(players, true);
        int port;
        using (var free = new TcpListener(IPAddress.Loopback, 0)) { free.Start(); port = ((IPEndPoint)free.LocalEndpoint).Port; }
        await using var server = new TableServer(store, port, features);
        Assert.Null(await server.Start("g", "s1"));
        features.Use(features.Modules.First(m => m.Id == "github"), false);
        Assert.True(server.On);
        features.Use(players, false);
        for (var i = 0; i < 100 && server.On; i++) await Task.Delay(50);
        Assert.False(server.On);
    }

    [Fact]
    public void A_page_is_shown_only_in_parts_that_the_GM_chose()
    {
        File.WriteAllText(Path.Combine(root, "g", "threads", "ring.md"), "---\ntype: loot\ntitle: A silver ring\nsummary: It whispers.\n---\nWorth 40 silver.\n");
        foreach (var (name, more) in new[] { ("known", "state: canon\nknown_by: [party]"), ("secret", "state: canon"), ("dropped", "state: retired\nknown_by: [party]"), ("note", "") })
            File.WriteAllText(Path.Combine(root, "g", "entries", name + ".md"), $"---\ntype: entry\non: [threads/ring]\n{more}\n---\nText of {name}.\n");
        var c = Load();
        var ring = c.Threads.Single(t => t.Type == ThreadType.Loot);
        var pieces = Share.Of(c, ring);
        Assert.Equal(["It whispers.", "Text of known.", "Text of secret.", "Text of note.", "Worth 40 silver."], pieces.Select(p => p.Text.Trim()).Order(Comparer<string>.Create((a, b) => Place(a) - Place(b))));
        Assert.Equal("Text of known.", Assert.Single(pieces, p => Share.AtFirst(pieces).Contains(p.Id)).Text.Trim());
        Assert.True(Share.CanShow(ring));
        Assert.False(Share.CanShow(new CampaignThread { Type = ThreadType.Story }));
        Assert.False(Share.CanShow(new CampaignThread { Type = ThreadType.Pc }));

        static int Place(string text) => Array.FindIndex(["It", "Text of known", "Text of secret", "Text of note", "Worth"], text.StartsWith);
    }

    [Fact]
    public void A_phone_that_lost_its_notes_gets_them_back_and_others_do_not()
    {
        const string sam = "phone-of-sam", alex = "phone-of-alex";
        var kept = new KeptNotes();
        Assert.Null(kept.Keep(new("short", "Sam", "", [])));
        Assert.Equal(["2"], kept.Keep(new(sam, "Sam", "Half a", [new("1", 1, "Sent", true), new("2", 2, "", false, 1)])));
        Assert.True(kept.KeepPhotos(sam, "2", [[1, 2]]));
        Assert.False(kept.KeepPhotos(sam, "3", [[1]]));
        Assert.Empty(kept.Keep(new(sam, "Sam", "Half a note", [new("1", 1, "Sent", true), new("2", 2, "", false, 1)]))!);
        Assert.Equal([("Sam", 2)], kept.Unsent());

        // While the phone is there, nobody else can read along.
        Assert.Empty(kept.Offers(alex));
        Assert.Null(kept.Give(sam));
        kept.Leave(sam);
        Assert.Empty(kept.Offers(sam));
        Assert.Equal(new KeptNotes.Offer(sam, "Sam", 3), Assert.Single(kept.Offers(alex)));
        var back = kept.Give(sam)!;
        Assert.Equal("Half a note", back.Draft);
        Assert.Equal([1, 2], back.Notes.Single(n => n.Id == "2").Photos!.Single());
        Assert.Empty(kept.Offers(alex));
    }

    [Fact]
    public void A_photo_goes_in_the_campaign_and_anything_else_does_not()
    {
        var picture = new byte[] { 0xFF, 0xD8, 0xFF, 1 };
        Assert.True(PlayerNotes.Add(store, "g", "s1", "Sam", [("", [picture, picture, "MZ not a picture"u8.ToArray()])]));
        var c = Load();
        var e = Assert.Single(c.Sessions[0].Entries);
        var found = Images.In(c, e.Text);
        Assert.Equal(2, found.Count);
        Assert.All(found, f => Assert.Equal(("image/jpeg", picture.Length), (f.Type, File.ReadAllBytes(f.Path).Length)));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(root, "g", "images")).Length);
    }

    private sealed record Live(List<string> Handouts);

    [Fact]
    public void The_app_and_the_players_page_have_the_same_format()
    {
        var home = Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "..");
        Assert.Equal(File.ReadAllText(Path.Combine(home, "site", "play", "codes.js")), File.ReadAllText(Path.Combine(home, "app", "wwwroot", "codes.js")));
        // Without this list, a file is missing when there is no internet.
        var worker = File.ReadAllText(Path.Combine(home, "site", "play", "sw.js"));
        // Publishing puts the version here. With one that is always the same, phones would keep an old page.
        Assert.Contains("\"loom-play-VERSION\"", worker);
        foreach (var f in Directory.GetFiles(Path.Combine(home, "site", "play")).Select(Path.GetFileName).Where(f => f is not ("index.html" or "sw.js" or "jsqr-license.txt"))) Assert.Contains($"\"{f}\"", worker);
    }

    private static string Here([CallerFilePath] string path = "") => path;
}
