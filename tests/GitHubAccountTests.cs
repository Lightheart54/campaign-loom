using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using GmStudio.GitHub;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace GmStudio.Tests;

/// <summary>A stand-in answers for GitHub, so nothing here is sent anywhere.</summary>
public sealed class GitHubAccountTests : IDisposable
{
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public readonly Queue<(int Status, string Body)> Replies = [];
        public readonly List<(string Url, string Body, string? Token)> Asked = [];
        public bool Offline;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage ask, CancellationToken cancel)
        {
            Asked.Add((ask.RequestUri!.ToString(), ask.Content is null ? "" : await ask.Content.ReadAsStringAsync(cancel), ask.Headers.Authorization?.Parameter));
            if (Offline) throw new HttpRequestException("offline");
            var (status, body) = Replies.Dequeue();
            return new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Time that moves only when the test says so, and waits that end at once.</summary>
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Time = DateTimeOffset.UtcNow;
        public readonly List<double> Waits = [];
        public override DateTimeOffset GetUtcNow() => Time;
        public override ITimer CreateTimer(TimerCallback call, object? state, TimeSpan due, TimeSpan period)
        {
            Waits.Add(due.TotalSeconds);
            Time += due;
            return System.CreateTimer(call, state, TimeSpan.Zero, period);
        }
    }

    private readonly string root = Directory.CreateTempSubdirectory("gmhub").FullName;
    private readonly FakeGitHub github = new();
    private readonly FakeClock clock = new();
    private readonly IDataProtectionProvider keys = new EphemeralDataProtectionProvider();
    private string Place => Path.Combine(root, "kept", "github");
    private GitHubAccount Account(string? id = "public-id") => new(new HttpClient(github), keys, id, Place, clock);
    public void Dispose() => Directory.Delete(root, true);

    private void Reply(string body, int status = 200) => github.Replies.Enqueue((status, body));
    private void ReplyTokens(int n) =>
        Reply($$"""{"access_token":"token-{{n}}","expires_in":28800,"refresh_token":"refresh-{{n}}","refresh_token_expires_in":15897600,"token_type":"bearer"}""");

    private async Task<GitHubAccount> SignedIn()
    {
        var account = Account();
        Reply("""{"device_code":"device","user_code":"ABCD-1234","verification_uri":"https://github.com/login/device","expires_in":900,"interval":5}""");
        var (code, problem) = await account.Begin();
        Assert.Null(problem);
        Assert.Equal("ABCD-1234", code!.Code);
        Reply("""{"error":"authorization_pending"}""");
        Reply("""{"error":"slow_down","interval":10}""");
        ReplyTokens(1);
        Reply("""{"login":"gm","id":42}""");
        Assert.Null(await account.Finish(code));
        return account;
    }

    [Fact]
    public async Task Signing_in_waits_for_the_code_as_slowly_as_github_asks()
    {
        var account = await SignedIn();
        Assert.Equal(("gm", "42+gm@users.noreply.github.com"), (account.Login, account.Email));
        Assert.Equal([5, 5, 10], clock.Waits);
        Assert.DoesNotContain(github.Asked, a => a.Body.Contains("client_secret"));
    }

    [Fact]
    public async Task The_sign_in_is_kept_encrypted_and_survives_a_restart()
    {
        await SignedIn();
        var text = File.ReadAllText(Place);
        Assert.DoesNotContain("token-1", text);
        Assert.DoesNotContain("refresh-1", text);
        Assert.Equal(("token-1", null), await Account().Token());
        // Another PC has other keys.
        Assert.Null(new GitHubAccount(new HttpClient(github), new EphemeralDataProtectionProvider(), "public-id", Place, clock).Login);
    }

    [Fact]
    public async Task It_is_renewed_when_it_runs_out_and_the_new_one_is_kept()
    {
        var account = await SignedIn();
        clock.Time += TimeSpan.FromHours(8);
        ReplyTokens(2);
        Assert.Equal("token-2", (await account.Token()).Token);
        Assert.Contains("refresh_token=refresh-1", github.Asked[^1].Body);
        Assert.Equal(("token-2", "gm"), ((await Account().Token()).Token, Account().Login));
    }

    [Fact]
    public async Task Being_offline_never_signs_the_gm_out_but_github_can()
    {
        var account = await SignedIn();
        clock.Time += TimeSpan.FromHours(8);
        github.Offline = true;
        Assert.Contains("couldn't be reached", (await account.Token()).Problem);
        Assert.Equal("gm", account.Login);
        github.Offline = false;
        Reply("""{"error":"bad_refresh_token"}""");
        Assert.Contains("Connect GitHub again", (await account.Token()).Problem);
        Assert.Null(account.Login);
        Assert.False(File.Exists(Place));
    }

    [Theory]
    [InlineData("access_denied", "canceled")]
    [InlineData("expired_token", "ran out")]
    public async Task A_sign_in_that_fails_says_why(string error, string expected)
    {
        var account = Account();
        Reply($$"""{"error":"{{error}}"}""");
        Assert.Contains(expected, await account.Finish(new("A", "", clock.Time.LocalDateTime.AddMinutes(15), "device", 5)));
        Assert.Null(account.Login);
    }

    [Fact]
    public async Task Disconnecting_removes_it()
    {
        var account = await SignedIn();
        await account.Disconnect();
        Assert.Null(account.Login);
        Assert.False(File.Exists(Place));
    }

    [Fact]
    public async Task A_repository_is_asked_for_as_private_and_empty()
    {
        var account = await SignedIn();
        Reply("""{"private":true,"clone_url":"https://github.com/gm/winter-vale.git"}""", 201);
        Assert.Equal(new("https://github.com/gm/winter-vale.git", null), await account.Create("winter-vale"));
        var (url, body, token) = github.Asked[^1];
        Assert.Equal(("https://api.github.com/user/repos", "token-1"), (url, token));
        var sent = JsonNode.Parse(body)!;
        Assert.Equal(("winter-vale", true, false), ((string)sent["name"]!, (bool)sent["private"]!, (bool)sent["auto_init"]!));
    }

    [Theory]
    [InlineData(422, "{}", "already have", false)]
    [InlineData(403, "{}", "isn't allowed", true)]
    [InlineData(500, "{}", "500", false)]
    [InlineData(201, """{"private":false,"clone_url":"https://github.com/gm/x.git"}""", "isn't private", false)]
    public async Task A_repository_that_cannot_be_used_is_a_problem(int status, string body, string expected, bool byHand)
    {
        var account = await SignedIn();
        Reply(body, status);
        var made = await account.Create("x");
        Assert.Null(made.Url);
        Assert.Contains(expected, made.Problem);
        Assert.Equal(byHand, made.ByHand);
    }

    [Fact]
    public async Task A_copy_with_no_github_app_asks_nothing()
    {
        Assert.False(Account(null).Available);
        Assert.NotNull((await Account(null).Begin()).Problem);
        Assert.Empty(github.Asked);
    }
}
