using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace CampaignLoom.Chat;

public abstract record ChatEvent;
public record ChatText(string Text) : ChatEvent;
public record ChatDone(string SessionId, string Text) : ChatEvent;
public record ChatFailed(string Message) : ChatEvent;
/// <summary>Claude Code doesn't have the conversation any more. It deletes them after a while.</summary>
public record ChatLost() : ChatFailed("Claude no longer has this conversation. Start a new chat.");

/// <summary>
/// Runs the installed Claude Code for one turn at a time, using whatever sign-in it already has.
/// It gets no tools, so it can only see the brief it is sent and cannot change files.
/// </summary>
public class ClaudeCode(IConfiguration config)
{
    /// <summary>
    /// Sends one message. If the conversation to go on with is gone, a new one starts from what was said before, as this app kept it.
    /// </summary>
    public async IAsyncEnumerable<ChatEvent> Send(string text, string brief, ChatLog chat, IReadOnlyList<ChatMessage> before, string instructions,
        string folder, [EnumeratorCancellation] CancellationToken cancel)
    {
        // A campaign that was opened from a copy has the messages, but no conversation of its own yet.
        var lost = chat.SessionId is null && before.Count > 0;
        if (!lost)
            await foreach (var e in Send(Prompt(brief, chat.LastBrief, text), instructions, folder, chat.SessionId, cancel))
            {
                if (lost = e is ChatLost) break;
                yield return e;
            }
        if (!lost) yield break;
        await foreach (var e in Send(Again(brief, before, text), instructions, folder, null, cancel)) yield return e;
    }

    public async IAsyncEnumerable<ChatEvent> Send(string prompt, string instructions, string folder,
        string? resume, [EnumeratorCancellation] CancellationToken cancel)
    {
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo(config["Claude:Path"] is { Length: > 0 } p ? p : "claude")
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
            UseShellExecute = false, CreateNoWindow = true,
        };
        string[] args = ["-p", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
            "--tools", "", "--strict-mcp-config", "--setting-sources", "", "--system-prompt", instructions];
        foreach (var a in args) start.ArgumentList.Add(a);
        if (resume is not null) { start.ArgumentList.Add("--resume"); start.ArgumentList.Add(resume); }
        if (config["Claude:Model"] is { Length: > 0 } model) { start.ArgumentList.Add("--model"); start.ArgumentList.Add(model); }

        // Set when the app itself is started from a Claude Code session; the child must not inherit them.
        start.Environment.Remove("CLAUDECODE");
        start.Environment.Remove("CLAUDE_CODE_ENTRYPOINT");
        // Personal memory would bring back the untracked context this app exists to keep out.
        start.Environment["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1";

        using var process = new Process { StartInfo = start };
        string? startError = null;
        try { process.Start(); }
        catch (Win32Exception) { startError = "Claude Code was not found. Install it, or set Claude:Path in appsettings.json."; }
        if (startError is not null) { yield return new ChatFailed(startError); yield break; }

        using var stop = cancel.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.StandardInput.WriteAsync(prompt);
            process.StandardInput.Close();
        }
        catch (IOException) { /* It exited early; the reason is on stderr or in the result line. */ }

        var finished = false;
        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            if (Parse(line) is not { } e) continue;
            finished |= e is not ChatText;
            yield return e;
        }
        if (cancel.IsCancellationRequested || finished) yield break;
        var detail = (await errors).Trim();
        yield return new ChatFailed(detail.Length > 0 ? detail : "Claude Code stopped without an answer.");
    }

    /// <summary>One question outside any conversation. Gives the whole answer, or what went wrong.</summary>
    public async Task<(string? Text, string? Error)> Ask(string prompt, string instructions, string folder, CancellationToken cancel)
    {
        await foreach (var e in Send(prompt, instructions, folder, null, cancel))
            switch (e)
            {
                case ChatDone d: return (d.Text, null);
                case ChatFailed f: return (null, f.Message);
            }
        return (null, null);
    }

    /// <summary>A message with the brief in front of it, unless Claude already has that brief.</summary>
    public static string Prompt(string brief, string? last, string text) =>
        brief == last ? text : $"<campaign_brief>\n{brief}</campaign_brief>\n\n{text}";

    /// <summary>The first message of a conversation that takes over from one that is gone. Very long ones lose their beginning.</summary>
    public static string Again(string brief, IReadOnlyList<ChatMessage> before, string text)
    {
        const int most = 60_000;
        var said = string.Join("\n\n", before.Select(m => $"{(m.Role == "gm" ? "GM" : "You")}: {m.Text}"));
        if (said.Length > most) said = "…" + said[^most..];
        return Prompt(brief, null, said.Length == 0 ? text : $"<earlier_conversation>\n{said}\n</earlier_conversation>\n\n{text}");
    }

    public static ChatEvent? Parse(string line)
    {
        if (!line.StartsWith('{')) return null;
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "stream_event":
                return root.GetProperty("event") is var e
                    && e.TryGetProperty("delta", out var delta)
                    && delta.TryGetProperty("text", out var text)
                    ? new ChatText(text.GetString() ?? "") : null;
            case "result":
                var message = root.TryGetProperty("result", out var r) ? r.GetString() ?? "" : "";
                if (root.TryGetProperty("errors", out var errors) && errors.ToString().Contains("No conversation found")) return new ChatLost();
                if (root.TryGetProperty("is_error", out var bad) && bad.GetBoolean())
                    return new ChatFailed(message.Contains("not_found_error") && message.Contains("model")
                        ? "This Claude model isn't available. Change Claude:Model in appsettings.json, then restart the app."
                        : message.Contains("/login") || message.Contains("authentication")
                        ? "Claude Code is signed out. Run claude in a terminal, type /login, then try again."
                        : message.Length > 0 ? message : "Claude Code reported an error.");
                return new ChatDone(root.GetProperty("session_id").GetString()!, message);
            default: return null;
        }
    }
}
