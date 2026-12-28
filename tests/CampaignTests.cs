using CampaignLoom.Campaigns;
using CampaignLoom.Chat;
using CampaignLoom.Modules.Sessions;
using Xunit;

namespace CampaignLoom.Tests;

public class CampaignTests
{
    [Fact]
    public void Files_round_trip_and_facts_in_the_old_format_are_reported_not_hidden()
    {
        var root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
        try
        {
            var threads = Directory.CreateDirectory(Path.Combine(root, "c", "threads")).FullName;
            File.WriteAllText(Path.Combine(threads, "ok.md"),
                "---\r\ntype: thread\r\ntitle: \"Yes: no\"\r\n---\r\nNotes\r\n---\r\nmore\r\n");
            var odd = Path.Combine(threads, "odd.md");
            File.WriteAllText(odd, "---\ntitle: Odd\nfacts:\n- {id: f1, text: Hi, state: canon}\n---\n");
            using var store = new CampaignStore(root);
            var c = store.Load("c")!;
            Assert.Contains("odd.md", Assert.Single(c.Errors));
            store.Save(c, Assert.Single(c.Threads));
            var again = store.Load("c")!.Threads[0];
            Assert.Equal(("Yes: no", "Notes\n---\nmore\n"), (again.Title, again.Body));
            Assert.Contains("text: Hi", File.ReadAllText(odd));
            Assert.Null(store.Load(".."));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Entries_have_their_own_files_and_only_changed_ones_are_written()
    {
        var root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
        try
        {
            string PathOf(string key) => Path.Combine(root, "c", key + ".md");
            foreach (var kind in new[] { "threads", "entries" }) Directory.CreateDirectory(Path.Combine(root, "c", kind));
            File.WriteAllText(PathOf("threads/a"), "---\ntitle: A\n---\n");
            const string secret = "---\ntype: entry\non: [threads/a, sessions/s1]\nstate: canon\nsession: s1\nmood: grim   # mine\n---\nOne.\n\n- Two\n";
            File.WriteAllText(PathOf("entries/secret"), secret);
            File.WriteAllText(PathOf("entries/note"), "---\ntype: entry\non: [threads/a]\n---\nJUST A NOTE\n");
            File.WriteAllText(PathOf("entries/lost"), "---\ntype: entry\non: [threads/gone]\nstate: canon\n---\nLost\n");
            var today = $"entries/{DateTime.Now:yyyy-MM-dd}-new-idea";
            File.WriteAllText(PathOf(today), "---\nbroken\n");

            using var store = new CampaignStore(root);
            var c = store.Load("c")!;
            Assert.Equal(2, c.Errors.Count);
            Assert.Contains(c.Errors, e => e.StartsWith("entries/lost.md") && e.Contains("threads/gone"));
            var a = Assert.Single(c.Threads);
            Assert.True(ThreadEditor.AddIdea(c, a, "New idea!", "gm"));
            store.Save(c, a);

            // Not even the spacing changes in a file whose entry didn't. The broken one is not replaced.
            Assert.Equal(secret, File.ReadAllText(PathOf("entries/secret")));
            Assert.Equal("---\nbroken\n", File.ReadAllText(PathOf(today)));
            var made = store.Load("c")!.Entries.Single(e => e.Text == "New idea!");
            Assert.Equal((today + "-2", FactState.Idea, "gm", "threads/a"), (made.Id, made.State, made.Source, made.On.Single()));

            var known = a.Entries.Single(e => e.Id == "entries/secret");
            Assert.Equal((FactState.Canon, "s1", "One.\n\n- Two"), (known.State, known.Session, known.Text));
            Assert.Empty(known.KnownBy);
            known.Review = true;
            store.Save(c, a);
            var saved = File.ReadAllText(PathOf("entries/secret"));
            Assert.Contains("mood: grim   # mine\n", saved);
            Assert.Contains("sessions/s1", saved);
            Assert.EndsWith("---\nOne.\n\n- Two\n", saved);

            // A note has no certainty, so no session step hears it.
            c.Sessions.Add(new() { Id = "s1", Key = "sessions/s1" });
            Assert.DoesNotContain("JUST A NOTE", SessionBrief.Debrief(c, c.Sessions[0]));
            Assert.True(File.Exists(Path.Combine(store.Backup(c), "entries", "secret.md")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Proposals_are_split_from_the_reply()
    {
        var (text, items) = Proposals.Split("Noted.\n```propose\n[{\"text\":\"It rained.\",\"thread\":null}]\n```\n");
        Assert.Equal("Noted.", text);
        Assert.Equal("It rained.", Assert.Single(items).Text);
        Assert.Empty(Proposals.Split("Hm.\n```propose\nnot json\n```").Items);
    }
}
