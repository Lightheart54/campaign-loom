#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
// Asks a running llama-server the prompts in cases.json, as run.cs does through Ollama, and writes results/llama-<model>.json.
// Start llama-server first; it serves one model. This reads no campaign folder.
// With --form, the server holds the answers that carry suggestions to the forms in forms.json, and the results end in "-form".
// Usage: dotnet run run-llama.cs -- [--form] <port> <model> [<bytes in all> <bytes on the graphics card>]
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

const int rounds = 2;
var plain = args.Where(a => a != "--form").ToArray();
var server = $"http://127.0.0.1:{plain[0]}";
var model = plain[1];
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
var cases = JsonNode.Parse(File.ReadAllText("cases.json"))!.AsArray();
var forms = args.Contains("--form") ? JsonNode.Parse(File.ReadAllText("forms.json"))!.AsObject() : null;
Directory.CreateDirectory("results");

var answers = new JsonArray();
var warm = await Ask("Answer in one word.", "Say ready.", 0, null);
if (warm["error"] is { } wrong) { Console.WriteLine($"{model}: {wrong}"); return 1; }
for (var round = 1; round <= rounds; round++)
    foreach (var c in cases)
    {
        var form = forms?[(string)c!["step"]!];
        if (forms is not null && form is null) continue;
        var system = (string)c!["system"]!;
        if (form is not null) system += "\n\nHere the whole answer is one JSON object instead: `reply` has what you say to the GM, and `propose` has what the block would hold.";
        var a = await Ask(system, (string)c["user"]!, round, form);
        a["name"] = (string)c["name"]!;
        a["round"] = round;
        answers.Add(a);
        Console.WriteLine($"{model} {round} {a["name"]}: {a["seconds"]}s, first words {a["first"]}s, {a["perSecond"]} tokens/s, {a["stop"] ?? a["error"]}");
        var all = new JsonObject { ["model"] = model, ["size"] = plain.Length > 2 ? long.Parse(plain[2]) : null, ["onGraphicsCard"] = plain.Length > 3 ? long.Parse(plain[3]) : null, ["answers"] = answers.DeepClone() };
        File.WriteAllText(Path.Combine("results", "llama-" + model.Replace(':', '-').Replace('/', '-') + (forms is null ? "" : "-form") + ".json"), all.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }
return 0;

async Task<JsonObject> Ask(string system, string user, int seed, JsonNode? form)
{
    // gpt-oss can't leave thinking out.
    var low = model.StartsWith("gpt-oss");
    var body = new JsonObject
    {
        ["model"] = model, ["stream"] = true, ["max_tokens"] = 4000, ["temperature"] = 0.7, ["seed"] = seed,
        ["chat_template_kwargs"] = low ? new JsonObject { ["reasoning_effort"] = "low" } : new JsonObject { ["enable_thinking"] = false },
        ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = user }),
    };
    if (form is not null) body["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "answer", ["strict"] = true, ["schema"] = form.DeepClone() } };
    var time = Stopwatch.StartNew();
    try
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{server}/v1/chat/completions") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) return new JsonObject { ["error"] = await response.Content.ReadAsStringAsync() };
        using var lines = new StreamReader(await response.Content.ReadAsStreamAsync());
        var text = new StringBuilder();
        double? first = null;
        string? stop = null;
        JsonNode? timings = null;
        while (await lines.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("error:")) return new JsonObject { ["error"] = line };
            if (!line.StartsWith("data: ") || line == "data: [DONE]") continue;
            var part = JsonNode.Parse(line[6..])!;
            if (part["error"] is { } error) return new JsonObject { ["error"] = error.ToJsonString() };
            timings = part["timings"] ?? timings;
            if (part["choices"] is not JsonArray { Count: > 0 } choices) continue;
            if ((string?)choices[0]!["delta"]?["content"] is { Length: > 0 } words) { first ??= time.Elapsed.TotalSeconds; text.Append(words); }
            stop = (string?)choices[0]!["finish_reason"] ?? stop;
        }
        if (stop is null) return new JsonObject { ["error"] = "It stopped without an answer." };
        return new JsonObject
        {
            ["answer"] = text.ToString(), ["seconds"] = Math.Round(time.Elapsed.TotalSeconds, 1), ["first"] = first is { } f ? Math.Round(f, 1) : null,
            ["perSecond"] = timings is null ? null : Math.Round((double)timings["predicted_per_second"]!, 1), ["read"] = (int?)timings?["prompt_n"], ["cached"] = (int?)timings?["cache_n"],
            ["readPerSecond"] = timings is null ? null : Math.Round((double)timings["prompt_per_second"]!, 1),
            ["wrote"] = (int?)timings?["predicted_n"], ["stop"] = stop, ["thinking"] = low ? "low" : false,
        };
    }
    catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException) { return new JsonObject { ["error"] = e.Message }; }
}
