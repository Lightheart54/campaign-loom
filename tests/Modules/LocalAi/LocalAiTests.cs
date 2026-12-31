using System.Net;
using System.Text.Json.Nodes;
using CampaignLoom.Chat;
using CampaignLoom.Modules;
using CampaignLoom.Modules.LocalAi;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CampaignLoom.Tests.Modules.LocalAi;

public sealed class LocalAiTests : IDisposable
{
    private const string OllamaList = """{"models":[{"name":"gemma4:12b","size":8000000000},{"name":"big:latest","size":1,"remote_host":"https://ollama.com:443"},{"name":"other:120b-cloud","size":1}]}""";
    private const string StudioList = """{"data":[{"id":"gemma","type":"llm","state":"loaded","loaded_context_length":8192},{"id":"embed","type":"embeddings"}]}""";
    private const string Form = """{"type":"object"}""";

    /// <summary>Answers for both servers, and keeps what it was asked.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public readonly List<(Uri Address, JsonNode Body)> Asked = [];
        public string List = OllamaList;
        public Queue<(HttpStatusCode Code, string Text)> Answers = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (request.Method == HttpMethod.Get) return new(HttpStatusCode.OK) { Content = new StringContent(List) };
            Asked.Add((request.RequestUri!, JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancel))!));
            var (code, text) = Answers.Dequeue();
            return new(code) { Content = new StringContent(text) };
        }
    }

    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private readonly FakeServer server = new();
    private readonly LocalAiSetup setup;
    private readonly LocalAnswers answers;
    private static readonly LocalServer Ollama = LocalServer.All[0], Studio = LocalServer.All[1];

    public LocalAiTests()
    {
        setup = new(root);
        setup.Choose(Ollama, "gemma4:12b");
        answers = new(setup, new HttpClient(server));
    }

    public void Dispose() => Directory.Delete(root, true);

    private async Task<List<ChatEvent>> Send(ChatQuestion q)
    {
        var said = new List<ChatEvent>();
        await foreach (var e in answers.Send(q, default)) said.Add(e);
        return said;
    }

    private void Says(string text, HttpStatusCode code = HttpStatusCode.OK) => server.Answers.Enqueue((code, text));

    [Fact]
    public async Task Ollama_gets_the_whole_conversation_and_enough_context()
    {
        Says("""
            {"message":{"content":"Per"},"done":false}
            {"message":{"content":"haps."},"done":false}
            {"message":{"content":""},"done":true,"done_reason":"stop"}
            """);
        var said = await Send(new("Be brief.", "The brief\n", "Why?") { Before = [new("gm", "Who?"), new("claude", "Cass.")], Kept = new(FirstAi.Id, "x", null) });
        Assert.Equal([new ChatText("Per"), new ChatText("haps."), new ChatDone("Perhaps.", By: "Gemma 4 12B")], said);
        var (address, body) = Assert.Single(server.Asked);
        Assert.Equal("http://127.0.0.1:11434/api/chat", address.ToString());
        Assert.Equal(["system: Be brief.", "user: Who?", "assistant: Cass.", "user: <campaign_brief>\nThe brief\n</campaign_brief>\n\nWhy?"],
            body["messages"]!.AsArray().Select(m => $"{m!["role"]}: {m["content"]}"));
        Assert.Equal((16384, false, false), ((int)body["options"]!["num_ctx"]!, (bool)body["truncate"]!, (bool)body["think"]!));
        Assert.Null(body["format"]);
    }

    private static string Line(string content) => new JsonObject { ["message"] = new JsonObject { ["content"] = content }, ["done"] = true, ["done_reason"] = "stop" }.ToJsonString();

    [Fact]
    public async Task The_reply_comes_first_and_the_block_is_asked_for_after_it_and_held_to_the_form()
    {
        setup.Choose(Studio, "gemma");
        server.List = StudioList;
        Says("""
            data: {"choices":[{"delta":{"role":"assistant"}}]}

            data: {"choices":[{"delta":{"content":"Two "}}]}

            data: {"choices":[{"delta":{"content":"ideas.\n\n```propose\n[wrong]\n```\n\n```propose\n[too]\n```"}}]}

            data: {"choices":[{"delta":{"content":" And more that nobody waits for."}}]}

            data: {"choices":[{"delta":{},"finish_reason":"stop"}]}

            data: [DONE]
            """);
        Says("""
            data: {"choices":[{"delta":{"content":"{\"propose\":[{\"text\":\"It rang ```twice```.\",\"thread\":null}]}"},"finish_reason":"stop"}]}
            """);
        var said = await Send(new("Help.", "", "Ideas?") { Form = Form });
        Assert.DoesNotContain("nobody waits", string.Concat(said.OfType<ChatText>().Select(t => t.Text)));
        var (text, items) = Proposals.Split(Assert.IsType<ChatDone>(said[^1]).Text);
        Assert.Equal(("Two ideas.", new Proposal("It rang ```twice```.", null)), (text, Assert.Single(items)));
        Assert.All(server.Asked, a => Assert.Equal("http://127.0.0.1:1234/v1/chat/completions", a.Address.ToString()));
        Assert.Null(server.Asked[0].Body["response_format"]);
        Assert.Equal("object", (string?)server.Asked[1].Body["response_format"]!["json_schema"]!["schema"]!["type"]);
        Assert.Equal(["system", "user", "assistant", "user"], server.Asked[1].Body["messages"]!.AsArray().Select(m => (string?)m!["role"]));
        Assert.Equal("Two ideas.", (string?)server.Asked[1].Body["messages"]![2]!["content"]);
    }

    [Theory]
    [InlineData("[{\"text\":\"It rang.\",\"thread\":null}]", "Here is my suggestion.")]
    [InlineData("[]", null), InlineData("null", null)]
    public async Task A_model_that_writes_only_the_block_still_says_something(string block, string? shown)
    {
        Says(Line("```propose\n[]\n```"));
        Says(Line($"{{\"propose\":{block}}}"));
        var last = (await Send(new("Help.", "", "Write it up.") { Form = Form }))[^1];
        if (shown is null) Assert.Contains("without an answer", Assert.IsType<ChatFailed>(last).Message);
        else Assert.Equal(shown, Proposals.Split(Assert.IsType<ChatDone>(last).Text).Text);
    }

    [Fact]
    public async Task When_only_the_block_is_used_it_is_the_only_question()
    {
        Says(Line("""{"propose":[]}"""));
        Assert.Equal("[]", Proposals.Cut(Assert.IsType<ChatDone>(Assert.Single(await Send(new("", "", "What fits?") { Form = Form, OnlyBlock = true }))).Text).Block?.Trim());
        Assert.NotNull(Assert.Single(server.Asked).Body["format"]);
        Says(Line("I would rather not."));
        Assert.Contains("couldn't be read", Assert.IsType<ChatFailed>(Assert.Single(await Send(new("", "", "What fits?") { Form = Form, OnlyBlock = true }))).Message);
    }

    [Theory]
    [InlineData("I would rather not.")]
    [InlineData("""{"propose":null}""")]
    public async Task A_reply_stays_when_there_is_no_block(string second)
    {
        Says(Line("Who rang it?"));
        Says(Line(second));
        Assert.Equal(new ChatDone("Who rang it?", By: "Gemma 4 12B"), (await Send(new("", "", "Well?") { Form = Form }))[^1]);
    }

    [Fact]
    public async Task LM_Studio_loads_a_model_with_enough_room_but_never_twice()
    {
        setup.Choose(Studio, "gemma");
        const string answer = "data: {\"choices\":[{\"delta\":{\"content\":\"Yes.\"},\"finish_reason\":\"stop\"}]}";
        server.List = StudioList;
        Says(answer);
        await Send(new("", "", "Well?"));
        Assert.Equal("none", (string?)Assert.Single(server.Asked).Body["reasoning_effort"]);

        server.List = """{"data":[{"id":"gemma","type":"llm","state":"not-loaded"}]}""";
        Says("""{"status":"loaded"}""");
        Says(answer);
        Assert.IsType<ChatDone>((await Send(new("", "", "Well?")))[^1]);
        Assert.Equal(["/v1/chat/completions", "/api/v1/models/load", "/v1/chat/completions"], server.Asked.Select(a => a.Address.AbsolutePath));
        Assert.Equal(("gemma", 16384), ((string?)server.Asked[1].Body["model"], (int)server.Asked[1].Body["context_length"]!));

        // A version from before that address loads it by itself.
        Says("", HttpStatusCode.NotFound);
        Says(answer);
        Assert.IsType<ChatDone>((await Send(new("", "", "Well?")))[^1]);
        Says("""{"error":{"message":"Not enough memory"}}""", HttpStatusCode.InternalServerError);
        Assert.Contains("Not enough memory", Assert.IsType<ChatFailed>(Assert.Single(await Send(new("", "", "Well?")))).Message);
    }

    [Theory]
    [InlineData(""" "state":"loaded","loaded_context_length":8192,"max_context_length":131072 """, true)]
    [InlineData(""" "state":"loaded","loaded_context_length":8192 """, true)]
    [InlineData(""" "state":"loaded","loaded_context_length":16384,"max_context_length":131072 """, false)]
    [InlineData(""" "state":"loaded","loaded_context_length":8192,"max_context_length":8192 """, false)]
    [InlineData(""" "state":"not-loaded","max_context_length":131072 """, false)]
    public void LM_Studio_says_when_a_model_was_loaded_with_too_little_room(string model, bool cramped) =>
        Assert.Equal(cramped, Assert.Single(Studio.Models(JsonNode.Parse($$"""{"data":[{"id":"gemma","type":"llm",{{model}}}]}""")!)).Cramped);

    [Fact]
    public async Task A_model_that_has_to_think_is_asked_to_do_little_of_it()
    {
        Says("""{"error":"think value false is not supported for this model"}""", HttpStatusCode.BadRequest);
        Says("""{"message":{"content":"Yes."},"done":true,"done_reason":"stop"}""");
        Assert.Equal(new ChatDone("Yes.", By: "Gemma 4 12B"), (await Send(new("", "", "Well?")))[^1]);
        Assert.Equal("low", (string?)server.Asked[1].Body["think"]);
    }

    [Theory]
    [InlineData("""{"error":"prompt exceeds the available context size"}""", HttpStatusCode.BadRequest, "more than Gemma 4 12B can read")]
    [InlineData("""{"error":{"message":"No memory left"}}""", HttpStatusCode.InternalServerError, "couldn't answer: No memory left")]
    [InlineData("""{"error":"Engine protocol predict request returned 400: {\"error\":{\"message\":\"request (36031 tokens) exceeds the available context size\"}}"}""", HttpStatusCode.BadRequest, "more than Gemma 4 12B can read")]
    [InlineData("""{"error":"Engine protocol predict stream returned an error: {\"code\":500,\"message\":\"Compute error.\"}"}""", HttpStatusCode.BadRequest, "turn off the older one")]
    [InlineData("""{"error":"It broke"}""", HttpStatusCode.OK, "couldn't answer: It broke")]
    [InlineData("""{"message":{"content":"And then"},"done":true,"done_reason":"length"}""", HttpStatusCode.OK, "cut off")]
    [InlineData("""{"message":{"content":"And then"},"done":false}""", HttpStatusCode.OK, "without an answer")]
    public async Task Problems_are_said_plainly(string answer, HttpStatusCode code, string expected)
    {
        Says(answer, code);
        Assert.Contains(expected, Assert.IsType<ChatFailed>((await Send(new("", "", "Well?")))[^1]).Message);
    }

    [Fact]
    public async Task Nothing_is_sent_to_a_model_that_is_not_on_this_pc()
    {
        Assert.Equal("gemma4:12b", Assert.Single((await answers.Models(Ollama, default))!).Name);
        foreach (var name in new[] { "big:latest", "other:120b-cloud", "gone" })
        {
            setup.Choose(Ollama, name);
            Assert.Contains("Choose another model", Assert.IsType<ChatFailed>(Assert.Single(await Send(new("", "", "Secret")))).Message);
        }
        Assert.Empty(server.Asked);
    }

    [Fact]
    public async Task Says_when_the_server_is_not_running()
    {
        setup.UseAddress(Ollama, "localhost:1");
        await foreach (var e in new LocalAnswers(setup, LocalAnswers.Direct()).Send(new("", "", "Hello"), default))
            Assert.Contains("Ollama isn't answering", Assert.IsType<ChatFailed>(e).Message);
    }

    [Theory]
    [InlineData("localhost:1235", "http://127.0.0.1:1235/")]
    [InlineData("http://127.0.0.1:99/v1", "http://127.0.0.1:99/")]
    [InlineData("http://[::1]:99", "http://[::1]:99/")]
    [InlineData("http://192.168.1.5:11434", null)]
    [InlineData("https://example.com", null)]
    [InlineData("http://localhost.example.com", null)]
    [InlineData("nonsense value", null)]
    public void Only_an_address_on_this_pc_is_used(string typed, string? expected) => Assert.Equal(expected, LocalAiSetup.Local(typed)?.ToString());

    [Fact]
    public void An_address_from_elsewhere_in_the_file_is_not_used()
    {
        File.WriteAllText(Path.Combine(root, "local-ai.json"), """{"Use":true,"Server":"ollama","Model":"m","Addresses":{"ollama":"http://example.com"}}""");
        Assert.Equal(Ollama.Usual, new LocalAiSetup(root).Address(Ollama));
        Assert.NotNull(setup.UseAddress(Ollama, "http://example.com"));
    }

    [Fact]
    public void A_long_conversation_loses_its_beginning_and_starts_with_the_gm()
    {
        var before = Enumerable.Range(1, 40).Select(n => new ChatMessage(n % 2 == 1 ? "gm" : "claude", $"{n} " + new string('x', 2000))).ToList();
        var said = LocalAnswers.Messages(new("Help.", "", "Now?") { Before = before }, 16384);
        Assert.InRange(said.Count, 8, 30);
        Assert.Equal("user", (string?)said[1]!["role"]);
        Assert.StartsWith("40 ", (string?)said[^2]!["content"]);
    }

    [Fact]
    public void The_models_the_gm_picked_can_be_chosen_while_the_module_is_on()
    {
        var features = new Features(root, new ConfigurationBuilder().Build());
        var ai = new ChosenAi(features, [answers]);
        Assert.Equal((false, "/ai"), (ai.On, ai.Settings));
        features.Use(features.Modules.OfType<LocalAiModule>().Single(), true);
        Assert.Equal((true, "/local-ai"), (ai.On, ai.Settings));
        Assert.Equal(["ollama/gemma4:12b"], answers.Mine.Select(m => m.Id));
        // A name can have a / of its own.
        ai.Choose(answers.Id, "lm-studio/google/gemma-3");
        Assert.Equal(("lm-studio", "google/gemma-3"), (new LocalAiSetup(root).Server!.Id, new LocalAiSetup(root).Model));
    }

    [Theory]
    [InlineData("gemma4:12b", "Gemma 4 12B")]
    [InlineData("google/gemma-4-12b-it", "Gemma 4 12B")]
    [InlineData("qwen3.5:9b", "Qwen 3.5 9B")]
    [InlineData("gpt-oss:20b", "GPT oss 20B")]
    [InlineData("hf.co/unsloth/Mistral-Small-24B-GGUF:Q4_K_M", "Mistral Small 24B")]
    [InlineData("q08:latest", "Q08")]
    [InlineData(":", ":")]
    [InlineData("gemma-4-e4b@q8_0", "Gemma 4 E4B")]
    public void A_model_is_named_with_its_size(string model, string expected) => Assert.Equal(expected, LocalAiSetup.Sized(model));

    [Fact]
    public void Models_that_differ_only_in_part_are_told_apart()
    {
        string[] Names(params (LocalServer, LocalModel)[] all) => [.. LocalAiSetup.Names(all).Values];
        Assert.Equal(["Gemma 4 12B", "Gemma 4 4B"], Names((Studio, new("gemma-4-12b", Packed: "Q4_K_M")), (Ollama, new("gemma4:4b", Packed: "Q4_K_M"))));
        Assert.Equal(["Gemma 4 12B Q4", "Gemma 4 12B Q8"], Names((Studio, new("gemma-4-12b", Packed: "Q4_K_M")), (Studio, new("gemma-4-12b@q8_0", Packed: "Q4_K_M"))));
        Assert.Equal(["Gemma 4 12B Q4_K_M", "Gemma 4 12B Q4_K_S"], Names((Studio, new("gemma-4-12b@q4_k_m")), (Studio, new("gemma-4-12b@q4_k_s"))));
        Assert.Equal(["Gemma 4 12B, LM Studio", "Gemma 4 12B, Ollama"], Names((Studio, new("gemma-4-12b", Packed: "Q4_K_M")), (Ollama, new("gemma4:12b", Packed: "Q4_K_M"))));
        Assert.Equal(["google/gemma-4-12b", "other/gemma-4-12b-loud"], Names((Studio, new("google/gemma-4-12b")), (Studio, new("other/gemma-4-12b-loud"))));
    }

    [Fact]
    public async Task The_chats_offer_only_the_models_the_gm_picked_without_asking_a_server()
    {
        // A file from before several could be picked has only the one that answered.
        File.WriteAllText(Path.Combine(root, "local-ai.json"), """{"Server":"ollama","Model":"gemma4:12b","Addresses":null,"Name":"Gemma"}""");
        var mine = new LocalAiSetup(root);
        Assert.Equal(["gemma4:12b"], mine.Mine.Select(m => m.Model.Name));
        Assert.Equal("Gemma 4 12B", mine.Name);

        mine.Learn(Ollama, [new("gemma4:12b", Packed: "Q4_K_M"), new("qwen3.5:9b")]);
        mine.Add(Studio, new("gemma-4-12b@q8_0"));
        // It has a longer name now that there is another like it.
        Assert.Equal(("gemma4:12b", "Gemma 4 12B Q4"), (mine.Model, mine.Name));
        var chats = new LocalAnswers(new LocalAiSetup(root), new HttpClient(new Unreachable()));
        Assert.Equal([("ollama/gemma4:12b", "Gemma 4 12B Q4"), ("lm-studio/gemma-4-12b@q8_0", "Gemma 4 12B Q8")], chats.Mine.Select(m => (m.Id, m.Name)));

        // They stay while the server is off. Taking out the one that answers leaves the next.
        Assert.Null(await chats.Models(Ollama, default));
        Assert.Equal(2, chats.Mine.Count);
        mine.Remove(Ollama, "gemma4:12b");
        Assert.Equal(("gemma-4-12b@q8_0", "Gemma 4 12B"), (new LocalAiSetup(root).Model, new LocalAiSetup(root).Name));
        mine.Remove(Studio, "gemma-4-12b@q8_0");
        Assert.False(new LocalAiSetup(root).Ready);
        Assert.Empty(new LocalAiSetup(root).Mine);
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => throw new HttpRequestException("off");
    }

    [Fact]
    public async Task Questions_to_this_pc_take_turns()
    {
        Says(Line("One."));
        Says(Line("Two."));
        await using var first = answers.Send(new("", "", "1"), default).GetAsyncEnumerator();
        Assert.True(await first.MoveNextAsync());
        var second = Send(new("", "", "2"));
        await Task.Delay(100);
        Assert.False(second.IsCompleted);
        Assert.Single(server.Asked);
        while (await first.MoveNextAsync()) { }
        Assert.Equal("Two.", Assert.IsType<ChatDone>((await second)[^1]).Text);
    }

    /// <summary>A step whose instructions show a block needs a form for it, or a small model often gets it wrong.</summary>
    [Fact]
    public void Every_step_with_a_block_has_a_form()
    {
        var steps = Path.Combine(AppContext.BaseDirectory, "Steps");
        var with = Directory.GetFiles(steps, "*.md").Where(f => File.ReadAllText(f).Contains("```propose")).Select(Path.GetFileNameWithoutExtension).Order().ToList();
        Assert.Equal(8, with.Count);
        Assert.Equal(with, Directory.GetFiles(steps, "*.json").Select(Path.GetFileNameWithoutExtension).Order());
        Assert.All(with, s => Assert.Equal("propose", JsonNode.Parse(File.ReadAllText(Path.Combine(steps, s + ".json")))!["properties"]!.AsObject().Single().Key));
    }
}
