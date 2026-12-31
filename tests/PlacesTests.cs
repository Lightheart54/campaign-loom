using System.Diagnostics;
using CampaignLoom.Campaigns;
using CampaignLoom.Chat;
using CampaignLoom.Modules.Claude;
using CampaignLoom.Components;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CampaignLoom.Tests;

[Trait(Also.On, Also.Windows), Trait(Also.On, Also.Mac)]
public sealed class PlacesTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("clplaces").FullName;
    private string App => Path.Combine(root, "program", "app");
    private string Old => Path.Combine(root, "program", "library");
    private string Usual => Path.Combine(root, "gm", "Campaign Loom");
    private string Settings => Path.Combine(root, "settings");
    private Places Find(string? to = null, bool bring = true) => Places.Find(Settings, Usual, App, Old, to is null ? null : new(to, bring));

    public PlacesTests() => Directory.CreateDirectory(App);

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    private static string Git(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var errors = p.StandardError.ReadToEndAsync();
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, errors.Result);
        return text;
    }

    /// <summary>A campaign with a snapshot, a change that isn't in one, a chat and a saves setting.</summary>
    private string Campaign(string name, string? library = null)
    {
        var folder = Path.Combine(library ?? Old, name);
        Directory.CreateDirectory(Path.Combine(folder, "threads"));
        Directory.CreateDirectory(Path.Combine(folder, ".studio", "chats"));
        File.WriteAllText(Path.Combine(folder, "campaign.md"), $"# {name}\n");
        File.WriteAllText(Path.Combine(folder, ".gitignore"), ".studio/\n");
        Git(folder, "init", "-q", "-b", "main");
        Git(folder, "config", "gmstudio.signin", "github");
        Git(folder, "add", "-A");
        Git(folder, "-c", "user.name=E", "-c", "user.email=e@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "One");
        File.WriteAllText(Path.Combine(folder, "threads", "a.md"), "---\ntitle: A\n---\nNot saved yet.\n");
        File.WriteAllText(Path.Combine(folder, ".studio", "chats", "thread-a.json"), "{}");
        return folder;
    }

    private static Dictionary<string, string> Files(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(folder, f), f => Convert.ToHexString(File.ReadAllBytes(f)));

    private static string[] In(string folder) => Directory.GetFileSystemEntries(folder).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void A_new_gm_gets_the_usual_folder_and_it_is_found_again()
    {
        var p = Find();
        Assert.Equal((Usual, false, false, null), (p.Library, p.InApp, p.Missing, p.Problem));
        Assert.True(Directory.Exists(Usual));
        // Campaigns that turn up in the app's folder later are for whoever works on the app.
        Campaign("one");
        Assert.Equal((Usual, false), (Find().Library, Find().InApp));
    }

    [Fact]
    public void Settings_from_the_apps_old_name_keep_the_campaigns_where_they_are()
    {
        var before = Path.Combine(root, "before");
        var mine = Path.Combine(root, "gm", "Fractal Stories");
        Campaign("one", mine);
        Directory.CreateDirectory(before);
        File.WriteAllText(Path.Combine(before, "settings.json"), System.Text.Json.JsonSerializer.Serialize(new { Campaigns = mine }));
        File.WriteAllText(Path.Combine(before, "theme.json"), "{}");

        Assert.Equal(Settings, Places.BringSettings(before, Settings));
        Assert.Equal((mine, false, false), (Find().Library, Find().InApp, Find().Missing));
        Assert.False(Directory.Exists(Usual));
        Assert.Equal(["settings.json", "theme.json"], In(Settings));

        // Later choices aren't overwritten.
        var other = Path.Combine(root, "gm", "Other");
        Assert.Equal(other, Find(other, bring: false).Library);
        Places.BringSettings(before, Settings);
        Assert.Equal(other, Find().Library);
    }

    [Fact]
    public void Old_settings_that_cant_be_copied_are_used_where_they_are()
    {
        var before = Path.Combine(root, "before");
        Directory.CreateDirectory(before);
        File.WriteAllText(Path.Combine(before, "settings.json"), "{}");
        // A file is in the way of the new folder.
        File.WriteAllText(Settings, "");
        Assert.Equal(before, Places.BringSettings(before, Settings));
    }

    [Fact]
    public void Campaigns_in_the_apps_folder_stay_in_use_until_the_gm_moves_them()
    {
        var one = Campaign("one");
        Campaign("two");
        Directory.CreateDirectory(Path.Combine(Old, ".new-unfinished"));
        var before = Files(one);
        var status = Git(one, "status", "--porcelain");
        Assert.Contains("threads/", status);
        Assert.Equal((Old, true), (Find().Library, Find().InApp));
        Assert.False(Directory.Exists(Usual));

        var p = Find(Usual);
        Assert.Null(p.Problem);
        Assert.Contains("Your 2 campaigns", p.Done);
        Assert.Equal((Usual, false), (p.Library, p.InApp));
        Assert.Equal(["one", "two"], In(Usual));
        var there = Path.Combine(Usual, "one");
        Assert.Equal(before, Files(there));
        Assert.Equal(status, Git(there, "status", "--porcelain"));
        Assert.Equal("github\n", Git(there, "config", "--local", "gmstudio.signin"));
        Assert.True(Directory.Exists(Path.Combine(there, ".git", "refs", "tags")));
        // The originals are left as they were, with a note beside them.
        Assert.Equal(before, Files(one));
        Assert.True(File.Exists(Path.Combine(Old, "MOVED.txt")));
        Assert.Equal((Usual, null), (Find().Library, Find().Done));
    }

    [Fact]
    public void A_different_campaign_with_the_same_folder_name_stops_the_move_and_changes_nothing()
    {
        Campaign("one");
        Campaign("two");
        var other = Campaign("two", Usual);
        File.WriteAllText(Path.Combine(other, "campaign.md"), "# Another\n");
        var before = Files(Usual);
        var p = Find(Usual);
        Assert.Contains("already a different folder named two", p.Problem);
        Assert.Equal((Old, true, null), (p.Library, p.InApp, p.Done));
        Assert.Equal(before, Files(Usual));
        Assert.Equal(["two"], In(Usual));
        Assert.True(Find().InApp);
    }

    [Fact]
    public void A_move_that_was_cut_off_can_be_done_again()
    {
        Campaign("one");
        Campaign("two");
        Assert.Null(Find(Usual).Problem);
        // As if the app had stopped after the first campaign had its name, and before the new folder was saved.
        Directory.Delete(Settings, true);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Usual, "two"), "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Move(Path.Combine(Usual, "two"), Path.Combine(Usual, ".moving-half"));
        var p = Find(Usual);
        Assert.Null(p.Problem);
        Assert.Equal(["one", "two"], In(Usual));
    }

    [Fact]
    public void A_file_that_cant_be_read_stops_the_move_and_leaves_no_half_copies()
    {
        Campaign("one");
        var two = Campaign("two");
        if (OperatingSystem.IsWindows())
        {
            using var held = new FileStream(Path.Combine(two, "campaign.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Check();
        }
        else
        {
            // Nothing is locked on Linux, so a link stands in for what can't be copied.
            File.CreateSymbolicLink(Path.Combine(two, "link.md"), Path.Combine(root, "elsewhere.md"));
            Check();
        }

        void Check()
        {
            var p = Find(Usual);
            Assert.StartsWith("Nothing was changed", p.Problem);
            Assert.Equal((Old, true), (p.Library, p.InApp));
            Assert.Empty(In(Usual));
        }
    }

    [Fact]
    public void A_folder_that_is_gone_is_reported_and_not_made_again()
    {
        var chosen = Path.Combine(root, "drive", "games");
        Campaign("one", chosen);
        Assert.Equal(chosen, Find(chosen, bring: false).Library);
        Directory.Move(Path.Combine(root, "drive"), Path.Combine(root, "unplugged"));
        Assert.Equal((chosen, true), (Find().Library, Find().Missing));
        Assert.False(Directory.Exists(chosen));
        Directory.Move(Path.Combine(root, "unplugged"), Path.Combine(root, "drive"));
        Assert.False(Find().Missing);

        File.WriteAllText(Path.Combine(Settings, "settings.json"), "{ broken");
        var p = Find();
        Assert.True(p.Missing);
        Assert.Contains("couldn't be read", p.Problem);
        Assert.Equal("{ broken", File.ReadAllText(Path.Combine(Settings, "settings.json")));
    }

    [Fact]
    public void Places_that_would_put_campaigns_at_risk_are_refused()
    {
        Campaign("one");
        var p = Find();
        Directory.CreateDirectory(Path.Combine(root, "code", ".git"));
        File.WriteAllText(Path.Combine(root, "file"), "");
        foreach (var bad in new[]
        {
            "", "Games", Path.GetPathRoot(root)!, Path.Combine(root, "file"), Old, Path.Combine(Old, "deeper"), Path.Combine(root, "program"),
            Path.Combine(App, "x"), Path.Combine(root, "code", "x", "y"), Path.Combine(Old, "one"), Path.Combine(AppContext.BaseDirectory, "x"),
        }) Assert.True(p.Refuse(bad) is not null, bad);
        Assert.Null(p.Refuse($"\"{Usual}\""));
        Assert.Null(p.Refuse(Usual + Path.DirectorySeparatorChar));
        Assert.Null(Places.Warn(Usual));
        Assert.Contains("OneDrive", Places.Warn(Path.Combine(root, "OneDrive - Work", "Games")));
        Assert.Contains("synced", Places.Warn(Path.Combine(root, "Dropbox", "Games")));
    }

    [Fact]
    public void The_colors_come_along_once()
    {
        Directory.CreateDirectory(Old);
        Directory.CreateDirectory(Settings);
        new ThemeStore(Old).Set(Theme.Accent, "#ff0000");
        var store = new ThemeStore(Settings, Old);
        Assert.Equal("#ff0000", store.Current.Changed[Theme.Accent]);
        store.Use(new Dictionary<string, string>());
        Assert.Empty(new ThemeStore(Settings, Old).Current.Changed);
    }

    [Fact]
    public void Nothing_changes_in_a_campaign_once_the_app_is_starting_over()
    {
        var folder = Campaign("one", Usual);
        using var store = new CampaignStore(Usual);
        var saves = new Saves(store);
        var maker = new NewCampaigns(store, saves, Usual, "nowhere");
        saves.Look(store.Load("one")!, false);
        var before = Git(folder, "rev-parse", "HEAD");
        maker.Close();
        saves.Close();
        Assert.Contains("start over", saves.Snapshot(store.Load("one")!, "Late"));
        Assert.NotNull(maker.Create("Late", false).Problem);
        Assert.Equal(before, Git(folder, "rev-parse", "HEAD"));
        Assert.Equal(["one"], In(Usual));
    }

    [Fact]
    public async Task A_chat_goes_on_from_its_own_messages_when_claude_has_lost_the_conversation()
    {
        Assert.IsType<ChatLost>(ClaudeCode.Parse("""{"type":"result","is_error":true,"session_id":"x","errors":["No conversation found with session ID: x"]}"""));
        if (OperatingSystem.IsWindows()) return; // The stand-in for Claude Code is a shell script.

        var claude = Path.Combine(root, "claude");
        StandIn.Write(claude, $$"""
            #!/bin/sh
            cat > "{{root}}/prompt"
            case "$*" in
              *--resume*) echo '{"type":"result","is_error":true,"session_id":"old","errors":["No conversation found with session ID: old"]}' ;;
              *) echo '{"type":"result","is_error":false,"session_id":"new","result":"Hello again"}' ;;
            esac
            """);
        var code = new ClaudeCode(new ClaudeSetup(root, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Claude:Path"] = claude }).Build()));
        var chat = new ChatLog { SessionId = "old", LastBrief = "The brief", Messages = [new("gm", "Who rang the bell?"), new("claude", "Perhaps Cass.")] };
        var events = new List<ChatEvent>();
        await foreach (var e in code.Send(new("Be brief.", "The brief", "Why?") { Before = chat.Messages, Kept = chat.Kept, Folder = root }, default)) events.Add(e);
        Assert.Equal(new ChatDone("Hello again", new(FirstAi.Id, "new", "The brief")), Assert.Single(events));
        var prompt = File.ReadAllText(Path.Combine(root, "prompt"));
        foreach (var part in new[] { "The brief", "GM: Who rang the bell?", "You: Perhaps Cass." }) Assert.Contains(part, prompt);
        Assert.EndsWith("Why?", prompt);

        // What another AI kept means nothing to this one, so it isn't asked to resume that.
        chat.Kept = new("another", "old", "The brief");
        events.Clear();
        await foreach (var e in code.Send(new("Be brief.", "The brief", "Why?") { Before = chat.Messages, Kept = chat.Kept, Folder = root }, default)) events.Add(e);
        Assert.IsType<ChatDone>(Assert.Single(events));
        Assert.Contains("GM: Who rang the bell?", File.ReadAllText(Path.Combine(root, "prompt")));
    }
}
