using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CampaignLoom.Chat;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace CampaignLoom.Modules.Claude;

/// <summary>
/// Lets Claude Code use the app's lookups. Claude Code only takes tools from an MCP server, so the app is one, for as long as one answer takes.
/// Each answer has an address of its own that nobody can guess, and it stops working once the answer is there.
/// </summary>
public sealed class LookupServer(IServer? server = null) : IHasAddresses
{
    public const string Name = "campaign";
    private readonly ConcurrentDictionary<string, Lookups> open = [];

    /// <summary>A file that tells Claude Code where to look things up. Disposing it ends that.</summary>
    public sealed class Visit(string file, Action end) : IDisposable
    {
        public string File => file;
        public void Dispose()
        {
            end();
            try { System.IO.File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The address in it doesn't work any more. */ }
        }
    }

    /// <summary>Null if this app can't be reached, and then the answer goes without lookups.</summary>
    public Visit? Open(Lookups lookups)
    {
        var address = server?.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault(a => a.StartsWith("http://", StringComparison.Ordinal));
        if (address is null || !int.TryParse(address[(address.LastIndexOf(':') + 1)..].TrimEnd('/'), out var port)) return null;
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        // In a file, because other programs can read what a program is started with.
        var file = Path.GetTempFileName();
        File.WriteAllText(file, new JsonObject
        {
            ["mcpServers"] = new JsonObject { [Name] = new JsonObject { ["type"] = "http", ["url"] = $"http://127.0.0.1:{port}/lookup/{key}", ["alwaysLoad"] = true } },
        }.ToJsonString());
        open[key] = lookups;
        return new(file, () => open.TryRemove(key, out _));
    }

    /// <summary>Answers one MCP message. Null if it needs no answer.</summary>
    public static JsonObject? Answer(Lookups lookups, JsonNode? message)
    {
        if (message is not JsonObject m || m["id"] is not { } id) return null;
        var asked = m["params"];
        JsonObject? result = (m["method"] as JsonValue)?.ToString() switch
        {
            "initialize" => new()
            {
                ["protocolVersion"] = asked?["protocolVersion"]?.DeepClone() ?? "2025-06-18", ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["serverInfo"] = new JsonObject { ["name"] = Name, ["version"] = "1" },
            },
            "ping" => [],
            "tools/list" => new()
            {
                ["tools"] = new JsonArray([.. Lookups.Tools.Select(t => new JsonObject
                {
                    ["name"] = t.Name, ["description"] = t.About, ["inputSchema"] = t.Schema, ["annotations"] = new JsonObject { ["readOnlyHint"] = true },
                })]),
            },
            "tools/call" => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = lookups.Run(asked?["name"]?.ToString() ?? "", asked?["arguments"]) }) },
            _ => null,
        };
        var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone() };
        if (result is not null) answer["result"] = result;
        else answer["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
        return answer;
    }

    public void Map(WebApplication app) => app.MapPost("/lookup/{key}", async (string key, HttpRequest request) =>
    {
        if (!open.TryGetValue(key, out var lookups)) return Results.NotFound();
        try { return Answer(lookups, await JsonNode.ParseAsync(request.Body)) is { } answer ? Results.Text(answer.ToJsonString(), "application/json") : Results.Accepted(); }
        catch (JsonException) { return Results.BadRequest(); }
    });
}
