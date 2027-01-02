using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CampaignLoom.Chat;

namespace CampaignLoom.Modules.Claude;

/// <summary>Claude Code doesn't have the conversation any more. It deletes them after a while.</summary>
public record ChatLost() : ChatFailed("Claude no longer has this conversation. Start a new chat.");

/// <summary>
/// Runs the installed Claude Code for one turn at a time, using whatever sign-in it already has.
/// It gets none of its own tools, so it can only see the brief it is sent and what the app lets it look up, and cannot change files.
/// </summary>
public sealed class ClaudeCode(ClaudeSetup setup, LookupServer? server = null) : IAi
{
    public string Id => FirstAi.Id;
    public string Name => FirstAi.Name;
    public string Label => ClaudeSetup.ModelName(setup.Model);
    public string Title => FirstAi.Name;
    public string Settings => ClaudePage.Address;
    public bool Chosen => setup.Program is not null;
    public bool Offered => Chosen;
    public string? Model => setup.Model ?? "";
    public string Goes => "What you ask goes to Anthropic, under your own Claude account.";
    public IReadOnlyList<AiModel> Mine => [.. setup.Mine.Select(m => new AiModel(m, ClaudeSetup.ModelName(m), m == (setup.UsualModel ?? "") ? "the usual one" : null))];
    public void Use(string model) => setup.UseModel(model == (setup.UsualModel ?? "") ? null : model);

    // Every place that shows a problem with Claude has a link to its settings below it: see ClaudeProblem.
    private const string Missing = "Claude Code wasn't found on this PC.";

    /// <summary>
    /// Sends one message. If the conversation to go on with is gone, a new one starts from what was said before, as this app kept it.
    /// </summary>
    public async IAsyncEnumerable<ChatEvent> Send(ChatQuestion q, [EnumeratorCancellation] CancellationToken cancel)
    {
        // Claude Code keeps the conversation itself, with the last brief it got.
        ChatEvent Keep(ChatEvent e) => e is ChatDone { Kept: { } k } d ? d with { Kept = k with { Brief = q.Brief } } : e;
        if (q.Kept is { By: FirstAi.Id } kept)
        {
            var lost = false;
            await foreach (var e in Send(Prompt(q.Brief, kept.Brief, q.Text), q, kept.Id, cancel))
            {
                if (lost = e is ChatLost) break;
                yield return Keep(e);
            }
            if (!lost) yield break;
        }
        await foreach (var e in Send(Again(q.Brief, q.Before, q.Text), q, null, cancel)) yield return Keep(e);
    }

