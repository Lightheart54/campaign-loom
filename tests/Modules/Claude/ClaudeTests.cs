using CampaignLoom.Chat;
using CampaignLoom.Modules;
using CampaignLoom.Modules.Claude;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CampaignLoom.Tests.Modules.Claude;

public sealed class ClaudeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("claude-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    private static readonly string Exe = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
    private string Bin => Path.Combine(root, "bin");
    private ClaudeSetup Setup(string? path = "claude", string? model = "sonnet") => new(root, new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Claude:Path"] = path, ["Claude:Model"] = model }).Build(), [Path.Combine(root, "nowhere"), Bin]);

    private string Program(string script = "exit 0")
    {
        Directory.CreateDirectory(Bin);
        var file = Path.Combine(Bin, Exe);
        if (OperatingSystem.IsWindows()) File.WriteAllText(file, script);
        else StandIn.Write(file, $"#!/bin/sh\n{script}\n");
        return file;
    }

    [Fact]
    [Trait(Also.On, Also.Windows), Trait(Also.On, Also.Mac)]
    public void Claude_only_answers_once_it_is_on_this_pc_and_is_a_feature_like_any_other()
    {
        var (setup, features) = (Setup(), new Features(root, new ConfigurationBuilder().Build()));
        var ai = new ChosenAi(features, [new ClaudeCode(setup)]);
        Assert.False(ai.On);
        // Installed while the app is open.
        var file = Program();
        Assert.Equal(file, setup.Find());
        Assert.Equal((true, "Claude", "Claude Sonnet"), (ai.On, ai.Name, ai.Label));
        features.Use(features.Modules.OfType<ClaudeModule>().Single(), false);
        Assert.False(ai.On);
        Assert.Empty(ai.Offered);
    }

    [Fact]
    public void Claude_stays_off_for_a_gm_who_turned_it_off_before_it_was_a_feature()
    {
        File.WriteAllText(Path.Combine(root, "claude.json"), """{"Use":false,"Program":null,"Model":null}""");
        var features = new Features(root, new ConfigurationBuilder().Build());
        var claude = features.Modules.OfType<ClaudeModule>().Single();
        Assert.False(features.On(claude));
        features.Use(claude, true);
        Setup().UseModel("opus");
        features = new Features(root, new ConfigurationBuilder().Build());
        Assert.True(features.On(claude));
        features.Use(claude, false);
        Assert.False(new Features(root, new ConfigurationBuilder().Build()).On(claude));
    }

    [Fact]
    public void Each_of_its_models_can_be_chosen()
    {
        Program();
        var (setup, features) = (Setup(), new Features(root, new ConfigurationBuilder().Build()));
        var claude = new ClaudeCode(setup);
        var ai = new ChosenAi(features, [claude], root);
        Assert.Equal(["sonnet", "opus", "haiku", "fable"], claude.Mine.Select(m => m.Id));
        ai.Choose(claude.Id, "opus");
        Assert.Equal(("opus", "Claude Opus"), (Setup().Model, ai.Label));
        ai.Choose(claude.Id, "sonnet");
        Assert.Null(setup.ChosenModel);
        // One that was typed into the settings is there too.
        Assert.Equal("claude-x", Setup(model: "claude-x").Models[0]);
    }

    [Fact]
    public void The_gm_picks_which_of_its_models_the_chats_offer()
    {
        Program();
        var setup = Setup();
        Assert.Null(setup.Offer("haiku", false));
        Assert.Equal(["sonnet", "opus", "fable"], new ClaudeCode(Setup()).Mine.Select(m => m.Id));
        // The usual one answers until it is taken out.
        Assert.Null(setup.Offer("sonnet", false));
        Assert.Equal("opus", Setup().Model);
        Assert.Null(setup.Offer("fable", false));
        Assert.NotNull(setup.Offer("opus", false));
        Assert.Equal(["opus"], Setup().Mine);
        Assert.Null(setup.Offer("haiku", true));
        Assert.Equal(["opus", "haiku"], Setup().Mine);
    }

    [Fact]
    public async Task One_switch_turns_all_ai_off_and_keeps_the_choices()
    {
        Program();
        var features = new Features(root, new ConfigurationBuilder().Build());
        var ai = new ChosenAi(features, [new ClaudeCode(Setup())], root);
        ai.Choose(FirstAi.Id, "opus");
        ai.Turn(false);
        ai = new ChosenAi(features, [new ClaudeCode(Setup())], root);
        Assert.Equal((false, true, true), (ai.On, ai.Off, ai.Any));
        var said = new List<ChatEvent>();
        await foreach (var e in ai.Send(new("", "", "Hello?"), default)) said.Add(e);
        Assert.Contains("turned off", Assert.IsType<ChatFailed>(Assert.Single(said)).Message);
        ai.Turn(true);
        Assert.Equal((true, "Claude Opus"), (ai.On, ai.Label));
    }

    [Fact]
    public void Choices_are_kept_and_can_be_taken_back()
    {
        var setup = Setup();
        Assert.Equal("sonnet", setup.Model);
        setup.UseModel("opus");
        Assert.Equal("opus", Setup().Model);
        setup.UseModel("");
        Assert.Equal("sonnet", Setup().Model);

        var other = Path.Combine(root, "elsewhere");
        Assert.NotNull(setup.UseProgram(other));
        Assert.NotNull(setup.UseProgram("claude"));
        Assert.Null(setup.Chosen);
        File.WriteAllText(other, "");
        Assert.Null(setup.UseProgram($"\"{other}\""));
        Assert.Equal(other, Setup().Program);
        var file = Program();
        Assert.Null(setup.UseProgram(" "));
        Assert.Equal(file, setup.Program);
    }

    [Fact]
    public void Broken_settings_dont_keep_the_app_from_starting()
    {
        File.WriteAllText(Path.Combine(root, "claude.json"), "{");
        Assert.Equal("sonnet", Setup().Model);
        Assert.True(new ClaudeModule().Usual(root));
    }

    [Theory]
    [InlineData("""{"loggedIn": true, "authMethod": "claude.ai"}""", true)]
    [InlineData("""{"loggedIn": false, "authMethod": "none"}""", false)]
    [InlineData("error: unknown command 'auth'", null)]
    [InlineData("""{"loggedIn": "yes"}""", null)]
    [InlineData("[]", null)]
    [InlineData("", null)]
    public void Reads_whether_somebody_is_signed_in(string answer, bool? expected) => Assert.Equal(expected, ClaudeSetup.SignedIn(answer));

    [Fact]
    [Trait(Also.On, Also.Mac)]
    public async Task Says_what_is_left_to_do()
    {
        Assert.Equal(ClaudeState.Missing, await Setup().Check());
        if (OperatingSystem.IsWindows()) return; // The stand-in for Claude Code is a shell script.
        const string version = """[ "$1" = "--version" ] && { echo "2.1.358 (Claude Code)"; exit; }""";
        Program(version + """
            
            echo '{"loggedIn": false}'; exit 1
            """);
        Assert.Equal(ClaudeState.SignedOut, await Setup().Check());
        Program(version + """
            
            [ "$*" = "auth status" ] && echo '{"loggedIn": true}'
            """);
        Assert.Equal(ClaudeState.Ready, await Setup().Check());
        Program("echo Hello");
        Assert.Equal(ClaudeState.Trouble, await Setup().Check());
    }

    [Fact]
    public async Task An_old_claude_code_is_asked_for_nothing_but_its_version()
    {
        if (OperatingSystem.IsWindows()) return; // The stand-in for Claude Code is a shell script.
        var asked = Path.Combine(root, "asked");
        Program($"""echo "$*" >> "{asked}"; echo "2.0.57 (Claude Code)" """);
        Assert.Equal(ClaudeState.Old, await Setup().Check());
        Assert.Equal("--version", File.ReadAllText(asked).Trim());
    }

    [Fact]
    public async Task A_picture_goes_along_in_the_form_claude_code_reads()
    {
        if (OperatingSystem.IsWindows()) return; // The stand-in for Claude Code is a shell script.
        var (args, sent) = (Path.Combine(root, "args"), Path.Combine(root, "sent"));
        Program($$"""echo "$*" > "{{args}}"; cat > "{{sent}}"; echo '{"type":"result","result":"Bran lied","session_id":"1"}' """);
        var events = new List<ChatEvent>();
        await foreach (var e in new ClaudeCode(Setup()).Send(new("Read it.", "", "Read this.") { Folder = root, Pictures = [new("image/png", [1, 2, 3])] }, default)) events.Add(e);
        Assert.Equal("Bran lied", Assert.IsType<ChatDone>(Assert.Single(events)).Text);
        Assert.Contains("--input-format stream-json", File.ReadAllText(args));
        var line = Assert.Single(File.ReadAllLines(sent));
        var content = System.Text.Json.Nodes.JsonNode.Parse(line)!["message"]!["content"]!;
        Assert.Equal(("image/png", "AQID"), ((string?)content[0]!["source"]!["media_type"], (string?)content[0]!["source"]!["data"]));
        Assert.EndsWith("Read this.", (string?)content[1]!["text"]);
    }

    [Fact]
    public async Task A_chat_without_claude_code_says_so_in_words()
    {
        var events = new List<ChatEvent>();
        await foreach (var e in new ClaudeCode(Setup()).Send(new("Be brief.", "", "Hello") { Folder = root }, default)) events.Add(e);
        Assert.Contains("wasn't found", Assert.IsType<ChatFailed>(Assert.Single(events)).Message);
    }

    [Theory]
    [InlineData("API Error: 404 not_found_error model: x")]
    [InlineData("Invalid API key · Please run /login")]
    public void What_goes_wrong_never_sends_the_gm_to_a_file_or_a_terminal(string message)
    {
        var said = Assert.IsType<ChatFailed>(ClaudeCode.Parse($$"""{"type":"result","is_error":true,"session_id":"x","result":"{{message}}"}""")).Message;
        foreach (var word in new[] { "terminal", "appsettings", "/login" }) Assert.DoesNotContain(word, said);
    }

    [Fact]
    public void A_path_cant_end_the_sign_in_command_early() =>
        Assert.Equal("& 'C:\\Users\\O''Neil\\claude.exe' auth login --console", ClaudeSetup.SignInCommand(@"C:\Users\O'Neil\claude.exe", true));

    [Fact]
    [Trait(Also.On, Also.Mac)]
    public async Task On_a_mac_the_terminal_says_whether_it_worked_and_leaves_no_file()
    {
        if (OperatingSystem.IsWindows()) return;
        var program = Path.Combine(root, "O'Neil $(claude)");
        foreach (var (code, says) in new[] { (0, "Done."), (3, "did not work") })
        {
            StandIn.Write(program, $"#!/bin/sh\necho \"[$*]\"\nexit {code}\n");
            var file = Path.Combine(root, "sign-in.command");
            File.WriteAllText(file, ClaudeSetup.TerminalScript(ClaudeSetup.SignInCommand(program, true, powershell: false)));
            using var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/bash", [file]) { RedirectStandardOutput = true })!;
            var said = await run.StandardOutput.ReadToEndAsync();
            Assert.Contains("[auth login --console]", said);
            Assert.Contains(says, said);
            Assert.False(File.Exists(file));
        }
    }

    [Fact]
    public void Claude_code_gets_the_lookups_in_its_own_way()
    {
        var c = new Campaigns.Campaign { Slug = "t", Name = "Test" };
        c.Threads.Add(new() { Key = "threads/bell", Title = "The Bell", Summary = "It hangs in the marsh." });
        var look = new Lookups(c);
        System.Text.Json.Nodes.JsonObject? Ask(string message) => LookupServer.Answer(look, System.Text.Json.Nodes.JsonNode.Parse(message));
        Assert.Equal("2025-06-18", (string?)Ask("""{"id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""")!["result"]!["protocolVersion"]);
        Assert.Null(Ask("""{"method":"notifications/initialized"}"""));
        Assert.Equal(["search", "read_page"], Ask("""{"id":2,"method":"tools/list"}""")!["result"]!["tools"]!.AsArray().Select(t => (string?)t!["name"]));
        Assert.Contains("in the marsh", (string?)Ask("""{"id":3,"method":"tools/call","params":{"name":"read_page","arguments":{"page":"The Bell"}}}""")!["result"]!["content"]![0]!["text"]);
        Assert.NotNull(Ask("""{"id":4,"method":"resources/list"}""")!["error"]);

        const string line = """{"type":"assistant","message":{"content":[{"type":"text","text":"Hm"},{"type":"tool_use","name":"mcp__campaign__search","input":{"words":"bell"}}]}}""";
        Assert.Equal(new ChatLooked("searched for “bell”"), ClaudeCode.Parse(line, look));
        Assert.Null(ClaudeCode.Parse(line));
        // An app that can't be reached answers without them.
        Assert.Null(new LookupServer().Open(look));
    }
}
