using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace CampaignLoom.Modules.Claude;

/// <summary>Whether the Claude Code on this PC can be used: it isn't there, it is too old, nobody is signed in, it works, or it gave no answer the app understands.</summary>
public enum ClaudeState { Missing, Old, SignedOut, Ready, Trouble }

/// <summary>
/// How the app finds the Claude Code on this PC, and which model it uses. The choices are for every campaign, in
/// claude.json with the app's own settings. Claude Code is installed and signed in to by Anthropic's own programs, in a window the
/// GM can see. The app never handles the sign-in.
/// </summary>
public sealed class ClaudeSetup
{
    /// <summary>Anthropic's own installer, for PowerShell on Windows and for the Terminal on a Mac.</summary>
    public static readonly string InstallCommand = OperatingSystem.IsWindows() ? "irm https://claude.ai/install.ps1 | iex" : "curl -fsSL https://claude.ai/install.sh | bash";

    /// <summary>The first one that knows all of "auth login --console". One from before 2.1.41 doesn't know "auth" at all: it takes those words for a message to Claude, and answers it at the GM's cost.</summary>
    private static readonly Version Oldest = new(2, 1, 79);

    /// <summary>Use is from before Claude was a module. It is only kept, because it is what the module is until the GM turns it on.</summary>
    private sealed record Saved(bool? Use, string? Program, string? Model, IReadOnlyList<string>? Mine = null);

    private readonly string file;
    private readonly IConfiguration config;
    private readonly IReadOnlyList<string>? places;
    private Saved saved = new(null, null, null);

