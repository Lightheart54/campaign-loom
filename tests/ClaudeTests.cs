using CampaignLoom.Chat;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CampaignLoom.Tests;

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
        File.WriteAllText(file, $"#!/bin/sh\n{script}\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        return file;
    }

    [Fact]
    public void Claude_is_only_shown_by_itself_when_it_is_already_on_this_pc()
    {
        var setup = Setup();
        Assert.False(setup.On);
        Assert.Null(setup.Program);
        // Installed while the app is open.
        var file = Program();
        Assert.Equal(file, setup.Find());
        Assert.True(setup.On);
        // Once the GM has chosen, that is what counts.
        setup.Use(false);
        Assert.False(Setup().On);
        File.Delete(file);
        setup.Use(true);
        Assert.True(Setup().On);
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
        Assert.False(Setup().On);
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
    public async Task A_chat_without_claude_code_says_so_in_words()
    {
        var (text, error) = await new ClaudeCode(Setup()).Ask("Hello", "Be brief.", root, default);
        Assert.Null(text);
        Assert.Contains("wasn't found", error);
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
    public async Task On_a_mac_the_terminal_says_whether_it_worked_and_leaves_no_file()
    {
        if (OperatingSystem.IsWindows()) return;
        var program = Path.Combine(root, "O'Neil $(claude)");
        foreach (var (code, says) in new[] { (0, "Done."), (3, "did not work") })
        {
            File.WriteAllText(program, $"#!/bin/sh\necho \"[$*]\"\nexit {code}\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
            var file = Path.Combine(root, "sign-in.command");
            File.WriteAllText(file, ClaudeSetup.TerminalScript(ClaudeSetup.SignInCommand(program, true, powershell: false)));
            using var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/bash", [file]) { RedirectStandardOutput = true })!;
            var said = await run.StandardOutput.ReadToEndAsync();
            Assert.Contains("[auth login --console]", said);
            Assert.Contains(says, said);
            Assert.False(File.Exists(file));
        }
    }
}
