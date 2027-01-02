using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;
using CampaignLoom.Chat;
using CampaignLoom.Modules;
using CampaignLoom.Modules.OpenRouter;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CampaignLoom.Tests.Modules.OpenRouter;

public sealed class OpenRouterTests : IDisposable
{
    private const string Key = "sk-or-v1-secret";

    /// <summary>Answers for OpenRouter, and keeps what it was asked.</summary>
    private sealed class FakeRouter : HttpMessageHandler
    {
        public readonly List<(string Way, string? Key, JsonNode? Body)> Asked = [];
        public readonly Queue<(HttpStatusCode Code, string Text)> Answers = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Assert.Equal("https://openrouter.ai", request.RequestUri!.GetLeftPart(UriPartial.Authority));
            Asked.Add(($"{request.Method} {request.RequestUri.PathAndQuery}", request.Headers.Authorization?.ToString(), request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancel))));
            if (!Answers.TryDequeue(out var answer)) throw new HttpRequestException("offline");
            return new(answer.Code) { Content = new StringContent(answer.Text) };
        }
    }

    private readonly string root = Directory.CreateTempSubdirectory("campaign-loom").FullName;
    private readonly FakeRouter router = new();
    private readonly IDataProtectionProvider protection = new EphemeralDataProtectionProvider();
    private readonly OpenRouterAccount account;
    private readonly OpenRouterAnswers answers;

    public OpenRouterTests() => answers = new(account = Open());

    public void Dispose() => Directory.Delete(root, true);

    private OpenRouterAccount Open() => new(new HttpClient(router), protection, root);
    private void Says(string text, HttpStatusCode code = HttpStatusCode.OK) => router.Answers.Enqueue((code, text));

    private async Task Ready(RouterModel? model = null)
    {
        Says("""{"data":{"usage":0}}""");
        Assert.Null(await account.UseKey(Key, default));
        account.Choose(model ?? new("anthropic/claude-x", "Anthropic: Claude X", 200_000));
        router.Asked.Clear();
    }

    private async Task<List<ChatEvent>> Send(ChatQuestion? q = null)
    {
        var said = new List<ChatEvent>();
        await foreach (var e in answers.Send(q ?? new("Help.", "", "Hello?"), default)) said.Add(e);
        return said;
    }

    [Fact]
    public async Task Signing_in_gives_a_key_for_a_code_that_only_this_app_can_use()
    {
        var page = new Uri(account.SignInPage("http://localhost:5200/openrouter"));
        var sent = HttpUtility.ParseQueryString(page.Query);
        Assert.Equal(("https://openrouter.ai/auth", "http://localhost:5200/openrouter", "S256"), (page.GetLeftPart(UriPartial.Path), sent["callback_url"], sent["code_challenge_method"]));
        Says($$"""{"key":"{{Key}}"}""");
        Assert.Null(await account.Finish("the-code", default));
        var (way, key, body) = Assert.Single(router.Asked);
        Assert.Equal(("POST /api/v1/auth/keys", null, "the-code"), (way, key, (string?)body!["code"]));
        var fingerprint = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes((string)body["code_verifier"]!))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(sent["code_challenge"], fingerprint);
        Assert.True(account.Connected);
        // The same address again, such as from the browser's history, asks for nothing.
        Assert.NotNull(await account.Finish("the-code", default));
        Assert.Single(router.Asked);
    }

    [Fact]
    public async Task A_code_that_nobody_asked_for_is_not_used()
    {
        Assert.NotNull(await account.Finish("from-elsewhere", default));
        Assert.Empty(router.Asked);
        Assert.False(account.Connected);
    }

    [Fact]
    public async Task The_key_is_encrypted_on_disk_and_is_there_after_a_restart()
    {
        await Ready();
        Assert.All(Directory.GetFiles(root), f => Assert.DoesNotContain(Key, File.ReadAllText(f)));
        Assert.DoesNotContain(Key, account.KeyPage);
        var again = Open();
        Assert.Equal((true, "Claude X"), (again.Ready, again.Model!.Short));
        // From another PC, it can't be read, and the app still starts.
        Assert.False(new OpenRouterAccount(new HttpClient(router), new EphemeralDataProtectionProvider(), root).Connected);
        again.Disconnect();
        Assert.False(Open().Connected);
        Assert.False(File.Exists(Path.Combine(root, "openrouter-key")));
    }

    [Fact]
    public async Task A_key_that_does_not_work_is_not_kept()
    {
        Says("""{"error":{"code":401,"message":"No"}}""", HttpStatusCode.Unauthorized);
        Assert.Contains("doesn't accept", await account.UseKey(Key, default));
        Assert.Contains("couldn't be reached", await account.UseKey(Key, default));
        var asked = router.Asked.Count;
        Assert.NotNull(await account.UseKey("two\nlines", default));
        Assert.Equal((false, asked), (account.Connected, router.Asked.Count));
    }

    [Fact]
    public async Task The_list_has_what_writes_text_with_its_price_and_the_newest_first()
    {
        await Ready();
        const string list = """
            {"data":[
              {"id":"a/old","name":"A: Old","created":1,"context_length":8000,"architecture":{"output_modalities":["text"]},"pricing":{"prompt":"0.000002","completion":"0.00001"}},
              {"id":"a/draws","name":"A: Draws","created":3,"architecture":{"output_modalities":["image"]}},
              {"id":"google/lyria","name":"Google: Lyria","created":4,"architecture":{"input_modalities":["text"],"output_modalities":["text","audio"]}},
              {"id":"a/auto","name":"Auto","created":2,"architecture":{"output_modalities":["text"]},"pricing":{"prompt":"-1","completion":"-1"}}]}
            """;
        // This key may not ask for its own list.
        Says("""{"error":{"code":403}}""", HttpStatusCode.Forbidden);
        Says(list);
        var (models, problem) = await account.Models(default);
        Assert.Null(problem);
        Assert.Equal([new("a/auto", "Auto"), new("a/old", "A: Old", 8000, 2, 10)], models!);
        Assert.Equal(["GET /api/v1/models/user", "GET /api/v1/models"], router.Asked.Select(a => a.Way));
        Assert.All(router.Asked, a => Assert.Equal($"Bearer {Key}", a.Key));
    }

    [Fact]
    public async Task What_a_key_may_still_spend_is_shown_if_it_has_a_limit()
    {
        await Ready();
        Says("""{"data":{"usage":1.25,"limit":5,"limit_remaining":3.75}}""");
        Assert.Equal(new RouterSpending(1.25m, 3.75m), await account.Spending(default));
        Says("""{"data":{"usage":1.25,"limit":null,"limit_remaining":null}}""");
        Assert.Equal(new RouterSpending(1.25m, null), await account.Spending(default));
        Assert.Null(await account.Spending(default));
    }

    [Fact]
    public async Task An_answer_comes_word_by_word_and_says_who_wrote_it()
    {
        await Ready();
        Says("""
            : OPENROUTER PROCESSING

            data: {"choices":[{"delta":{"role":"assistant","content":""},"finish_reason":null}]}

            data: {"choices":[{"delta":{"content":"It "}}]}

            data: {"choices":[{"delta":{"content":"rang."}}]}

            data: {"choices":[{"delta":{"content":""},"finish_reason":"stop"}]}

            data: {"choices":[{"delta":{"content":""},"finish_reason":"stop"}],"usage":{"total_tokens":3}}

            data: [DONE]
            """);
        var said = await Send(new("Help.", "Canon.\n", "Now?") { Before = [new("gm", "Before?"), new("claude", "Yes.")], Form = "{}" });
        Assert.Equal([new ChatText("It "), new ChatText("rang."), new ChatDone("It rang.", By: "Claude X")], said);
        var (way, key, body) = Assert.Single(router.Asked);
        Assert.Equal(("POST /api/v1/chat/completions", $"Bearer {Key}", "anthropic/claude-x"), (way, key, (string?)body!["model"]));
        Assert.Equal(["system", "user", "assistant", "user"], body["messages"]!.AsArray().Select(m => (string?)m!["role"]));
        Assert.Equal("<campaign_brief>\nCanon.\n</campaign_brief>\n\nNow?", (string?)body["messages"]![3]!["content"]);
        // What a GM writes must never be used for training.
        Assert.Equal("deny", (string?)body["provider"]!["data_collection"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Connect again")]
    [InlineData(HttpStatusCode.PaymentRequired, "credits")]
    [InlineData(HttpStatusCode.NotFound, "Choose another model")]
    [InlineData(HttpStatusCode.TooManyRequests, "Wait a moment")]
    [InlineData(HttpStatusCode.BadRequest, "can't hold a chat", "It requires \\\"modalities\\\" to include \\\"audio\\\"")]
    [InlineData(HttpStatusCode.BadRequest, "Odd … thing")]
    public async Task A_refusal_says_what_to_do_and_never_shows_the_key(HttpStatusCode code, string expected, string says = $"Odd {Key} thing")
    {
        await Ready();
        Says($$$"""{"error":{"code":{{{(int)code}}},"message":"{{{says}}}"}}""", code);
        var message = Assert.IsType<ChatFailed>(Assert.Single(await Send())).Message;
        Assert.Contains(expected, message);
        Assert.DoesNotContain(Key, message);
    }

    [Theory]
    [InlineData("""{"error":{"code":429,"message":"Slow down"},"choices":[{"delta":{"content":""},"finish_reason":"error"}]}""", "Wait a moment")]
    [InlineData("""{"error":{"code":"server_error","message":"Provider disconnected"},"choices":[{"delta":{"content":""},"finish_reason":"error"}]}""", "Provider disconnected")]
    [InlineData("""{"choices":[{"delta":{"content":""},"finish_reason":"length"}]}""", "too long")]
    [InlineData("""{"choices":[{"delta":{"content":""},"finish_reason":"content_filter"}]}""", "declined")]
    [InlineData("""{"choices":[]}""", "stopped in the middle")]
    [InlineData("""{broken""", "couldn't be read")]
    public async Task An_answer_that_breaks_off_is_a_failure(string last, string expected)
    {
        await Ready();
        Says("""data: {"choices":[{"delta":{"content":"It "}}]}""" + $"\n\ndata: {last}\n\n");
        var said = await Send();
        Assert.Equal(new ChatText("It "), said[0]);
        Assert.Contains(expected, Assert.IsType<ChatFailed>(said[1]).Message);
    }

    [Fact]
    public async Task It_is_off_until_the_gm_turns_it_on_connects_and_chooses_a_model()
    {
        var features = new Features(root, new ConfigurationBuilder().Build());
        var ai = new ChosenAi(features, [answers]);
        await Ready();
        Assert.False(ai.On);
        features.Use(features.Modules.OfType<OpenRouterModule>().Single(), true);
        Assert.Equal((true, "Claude X", "/openrouter"), (ai.On, ai.Name, ai.Settings));
        account.Disconnect();
        Assert.False(ai.On);
        Assert.IsType<ChatFailed>(Assert.Single(await Send()));
    }

    [Fact]
    public async Task The_gm_keeps_several_models_and_can_choose_any_other_from_the_list()
    {
        await Ready();
        account.Add(new("b/two", "B: Two"));
        Assert.Equal("anthropic/claude-x", account.Model!.Id);
        Says("""{"data":[{"id":"b/two","name":"B: Two"},{"id":"c/gpt-5.2","name":"C: GPT-5.2"}]}""");
        Assert.Equal(["anthropic/claude-x", "b/two"], answers.Mine.Select(m => m.Id));
        Assert.Equal(["c/gpt-5.2"], (await answers.Find(default)).Models.Select(m => m.Id));
        answers.Use("c/gpt-5.2");
        // The list is kept for a while, so this asks for nothing.
        Assert.Empty((await answers.Find(default)).Models);
        Assert.Equal(["anthropic/claude-x", "b/two", "c/gpt-5.2"], Open().Mine.Select(m => m.Id));
        account.Remove(account.Model!);
        Assert.Equal("anthropic/claude-x", Open().Model!.Id);
    }

    [Fact]
    public async Task A_small_model_gets_room_for_what_it_reads_and_what_it_writes()
    {
        await Ready(new("a/small", "A: Small", 8000));
        Says("""data: {"choices":[{"delta":{"content":"Yes."},"finish_reason":"stop"}]}""");
        await Send();
        Assert.Equal(4000, (int)Assert.Single(router.Asked).Body!["max_tokens"]!);
    }

    [Theory]
    [InlineData("gpt5", true)]
    [InlineData("openai 5.2", true)]
    [InlineData("  ", true)]
    [InlineData("gpt 6", false)]
    public void A_search_doesnt_mind_dashes_and_the_order_of_words(string search, bool fits) => Assert.Equal(fits, AiModel.Fits(search, "OpenAI: GPT-5.2", "openai/gpt-5.2"));

    private static ChatQuestion Looking()
    {
        var c = new Campaigns.Campaign { Slug = "t", Name = "Test" };
        c.Threads.Add(new() { Key = "threads/bell", Title = "The Bell", Summary = "It hangs in the marsh." });
        return new("Help.", "", "Where is the bell?") { Lookups = new(c) };
    }

    [Fact]
    public async Task A_model_can_look_something_up_before_it_answers()
    {
        await Ready();
        Says("""
            data: {"choices":[{"delta":{"reasoning_details":[{"type":"reasoning.text","text":"Hm"}]}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"c1","type":"function","function":{"name":"read_page","arguments":""}}]}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"page\":"}}]}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"The Bell\"}"}}]},"finish_reason":"tool_calls"}]}
            """);
        Says("""data: {"choices":[{"delta":{"content":"In the marsh."},"finish_reason":"stop"}]}""");
        Assert.Equal([new ChatLooked("read The Bell"), new ChatText("In the marsh."), new ChatDone("In the marsh.", By: "Claude X")], await Send(Looking()));
        Assert.Equal(2, router.Asked.Count);
        Assert.Equal(2, router.Asked[0].Body!["tools"]!.AsArray().Count);
        var messages = router.Asked[1].Body!["messages"]!.AsArray();
        Assert.Equal(("tool", "c1"), ((string?)messages[^1]!["role"], (string?)messages[^1]!["tool_call_id"]));
        Assert.Contains("It hangs in the marsh.", (string?)messages[^1]!["content"]);
        Assert.Equal("Hm", (string?)messages[^2]!["reasoning_details"]![0]!["text"]);
    }

    [Fact]
    public async Task A_model_without_tools_answers_from_the_brief()
    {
        await Ready();
        Says("""{"error":{"code":404,"message":"No endpoints found that support tool use."}}""", HttpStatusCode.NotFound);
        for (var i = 0; i < 2; i++) Says("""data: {"choices":[{"delta":{"content":"Perhaps."},"finish_reason":"stop"}]}""");
        Assert.IsType<ChatDone>((await Send(Looking()))[^1]);
        Assert.Null(router.Asked[1].Body!["tools"]);
        Assert.DoesNotContain("read_page", router.Asked[1].Body!.ToJsonString());
        // It isn't asked in vain a second time.
        Assert.IsType<ChatDone>((await Send(Looking()))[^1]);
        Assert.Equal(3, router.Asked.Count);
    }
}