    /// <summary>Places is where to look for Claude Code when the GM hasn't said. Without it, that is everywhere it is usually installed.</summary>
    public ClaudeSetup(string folder, IConfiguration config, IReadOnlyList<string>? places = null)
    {
        (file, this.config, this.places) = (Path.Combine(Path.GetFullPath(folder), "claude.json"), config, places);
        try { if (File.Exists(file)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? saved; }
        // The app works without Claude, and the file is only replaced when the GM chooses something.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        Find();
    }

    /// <summary>The Claude Code to run, or null if none was found.</summary>
    public string? Program { get; private set; }

    /// <summary>The path the GM gave, if the app couldn't find Claude Code by itself.</summary>
    public string? Chosen => saved.Program;

    /// <summary>The model the GM chose. Null is the usual one.</summary>
    public string? ChosenModel => saved.Model;
    public string? UsualModel => config["Claude:Model"] is { Length: > 0 } m ? m : null;
    public string? Model => saved.Model ?? UsualModel;

    /// <summary>The models to choose from. These are names that Claude Code keeps pointing at its newest ones. An empty one leaves the choice to Claude Code.</summary>
    public IReadOnlyList<string> Models => new[] { Model ?? "", UsualModel ?? "" }.Where(m => !Newest.Contains(m)).Distinct().Concat(Newest).ToList();
    /// <summary>Those the GM can choose from in a chat: all of them until the GM takes one out.</summary>
    public IReadOnlyList<string> Mine => saved.Mine is { } mine ? [.. Models.Where(m => mine.Contains(m) || m == (Model ?? ""))] : Models;
    private static readonly string[] Newest = ["sonnet", "opus", "haiku", "fable"];

    /// <summary>"Claude Opus" for "opus".</summary>
    public static string ModelName(string? m) => string.IsNullOrEmpty(m) ? "Claude" : m.StartsWith("claude", StringComparison.OrdinalIgnoreCase) ? "C" + m[1..] : $"Claude {char.ToUpperInvariant(m[0])}{m[1..]}";

    /// <summary>True if the GM turned Claude off in a version from before 2026-12-30, when it wasn't a module yet.</summary>
    internal static bool WasOff(string folder)
    {
        try { return File.Exists(Path.Combine(folder, "claude.json")) && JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "claude.json"))).RootElement is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("Use", out var use) && use.ValueKind == JsonValueKind.False; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return false; }
    }

    public void UseModel(string? model) => Save(saved with { Model = string.IsNullOrWhiteSpace(model) ? null : model });

    /// <summary>Offers a model in the chats, or takes it out. If it was the one that answers, the first that is left does. Returns a problem, if there is one.</summary>
    public string? Offer(string model, bool on)
    {
        var next = Models.Where(m => m == model ? on : Mine.Contains(m)).ToList();
        if (next.Count == 0) return "Keep at least one model. To stop using Claude, turn it off on the AI page.";
        Save(saved with { Mine = next.Count == Models.Count ? null : next, Model = next.Contains(Model ?? "") ? saved.Model : next[0] });
        return null;
    }

    /// <summary>Uses the Claude Code at this path, or looks for one if it is empty. Returns a problem, if there is one.</summary>
    public string? UseProgram(string? typed)
    {
        var path = Campaigns.Places.Clean(typed ?? "");
        if (path.Length > 0 && !(Path.IsPathFullyQualified(path) && File.Exists(path))) return "There is no program at that path. Give the whole path, with the name of the program at the end.";
        Save(saved with { Program = path.Length == 0 ? null : path });
        Find();
        return null;
    }

    private void Save(Saved next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, overwrite: true);
        saved = next;
    }

    /// <summary>Looks for Claude Code again, such as after it was installed.</summary>
    public string? Find()
    {
        if (saved.Program is { } chosen) return Program = File.Exists(chosen) ? chosen : null;
        var told = config["Claude:Path"] is { Length: > 0 } p ? p : "claude";
        if (Path.IsPathFullyQualified(told)) return Program = File.Exists(told) ? told : null;
        var name = OperatingSystem.IsWindows() && !Path.HasExtension(told) ? told + ".exe" : told;
        return Program = (places ?? Usual()).Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
    }

    private static List<string> Usual()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // A running program keeps the PATH it was started with, so ask Windows for the one that an installer has changed since.
        string?[] paths = OperatingSystem.IsWindows()
            ? [Environment.GetEnvironmentVariable("PATH"), Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User), Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)]
            : [Environment.GetEnvironmentVariable("PATH")];
        // Anthropic's installer keeps its copy new, so that one goes before an older copy from elsewhere.
        return paths.SelectMany(p => (p ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(p => p.Trim('"'))
            // What Windows keeps in WindowsApps only opens an app from its store.
            .Where(p => Path.IsPathFullyQualified(p) && !p.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase))
            .Prepend(Path.Combine(home, ".local", "bin"))
            // An app that was started from its icon on a Mac isn't told about Homebrew's folders.
            .Concat(OperatingSystem.IsWindows() ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links")]
                : OperatingSystem.IsMacOS() ? ["/opt/homebrew/bin", "/usr/local/bin"] : []).ToList();
    }

    /// <summary>How to start Claude Code without a window.</summary>
    internal static ProcessStartInfo Quietly(string program)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        // Set when the app itself is started from a Claude Code session; the child must not inherit them.
        start.Environment.Remove("CLAUDECODE");
        start.Environment.Remove("CLAUDE_CODE_ENTRYPOINT");
        return start;
    }

    /// <summary>Looks for Claude Code and asks it whether somebody is signed in. The app reads nothing else about the account.</summary>
    public async Task<ClaudeState> Check(CancellationToken cancel = default)
    {
        if (Find() is not { } program) return ClaudeState.Missing;
        if (Version.TryParse((await Answer(program, cancel, "--version"))?.Split(' ', '-', '\n')[0].Trim(), out var version) && version < Oldest) return ClaudeState.Old;
        if (version is null) return ClaudeState.Trouble;
        return SignedIn(await Answer(program, cancel, "auth", "status") ?? "") switch { true => ClaudeState.Ready, false => ClaudeState.SignedOut, null => ClaudeState.Trouble };
    }

    /// <summary>What Claude Code prints for a command. Null if it couldn't be started or took too long.</summary>
    private static async Task<string?> Answer(string program, CancellationToken cancel, params string[] args)
    {
        var start = Quietly(program);
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception) { return null; }
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            process.StandardInput.Close();
            _ = process.StandardError.ReadToEndAsync(patience.Token);
            return await process.StandardOutput.ReadToEndAsync(patience.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            cancel.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>What "claude auth status" said. Null if it isn't an answer to that.</summary>
    public static bool? SignedIn(string answer)
    {
        try
        {
            using var doc = JsonDocument.Parse(answer);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("loggedIn", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False ? on.GetBoolean() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>True if the app can open a window for the installer and the sign-in. Elsewhere the GM is shown the commands.</summary>
    public static bool HasWindows => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    /// <summary>Opens a window that runs Anthropic's own installer. It can end the PowerShell it runs in, so it gets one of its own.</summary>
    public static bool Install() => OperatingSystem.IsMacOS() ? Terminal(InstallCommand) : Window($"powershell -NoProfile -ExecutionPolicy Bypass -Command '{InstallCommand}'; {Stay}");

    /// <summary>Opens a window where Claude Code signs the GM in, in their browser.</summary>
    public bool SignIn(bool console) => Program is { } p && (OperatingSystem.IsMacOS() ? Terminal(SignInCommand(p, console, powershell: false)) : Window($"{SignInCommand(p, console)}; {Stay}"));

    public static string SignInCommand(string program, bool console, bool powershell = true) =>
        (powershell ? $"& '{program.Replace("'", "''")}'" : $"'{program.Replace("'", @"'\''")}'") + $" auth login{(console ? " --console" : "")}";

    /// <summary>The window closes when the command has worked, and otherwise stays so the GM can read why it hasn't.</summary>
    private const string Stay = "if ($LASTEXITCODE) { Read-Host 'That did not work. Press Enter to close this window' }";

    /// <summary>
    /// Runs a command in the Mac's Terminal. It opens a .command file by itself, while telling it what to run would need the GM's
    /// permission first. The window stays open afterwards, so the last line says what to do with it.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static bool Terminal(string command)
    {
        var file = Path.Combine(Path.GetTempPath(), $"campaign-loom-{Guid.NewGuid():N}.command");
        try
        {
            using (var made = new FileStream(file, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute }))
                made.Write(System.Text.Encoding.UTF8.GetBytes(TerminalScript(command)));
            using var open = Process.Start("/usr/bin/open", [file]);
            open.WaitForExit();
            return open.ExitCode == 0;
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return false; }
    }

    internal static string TerminalScript(string command) => $"""
        #!/bin/bash
        rm -f "$0"
        cd ~
        clear
        set -o pipefail
        if {command}; then echo; echo 'Done. You can close this window and go back to Campaign Loom.'
        else echo; echo 'That did not work. The reason is above. You can close this window and try again.'; fi

        """.ReplaceLineEndings("\n");

    private static bool Window(string script)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", script }) start.ArgumentList.Add(a);
        try { Process.Start(start)?.Dispose(); return true; }
        catch (Exception e) when (e is Win32Exception or IOException or PlatformNotSupportedException) { return false; }
    }
}