    private async IAsyncEnumerable<ChatEvent> Send(string prompt, ChatQuestion q, string? resume, [EnumeratorCancellation] CancellationToken cancel)
    {
        var pictures = q.Pictures;
        var utf8 = new UTF8Encoding(false);
        if ((setup.Program ?? setup.Find()) is not { } program) { yield return new ChatFailed(Missing); yield break; }
        var start = ClaudeSetup.Quietly(program);
        start.WorkingDirectory = q.Folder;
        using var visit = q.Lookups is null ? null : server?.Open(q.Lookups);
        start.StandardInputEncoding = start.StandardOutputEncoding = start.StandardErrorEncoding = utf8;
        string[] args = ["-p", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
            "--tools", "", "--strict-mcp-config", "--setting-sources", "",
            .. visit is null ? Array.Empty<string>() : ["--mcp-config", visit.File, "--allowedTools", $"{Tools}*"],
            "--system-prompt", q.Instructions + (visit is null ? "" : Lookups.Instructions)];
        foreach (var a in args) start.ArgumentList.Add(a);
        if (resume is not null) { start.ArgumentList.Add("--resume"); start.ArgumentList.Add(resume); }
        if (pictures.Count > 0) { start.ArgumentList.Add("--input-format"); start.ArgumentList.Add("stream-json"); }
        if (setup.Model is { } model) { start.ArgumentList.Add("--model"); start.ArgumentList.Add(model); }

        // Personal memory would bring back the untracked context this app exists to keep out.
        start.Environment["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1";

        // A proxy for the internet can't reach this PC's own app.
        if (visit is not null) foreach (var name in new[] { "NO_PROXY", "no_proxy" })
            start.Environment[name] = Environment.GetEnvironmentVariable(name) is { Length: > 0 } others ? $"{others},127.0.0.1" : "127.0.0.1";

        using var process = new Process { StartInfo = start };
        string? startError = null;
        try { process.Start(); }
        catch (Win32Exception) { startError = Missing; }
        if (startError is not null) { yield return new ChatFailed(startError); yield break; }

        using var stop = cancel.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.StandardInput.WriteAsync(pictures.Count > 0 ? Seen(prompt, pictures) : prompt);
            process.StandardInput.Close();
        }
        catch (IOException) { /* It exited early; the reason is on stderr or in the result line. */ }

        var finished = false;
        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            if (Parse(line, q.Lookups) is not { } e) continue;
            finished |= e is not (ChatText or ChatLooked);
            yield return e;
        }
        if (cancel.IsCancellationRequested || finished) yield break;
        var detail = (await errors).Trim();
        yield return new ChatFailed(detail.Length > 0 ? detail : "Claude Code stopped without an answer.");
    }

    /// <summary>A message with pictures, as one line in the form Claude Code reads.</summary>
    private static string Seen(string prompt, IReadOnlyList<ChatPicture> pictures) => JsonSerializer.Serialize(new
    {
        type = "user", parent_tool_use_id = (string?)null,
        message = new { role = "user", content = (object[])[.. pictures.Select(p => new { type = "image", source = new { type = "base64", media_type = p.Type, data = Convert.ToBase64String(p.Bytes) } }), new { type = "text", text = prompt }] },
    }) + "\n";

    /// <summary>A message with the brief in front of it, unless Claude already has that brief.</summary>
    private static string Prompt(string brief, string? last, string text) =>
        brief == last ? text : $"<campaign_brief>\n{brief}</campaign_brief>\n\n{text}";

    /// <summary>The first message of a conversation that takes over from one that is gone. Very long ones lose their beginning.</summary>
    private static string Again(string brief, IReadOnlyList<ChatMessage> before, string text)
    {
        const int most = 60_000;
        var said = string.Join("\n\n", before.Select(m => $"{(m.Role == "gm" ? "GM" : "You")}: {m.Text}"));
        if (said.Length > most) said = "…" + said[^most..];
        return Prompt(brief, null, said.Length == 0 ? text : $"<earlier_conversation>\n{said}\n</earlier_conversation>\n\n{text}");
    }

    /// <summary>What the names of the app's own tools start with in Claude Code.</summary>
    private const string Tools = $"mcp__{LookupServer.Name}__";

    public static ChatEvent? Parse(string line, Lookups? lookups = null)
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
            case "assistant" when lookups is not null:
                var parts = JsonNode.Parse(line)?["message"]?["content"] as JsonArray ?? [];
                var looked = parts.Where(p => p?["type"]?.ToString() == "tool_use" && p["name"]?.ToString().StartsWith(Tools, StringComparison.Ordinal) == true)
                    .Select(p => lookups.Say(p!["name"]!.ToString()[Tools.Length..], p["input"])).ToList();
                return looked.Count == 0 ? null : new ChatLooked(string.Join(", ", looked));
            case "result":
                var message = root.TryGetProperty("result", out var r) ? r.GetString() ?? "" : "";
                if (root.TryGetProperty("errors", out var errors) && errors.ToString().Contains("No conversation found")) return new ChatLost();
                if (root.TryGetProperty("is_error", out var bad) && bad.GetBoolean())
                    return new ChatFailed(message.Contains("not_found_error") && message.Contains("model")
                        ? "The Claude model you chose isn't available. Choose another one, or update Claude Code."
                        : message.Contains("/login") || message.Contains("authentication")
                        ? "Claude Code is signed out. Sign in, then try again."
                        : message.Length > 0 ? message : "Claude Code reported an error.");
                return new ChatDone(message, new(FirstAi.Id, root.GetProperty("session_id").GetString()!, null));
            default: return null;
        }
    }
}
