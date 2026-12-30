using System.Text.Json;
using System.Text.Json.Nodes;

namespace CampaignLoom.Modules.LocalAi;

/// <summary>A model on this PC. Packed is how much it was made smaller, such as Q4_K_M, if the server says. Context is how much it can read and write at once, in tokens, if the server says. Loaded is false if it has to be loaded first. Cramped is true if it was loaded with less room than it should have.</summary>
public sealed record LocalModel(string Name, long? Size = null, int? Context = null, bool Loaded = true, bool Cramped = false, string? Packed = null);

/// <summary>One line of an answer: some of its words, and why it stopped or what went wrong once it has.</summary>
public sealed record LocalPiece(string? Text = null, string? Stop = null, string? Error = null);

/// <summary>A program that runs models on this PC, and how it wants to be asked.</summary>
public abstract class LocalServer
{
    public static readonly IReadOnlyList<LocalServer> All = [new Ollama(), new LmStudio()];

    /// <summary>What local-ai.json calls it.</summary>
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract Uri Usual { get; }
    public abstract string Site { get; }
    /// <summary>How the GM starts it.</summary>
    public abstract string Start { get; }

    /// <summary>Where it lists its models.</summary>
    public abstract string List { get; }
    /// <summary>The models it can answer with on this PC.</summary>
    public abstract IReadOnlyList<LocalModel> Models(JsonNode list);

    /// <summary>How to load a model with enough room, for a server that would give it too little by itself. Null if it loads as it should when it is asked.</summary>
    public virtual (string Address, JsonObject Body)? Load(LocalModel model) => null;

    /// <summary>Where to send a question.</summary>
    public abstract string Ask { get; }
    /// <summary>Models are asked not to think first, because the GM waits for that. BrieflyThink is for one that has to.</summary>
    public abstract JsonObject Question(string model, JsonArray messages, JsonNode? form, bool brieflyThink);
    /// <summary>Reads one line of the answer. Null if there is nothing in it.</summary>
    public abstract LocalPiece? Read(string line);

    /// <summary>How much fits in one question with its answer, in tokens.</summary>
    public virtual int Room(LocalModel model) => model.Context ?? Tokens;
    /// <summary>Fits the longest briefs so far with a conversation, and a 12B model still fits on a 16 GB graphics card with it.</summary>
    public const int Tokens = 16384;
    /// <summary>The longest answer. Keeps a model that repeats itself from going on for ever.</summary>
    public const int Longest = 4096;

    protected static string? Error(JsonNode? node) => node?["error"] is not { } e ? null : e is JsonObject o ? o["message"]?.ToString() ?? o.ToJsonString() : e.ToString();
}

/// <summary>Asked in its own way, because it can't be told the context in the shared one, and then leaves out what doesn't fit.</summary>
public sealed class Ollama : LocalServer
{
    public override string Id => "ollama";
    public override string Name => "Ollama";
    public override Uri Usual { get; } = new("http://127.0.0.1:11434/");
    public override string Site => "https://ollama.com/download";
    public override string Start => "Open Ollama, and it runs in the background.";
    public override string List => "api/tags";
    public override string Ask => "api/chat";

    /// <summary>Leaves out the ones that Ollama passes on to its makers' own computers.</summary>
    public override IReadOnlyList<LocalModel> Models(JsonNode list) => (list["models"]?.AsArray() ?? [])
        .Where(m => string.IsNullOrEmpty((string?)m!["remote_host"]) && string.IsNullOrEmpty((string?)m["remote_model"]))
        .Select(m => new LocalModel((string)m!["name"]!, (long?)m["size"], Packed: (string?)m["details"]?["quantization_level"])).Where(m => !m.Name.EndsWith("cloud", StringComparison.OrdinalIgnoreCase)).ToList();

    public override JsonObject Question(string model, JsonArray messages, JsonNode? form, bool brieflyThink)
    {
        var q = new JsonObject
        {
            ["model"] = model, ["messages"] = messages, ["stream"] = true, ["think"] = brieflyThink ? "low" : false,
            // Say so when something doesn't fit, instead of quietly leaving out the beginning.
            ["truncate"] = false, ["shift"] = false,
            // Loading takes a while, and at the table there can be a long time between two questions.
            ["keep_alive"] = "30m",
            ["options"] = new JsonObject { ["num_ctx"] = Tokens, ["num_predict"] = Longest },
        };
        if (form is not null) q["format"] = form;
        return q;
    }

    public override LocalPiece? Read(string line)
    {
        if (!line.StartsWith('{')) return null;
        var part = JsonNode.Parse(line)!;
        return new((string?)part["message"]?["content"], (bool?)part["done"] == true ? (string?)part["done_reason"] ?? "stop" : null, Error(part));
    }
}

/// <summary>Asked in the way that OpenAI made common.</summary>
public sealed class LmStudio : LocalServer
{
    public override string Id => "lm-studio";
    public override string Name => "LM Studio";
    public override Uri Usual { get; } = new("http://127.0.0.1:1234/");
    public override string Site => "https://lmstudio.ai/download";
    public override string Start => "Start its server on the Developer page in LM Studio. It isn't enough that LM Studio is open.";
    public override string List => "api/v0/models";
    public override string Ask => "v1/chat/completions";

    public override IReadOnlyList<LocalModel> Models(JsonNode list) => (list["data"]?.AsArray() ?? [])
        .Where(m => (string?)m!["type"] is null or "llm" or "vlm")
        .Select(m => new LocalModel((string)m!["id"]!, null, (int?)m["loaded_context_length"], (string?)m["state"] != "not-loaded",
            // Some models can't have as much as the app wants, and then nothing is wrong.
            (int?)m["loaded_context_length"] < Math.Min(Tokens, (int?)m["max_context_length"] ?? Tokens), (string?)m["quantization"])).ToList();

    /// <summary>By itself it gives a model half of this. Loading one that is loaded already would put a second copy in memory.</summary>
    public override (string Address, JsonObject Body)? Load(LocalModel model) =>
        model.Loaded ? null : ("api/v1/models/load", new() { ["model"] = model.Name, ["context_length"] = Tokens });

    public override JsonObject Question(string model, JsonArray messages, JsonNode? form, bool brieflyThink)
    {
        var q = new JsonObject { ["model"] = model, ["messages"] = messages, ["stream"] = true, ["max_tokens"] = Longest, ["reasoning_effort"] = brieflyThink ? "low" : "none" };
        if (form is not null)
            q["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "answer", ["strict"] = true, ["schema"] = form } };
        return q;
    }

    public override LocalPiece? Read(string line)
    {
        // An error can come as an event of its own, with its details on the line after.
        if (!line.StartsWith("data:")) return null;
        var data = line[5..].Trim();
        if (!data.StartsWith('{')) return null;
        var part = JsonNode.Parse(data)!;
        if (Error(part) is { } error) return new(Error: error);
        var choice = part["choices"] is JsonArray { Count: > 0 } c ? c[0] : null;
        return new((string?)choice?["delta"]?["content"], (string?)choice?["finish_reason"]);
    }
}
