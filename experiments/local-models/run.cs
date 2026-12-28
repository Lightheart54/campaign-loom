#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
// Asks local models the prompts in cases.json through Ollama, and writes what they answered and how fast to results/.
// The prompts were built by the app from the example campaign. This reads no campaign folder.
// With --form, Ollama holds the answers that carry suggestions to the forms in forms.json, and the results end in "-form".
// Usage: dotnet run run.cs -- [--form] <model> [<model> ...]
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

const string server = "http://localhost:11434";
const int rounds = 2;
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
var cases = JsonNode.Parse(File.ReadAllText("cases.json"))!.AsArray();
var forms = args.Contains("--form") ? JsonNode.Parse(File.ReadAllText("forms.json"))!.AsObject() : null;
Directory.CreateDirectory("results");

foreach (var model in args.Where(a => a != "--form"))
{
    var answers = new JsonArray();
    // Loading the model isn't part of what the first answer took.
    Console.WriteLine($"{model}: loading");
    var warm = await Ask(model, "Answer in one word.", "Say ready.", 0, null, null);
    if (warm["error"] is { } wrong) { Console.WriteLine($"{model}: {wrong}"); continue; }
    var loaded = JsonNode.Parse(await http.GetStringAsync($"{server}/api/ps"))!["models"]!.AsArray().FirstOrDefault(m => (string?)m!["name"] == model);
    for (var round = 1; round <= rounds; round++)
        foreach (var c in cases)
        {
            var form = forms?[(string)c!["step"]!];
            if (forms is not null && form is null) continue;
            var system = (string)c!["system"]!;
            if (form is not null) system += "\n\nHere the whole answer is one JSON object instead: `reply` has what you say to the GM, and `propose` has what the block would hold.";
            var a = await Ask(model, system, (string)c["user"]!, round, null, form);
            a["name"] = (string)c["name"]!;
            a["round"] = round;
            answers.Add(a);
            Console.WriteLine($"{model} {round} {a["name"]}: {a["seconds"]}s, first words {a["first"]}s, {a["perSecond"]} tokens/s, {a["stop"] ?? a["error"]}");
            var all = new JsonObject { ["model"] = model, ["size"] = loaded?["size"]?.DeepClone(), ["onGraphicsCard"] = loaded?["size_vram"]?.DeepClone(), ["answers"] = answers.DeepClone() };
            File.WriteAllText(Path.Combine("results", model.Replace(':', '-').Replace('/', '-') + (forms is null ? "" : "-form") + ".json"), all.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
}

async Task<JsonObject> Ask(string model, string system, string user, int seed, JsonNode? think, JsonNode? form)
{
    var body = new JsonObject
    {
        ["model"] = model, ["stream"] = true, ["think"] = think?.DeepClone() ?? false,
        ["options"] = new JsonObject { ["num_ctx"] = 16384, ["num_predict"] = 4000, ["temperature"] = 0.7, ["seed"] = seed },
        ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = user }),
    };
    if (form is not null) body["format"] = form.DeepClone();
    var time = Stopwatch.StartNew();
    try
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{server}/api/chat") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            // Some models can't leave thinking out.
            return think is null && error.Contains("think", StringComparison.OrdinalIgnoreCase) ? await Ask(model, system, user, seed, "low", form) : new JsonObject { ["error"] = error };
        }
        using var lines = new StreamReader(await response.Content.ReadAsStreamAsync());
        var text = new StringBuilder();
        double? first = null;
        while (await lines.ReadLineAsync() is { } line)
        {
            var part = JsonNode.Parse(line)!;
            if (part["error"] is { } error) return new JsonObject { ["error"] = error.ToString() };
            if ((string?)part["message"]?["content"] is { Length: > 0 } words) { first ??= time.Elapsed.TotalSeconds; text.Append(words); }
            if ((bool?)part["done"] != true) continue;
            return new JsonObject
            {
                ["answer"] = text.ToString(), ["seconds"] = Math.Round(time.Elapsed.TotalSeconds, 1), ["first"] = first is { } f ? Math.Round(f, 1) : null,
                ["perSecond"] = Math.Round((double)part["eval_count"]! / Math.Max(1, (double)part["eval_duration"]!) * 1e9, 1), ["read"] = (int?)part["prompt_eval_count"],
                ["wrote"] = (int?)part["eval_count"], ["stop"] = (string?)part["done_reason"], ["thinking"] = think?.DeepClone() ?? false,
            };
        }
        return new JsonObject { ["error"] = "It stopped without an answer." };
    }
    catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException) { return new JsonObject { ["error"] = e.Message }; }
}
