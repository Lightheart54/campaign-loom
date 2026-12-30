using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using CampaignLoom.Campaigns;
using CampaignLoom.Modules.GitHub;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace CampaignLoom.Tests.Modules.GitHub;

/// <summary>A stand-in answers for GitHub, so nothing here is sent anywhere.</summary>
public sealed class GitHubAccountTests : IDisposable
{
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public readonly Queue<(int Status, string Body)> Replies = [];
        public readonly List<(string Url, string Body, string? Token)> Asked = [];
        public bool Offline;
        /// <summary>Answers by address, for requests that can come in any order.</summary>
        public Func<string, (int Status, string Body)?>? Answer;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage ask, CancellationToken cancel)
        {
            Asked.Add((ask.RequestUri!.ToString(), ask.Content is null ? "" : await ask.Content.ReadAsStringAsync(cancel), ask.Headers.Authorization?.Parameter));
            if (Offline) throw new HttpRequestException("offline");
            var (status, body) = Answer?.Invoke(ask.RequestUri.ToString()) ?? Replies.Dequeue();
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
    private GitHubAccount Account(string? id = "public-id") => new(new HttpClient(github), new SignInFile(keys, Place), id, clock);
    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    private void Reply(string body, int status = 200) => github.Replies.Enqueue((status, body));
    private void ReplyTokens(int n) =>
        Reply($$"""{"access_token":"token-{{n}}","expires_in":28800,"refresh_token":"refresh-{{n}}","refresh_token_expires_in":15897600,"token_type":"bearer"}""");

    private async Task<GitHubAccount> SignedIn()
    {
        var account = Account();
        await SignIn(account);
        return account;
    }

    private async Task SignIn(GitHubAccount account)
    {
        Reply("""{"device_code":"device","user_code":"ABCD-1234","verification_uri":"https://github.com/login/device","expires_in":900,"interval":5}""");
        var (code, problem) = await account.Begin();
        Assert.Null(problem);
        Assert.Equal("ABCD-1234", code!.Code);
        Reply("""{"error":"authorization_pending"}""");
        Reply("""{"error":"slow_down","interval":10}""");
        ReplyTokens(1);
        Reply("""{"login":"gm","id":42}""");
        Assert.Null(await account.Finish(code));
    }

    [Fact]
    public async Task Two_pages_of_the_web_app_can_renew_the_same_sign_in()
    {
        var first = await SignedIn();
        var second = Account();
        Assert.Equal(first.Login, second.Login);
        clock.Time += TimeSpan.FromHours(9);
        ReplyTokens(2);
        Assert.Equal("token-2", (await first.Token()).Token);
        // The second still has the old one, which GitHub no longer takes.
        Reply("""{"error":"bad_refresh_token"}""");
        Assert.Equal("token-2", (await second.Token()).Token);
    }

    [Fact]
    public async Task The_web_app_asks_its_own_service_for_the_sign_in()
    {
        Reply("""{"error":"no"}""");
        await new GitHubAccount(new HttpClient(github), new SignInFile(keys, Place), "public-id", clock, service: "https://sign-in.example").Begin();
        Assert.Equal("https://sign-in.example/device/code", github.Asked.Single().Url);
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
        Assert.Null(new GitHubAccount(new HttpClient(github), new SignInFile(new EphemeralDataProtectionProvider(), Place), "public-id", clock).Login);
    }

    [Fact]
    public async Task Sign_ins_of_an_earlier_github_app_are_removed_once_the_gm_connects_again()
    {
        var before = Path.Combine(root, "FractalStories", "github-sign-in");
        Directory.CreateDirectory(Path.GetDirectoryName(before)!);
        File.WriteAllText(before, "of another app");
        var account = new GitHubAccount(new HttpClient(github), new SignInFile(keys, Place, old: [before, Path.Combine(root, "never", "there")]), "public-id", clock);
        Assert.Null(account.Login);
        Assert.True(File.Exists(before));
        await SignIn(account);
        Assert.Equal("gm", account.Login);
        Assert.False(File.Exists(before));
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

    [Theory]
    [InlineData(422, "already have", false)]
    [InlineData(403, "isn't allowed", true)]
    public async Task A_repository_that_is_already_there_is_used_only_if_it_is_private(int status, string expected, bool byHand)
    {
        var account = await SignedIn();
        Reply("{}", status);
        Reply("""{"private":false,"clone_url":"https://github.com/gm/x.git"}""");
        var made = await account.Create("x");
        Assert.Equal((null, byHand), (made.Url, made.ByHand));
        Assert.Contains(expected, made.Problem);
        Reply("{}", status);
        Reply("""{"private":true,"clone_url":"https://github.com/gm/x.git"}""");
        Assert.Equal("https://github.com/gm/x.git", (await account.Create("x")).Url);
        Assert.Equal("https://api.github.com/repos/gm/x", github.Asked[^1].Url);
    }

    [Fact]
    public async Task A_sign_in_that_was_taken_back_on_github_is_forgotten()
    {
        var account = await SignedIn();
        Reply("{}", 401);
        Assert.Contains("Connect GitHub again", (await account.Create("x")).Problem);
        Assert.Null(account.Login);
    }

    [Fact]
    public async Task A_campaign_is_sent_to_an_empty_repository_and_then_syncs_with_the_same_sign_in()
    {
        var account = await SignedIn();
        using var store = new CampaignStore(Path.Combine(root, "library"));
        var (saves, sync) = Together.With(store, account);
        var c = store.Load(new NewCampaigns(store, saves, Path.Combine(root, "library"), "nowhere").Create("Next", false).Slug!)!;
        var (empty, used) = (Path.Combine(root, "empty.git"), Path.Combine(root, "used.git"));
        foreach (var r in new[] { empty, used }) Assert.Equal(0, Saves.Git(c, "init", "--quiet", "--bare", "-b", "main", r).Code);
        Assert.Equal(0, Saves.Git(c, "push", "--quiet", used, "main").Code);

        Assert.Contains("isn't empty", sync.Connect(c, used));
        Assert.True(saves.Last(c) is null or { OnlyHere: true });
        Assert.Null(sync.Connect(c, empty));
        Assert.Contains("refs/heads/main", Saves.Git(c, "ls-remote", empty).Text);
        Assert.True(saves.Last(c) is { OnlyHere: false, UsesAccount: true, Waiting: 0 });
        Assert.NotNull(sync.Connect(c, used));

        // The sign-in goes to GitHub and nowhere else, and isn't left in the campaign's own settings.
        string Header(string url) => sync.Online(c, "config", "--get-urlmatch", "http.extraheader", url).Text;
        Assert.Contains(Convert.ToBase64String(Encoding.ASCII.GetBytes("x-access-token:token-1")), Header("https://github.com/gm/next.git"));
        Assert.Equal("", Header("https://example.com/gm/next.git"));
        Assert.Equal("", Header("http://github.com/gm/next.git"));
        Assert.DoesNotContain("extraheader", File.ReadAllText(Path.Combine(c.Folder, ".git", "config")));

        await account.Disconnect();
        Assert.Contains("Connect GitHub first", saves.Look(c, true));
        Assert.Contains("Connect GitHub first", sync.Run(c).Problem);
        // A campaign that doesn't use it never gets it.
        Saves.Git(c, "config", "--unset", "gmstudio.signin");
        Assert.Null(saves.Look(c, true));
    }

    private static string Listed(string name) =>
        $$"""{"full_name":"{{name}}","clone_url":"https://github.com/{{name}}.git","default_branch":"main"}""";
    private static string FileWith(string text) => $$"""{"type":"file","content":"{{Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).Insert(4, "\\n")}}"}""";

    [Fact]
    public async Task Only_repositories_that_hold_a_campaign_are_listed_and_none_is_missed()
    {
        var account = await SignedIn();
        var many = string.Join(',', Enumerable.Range(0, 100).Select(n => Listed($"gm/other-{n}")));
        github.Answer = url => url.Split("api.github.com/")[1] switch
        {
            "user/installations?per_page=100&page=1" => (200, """{"installations":[{"id":1,"suspended_at":null},{"id":2,"suspended_at":null},{"id":3,"suspended_at":"2026-01-01"}]}"""),
            "user/installations/1/repositories?per_page=100&page=1" => (200, $$"""{"repositories":[{{many}}]}"""),
            "user/installations/1/repositories?per_page=100&page=2" => (200, $$"""{"repositories":[{{Listed("gm/winter-vale")}},{{Listed("gm/locked")}}]}"""),
            "user/installations/2/repositories?per_page=100&page=1" => (200, $$"""{"repositories":[{{Listed("friend/marsh")}}]}"""),
            "repos/gm/winter-vale/contents/campaign.md" => (200, FileWith("---\nformat: 1\n---\n# Winter Vale – été\n")),
            "repos/friend/marsh/contents/campaign.md" => (200, FileWith("No name here.\n")),
            "repos/gm/locked/contents/campaign.md" => (403, "{}"),
            _ => (404, "{}"),
        };
        var list = await account.Campaigns();
        Assert.Null(list.Problem);
        Assert.Equal([new("friend/marsh", "marsh", "https://github.com/friend/marsh.git", "main"), new("gm/winter-vale", "Winter Vale – été", "https://github.com/gm/winter-vale.git", "main")], list.Found);
        Assert.Equal((100, 1), (list.Others, list.Unread));

        github.Answer = _ => (500, "{}");
        Assert.Contains("500", (await account.Campaigns()).Problem);
        github.Answer = _ => (401, "{}");
        Assert.Contains("Connect GitHub again", (await account.Campaigns()).Problem);
        Assert.Null(account.Login);
    }

    [Fact]
    public async Task An_imported_campaign_has_its_history_and_syncs_with_the_same_repository()
    {
        var account = await SignedIn();
        var library = Path.Combine(root, "library");
        using var store = new CampaignStore(library);
        var (saves, sync) = Together.With(store, account);
        var maker = new NewCampaigns(store, saves, library, "nowhere");
        var imports = new Imports(store, maker, sync);
        var c = store.Load(maker.Create("Winter Vale", false).Slug!)!;
        var online = Path.Combine(root, "online.git");
        Assert.Equal(0, Saves.Git(c, "init", "--quiet", "--bare", "-b", "main", online).Code);
        Assert.Null(sync.Connect(c, online));
        var first = Saves.Git(c, "rev-parse", "HEAD").Text;

        // The folder's name is taken by another campaign, so this one gets the next.
        var made = imports.Import(new("gm/winter-vale", "Winter Vale", online, "main"));
        Assert.Equal(("winter-vale-2", null), (made.Slug, made.Problem));
        var copy = store.Load("winter-vale-2")!;
        Assert.Equal("Winter Vale", copy.Name);
        Assert.Equal(first, Saves.Git(copy, "rev-parse", "HEAD").Text);
        File.WriteAllText(Path.Combine(copy.Folder, "campaign.md"), "# Winter Vale\n\nMore.\n");
        Assert.Equal((null, 1), (sync.Run(copy).Problem, sync.Run(c).Received));
        Assert.True(saves.Last(copy) is { OnlyHere: false, UsesAccount: true, Waiting: 0 });
        Assert.True(saves.Weigh(copy).Safe);

        // One that this app is too old for isn't brought in either.
        var known = File.ReadAllText(Path.Combine(copy.Folder, "campaign.md"));
        File.WriteAllText(Path.Combine(copy.Folder, "campaign.md"), $"---\nformat: {CampaignStore.Format + 1}\n---\n# Winter Vale\n");
        Assert.Null(sync.Run(copy).Problem);
        Assert.Contains("newer version", imports.Import(new("gm/newer", "Newer", online, "main")).Problem);
        File.WriteAllText(Path.Combine(copy.Folder, "campaign.md"), known);
        Assert.Null(sync.Run(copy).Problem);

        // A repository without a campaign leaves nothing behind, and neither does one that can't be reached.
        File.Delete(Path.Combine(copy.Folder, "campaign.md"));
        Assert.Null(sync.Run(copy).Problem);
        Assert.Contains("no campaign.md", imports.Import(new("gm/notes", "Notes", online, "main")).Problem);
        Assert.NotNull(imports.Import(new("gm/gone", "Gone", Path.Combine(root, "gone.git"), "main")).Problem);
        Assert.Equal(["winter-vale", "winter-vale-2"], Directory.GetDirectories(library).Select(d => Path.GetFileName(d)).Order());

        Saves.Git(c, "remote", "set-url", "origin", "git@github.com:GM/Winter-Vale.git");
        Assert.Contains("already on this PC", imports.Import(new("gm/winter-vale", "Winter Vale", online, "main")).Problem);
    }

    [Fact]
    public async Task A_copy_with_no_github_app_asks_nothing()
    {
        Assert.False(Account(null).Available);
        Assert.NotNull((await Account(null).Begin()).Problem);
        Assert.Empty(github.Asked);
    }
}
