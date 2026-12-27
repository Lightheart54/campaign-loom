using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;

namespace FractalStories.GitHub;

/// <summary>What the GM has to do on GitHub to sign in: open the page and enter the code.</summary>
public sealed record SignInCode(string Code, string Page, DateTime Expires, string Device, int Wait);

/// <summary>A repository that was made, or why it wasn't. ByHand means the GM can still make it on GitHub's own page.</summary>
public sealed record MadeRepository(string? Url, string? Problem, bool ByHand = false);

/// <summary>A campaign on GitHub that the app may use. Repository is its owner and name.</summary>
public sealed record OnlineCampaign(string Repository, string Name, string Url, string Branch);

/// <summary>The campaigns that were found, or why GitHub couldn't be asked. Others counts repositories that hold something else, and Unread those GitHub didn't open.</summary>
public sealed record OnlineCampaigns(List<OnlineCampaign> Found, int Others = 0, int Unread = 0, string? Problem = null);

/// <summary>Where the sign-in was kept while the app was called GM Studio, and what can read it.</summary>
public sealed record OldSignIn(string File, IDataProtector Protector)
{
    /// <summary>Null if there is none on this PC.</summary>
    public static OldSignIn? OnThisPc()
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GmStudio", "github-sign-in");
        if (!System.IO.File.Exists(file)) return null;
        // The app's old name is part of the key.
        var services = new ServiceCollection();
        services.AddDataProtection().SetApplicationName("GmStudio");
        return new(file, services.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>().CreateProtector("GmStudio.GitHub.SignIn"));
    }
}

/// <summary>
/// The GM's GitHub sign-in, through Fractal Stories's GitHub App. The GM enters a code on GitHub, which needs no secret in this
/// app. The sign-in is kept encrypted in one file outside the library. It is sent to GitHub and nowhere else, and is never
/// logged or put in an error.
/// </summary>
public sealed class GitHubAccount(HttpClient http, IDataProtectionProvider protection, string? clientId, string file, TimeProvider? time = null, string? appName = null, OldSignIn? old = null)
{
    private sealed record Saved(string Token, DateTimeOffset Expires, string Refresh, DateTimeOffset RefreshExpires, string Login, long Id);
    private sealed class SignInException(string message) : Exception(message);

    // Changing this would make every saved sign-in unreadable.
    private readonly IDataProtector protector = protection.CreateProtector("FractalStories.GitHub.SignIn");
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Saved? saved;
    private bool read;

    /// <summary>Raised when the GM signs in or out.</summary>
    public event Action? Changed;

    /// <summary>False if this copy of the app has no GitHub App of its own.</summary>
    public bool Available => !string.IsNullOrWhiteSpace(clientId);
    public string? Login => Current?.Login;

    /// <summary>GitHub's private address for this account, so a snapshot doesn't show the GM's own.</summary>
    public string? Email => Current is { } s ? $"{s.Id}+{s.Login}@users.noreply.github.com" : null;

    /// <summary>What GitHub calls the app in its address, so the GM can recognize it there.</summary>
    public string? AppName => string.IsNullOrWhiteSpace(appName) ? null : appName;

    /// <summary>Where the GM chooses which repositories the app may use.</summary>
    public string InstallPage => string.IsNullOrWhiteSpace(appName) ? "https://github.com/settings/installations" : $"https://github.com/apps/{Uri.EscapeDataString(appName)}/installations/new";

    /// <summary>GitHub's own page for a new repository, already filled in.</summary>
    public static string NewRepositoryPage(string name) => $"https://github.com/new?visibility=private&owner=%40me&name={Uri.EscapeDataString(name)}";

    /// <summary>Asks GitHub for a code. The problem is null if there is one.</summary>
    public async Task<(SignInCode? Code, string? Problem)> Begin(CancellationToken cancel = default)
    {
        if (!Available) return (null, "This copy of Fractal Stories isn't set up to connect to GitHub.");
        try
        {
            var r = await Ask("https://github.com/login/device/code", new() { ["client_id"] = clientId! }, cancel);
            if ((string?)r["error"] is { } error) return (null, $"GitHub didn't start the sign-in ({error}).");
            return (new((string)r["user_code"]!, "https://github.com/login/device", Now.AddSeconds((int)r["expires_in"]!).LocalDateTime,
                (string)r["device_code"]!, (int?)r["interval"] ?? 5), null);
        }
        catch (Exception e) when (Unreachable(e, cancel)) { return (null, Offline); }
    }

    /// <summary>Waits until the GM has entered the code. Returns a problem, or null once they are signed in.</summary>
    public async Task<string?> Finish(SignInCode code, CancellationToken cancel = default)
    {
        var wait = Math.Max(1, code.Wait);
        while (Now.LocalDateTime < code.Expires)
        {
            await Task.Delay(TimeSpan.FromSeconds(wait), clock, cancel);
            JsonNode r;
            try
            {
                r = await Ask("https://github.com/login/oauth/access_token", new()
                {
                    ["client_id"] = clientId!, ["device_code"] = code.Device, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                }, cancel);
            }
            // A connection that drops for a moment doesn't end the wait.
            catch (Exception e) when (Unreachable(e, cancel)) { continue; }
            switch ((string?)r["error"])
            {
                case "authorization_pending": continue;
                case "slow_down": wait = Math.Max(wait + 5, (int?)r["interval"] ?? 0); continue;
                case "expired_token": return Expired;
                case "access_denied": return "The sign-in was canceled on GitHub.";
                case { } error: return $"GitHub didn't accept the sign-in ({error}).";
            }
            try
            {
                var fresh = From(r, "", 0);
                using var reply = await Call(HttpMethod.Get, "user", fresh.Token, null, cancel);
                if (!reply.IsSuccessStatusCode) return "GitHub accepted the code, but didn't say who you are. Try again.";
                var user = (await reply.Content.ReadFromJsonAsync<JsonNode>(cancel))!;
                await gate.WaitAsync(cancel);
                try { Keep(fresh with { Login = (string)user["login"]!, Id = (long)user["id"]! }); }
                finally { gate.Release(); }
            }
            catch (Exception e) when (Unreachable(e, cancel)) { return Offline; }
            Changed?.Invoke();
            return null;
        }
        return Expired;
    }

    /// <summary>Removes the sign-in from this PC.</summary>
    public async Task Disconnect()
    {
        await gate.WaitAsync();
        try { Forget(); }
        finally { gate.Release(); }
        Changed?.Invoke();
    }

    /// <summary>A sign-in that works right now, renewed if it has to be. Don't keep it: ask again each time.</summary>
    public async Task<(string? Token, string? Problem)> Token(CancellationToken cancel = default)
    {
        var ended = false;
        await gate.WaitAsync(cancel);
        try
        {
            if (Current is not { } s) return (null, "Connect GitHub first.");
            if (s.Expires - Now > TimeSpan.FromMinutes(5)) return (s.Token, null);
            if (s.RefreshExpires <= Now) { Forget(); ended = true; return (null, Again); }
            var r = await Ask("https://github.com/login/oauth/access_token", new()
            {
                ["client_id"] = clientId!, ["grant_type"] = "refresh_token", ["refresh_token"] = s.Refresh,
            }, cancel);
            if ((string?)r["error"] is { } error)
            {
                if (error != "bad_refresh_token") return (null, $"GitHub didn't renew the sign-in ({error}). Try again.");
                Forget();
                ended = true;
                return (null, Again);
            }
            // The old one stopped working, so the new one has to be saved before anything uses it.
            Keep(From(r, s.Login, s.Id));
            return (saved!.Token, null);
        }
        catch (Exception e) when (Unreachable(e, cancel)) { return (null, Offline); }
        finally
        {
            gate.Release();
            if (ended) Changed?.Invoke();
        }
    }

    /// <summary>False if the GM is signed in, but hasn't put the app on their account yet. Null if GitHub couldn't say.</summary>
    public async Task<bool?> Installed(CancellationToken cancel = default)
    {
        var (token, _) = await Token(cancel);
        if (token is null) return null;
        try
        {
            using var reply = await Call(HttpMethod.Get, "user/installations", token, null, cancel);
            if (!reply.IsSuccessStatusCode) return null;
            return (int?)(await reply.Content.ReadFromJsonAsync<JsonNode>(cancel))?["total_count"] is { } n ? n > 0 : null;
        }
        catch (Exception e) when (Unreachable(e, cancel)) { return null; }
    }

    /// <summary>A repository the GM already has. It counts only if it is private, and if the app may use it.</summary>
    private async Task<string?> Find(string name, string token, CancellationToken cancel)
    {
        using var reply = await Call(HttpMethod.Get, $"repos/{Login}/{Uri.EscapeDataString(name)}", token, null, cancel);
        if (!reply.IsSuccessStatusCode) return null;
        var found = await reply.Content.ReadFromJsonAsync<JsonNode>(cancel);
        return (bool?)found?["private"] == true ? (string?)found["clone_url"] : null;
    }

    /// <summary>
    /// Makes a repository in the GM's own account. It is always private and empty. If they already have a private one with this
    /// name, that one is returned, so an attempt that stopped halfway can go on. Whoever sends to it has to check that it is empty.
    /// </summary>
    public async Task<MadeRepository> Create(string name, CancellationToken cancel = default)
    {
        var (token, problem) = await Token(cancel);
        if (token is null) return new(null, problem);
        try
        {
            using var reply = await Call(HttpMethod.Post, "user/repos", token, new JsonObject { ["name"] = name, ["private"] = true, ["auto_init"] = false }, cancel);
            if (reply.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Forbidden or HttpStatusCode.NotFound && await Find(name, token, cancel) is { } there) return new(there, null);
            if (reply.StatusCode == HttpStatusCode.UnprocessableEntity) return new(null, $"GitHub didn't accept the name {name}. You may already have a repository with that name.");
            if (reply.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return new(null, "Fractal Stories isn't allowed to make a repository in your account.", true);
            if (reply.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Taken back on GitHub, so it is no use here either.
                await Disconnect();
                return new(null, Again);
            }
            if (!reply.IsSuccessStatusCode) return new(null, $"GitHub couldn't make the repository ({(int)reply.StatusCode}). Try again in a moment.");
            var made = (await reply.Content.ReadFromJsonAsync<JsonNode>(cancel))!;
            // Nothing is ever sent to a repository that others can see.
            return (bool?)made["private"] == true ? new((string)made["clone_url"]!, null) : new(null, "GitHub made the repository, but it isn't private, so nothing was sent to it.");
        }
        catch (Exception e) when (Unreachable(e, cancel)) { return new(null, $"{Offline} If the repository was made anyway, it is empty."); }
    }

    /// <summary>
    /// Every campaign in the repositories that the GM lets the app use, their own and other people's. A repository is a campaign if
    /// it has a campaign.md.
    /// </summary>
    public async Task<OnlineCampaigns> Campaigns(CancellationToken cancel = default)
    {
        var (token, problem) = await Token(cancel);
        if (token is null) return new([], Problem: problem);
        try
        {
            var all = new List<JsonNode>();
            foreach (var place in await Pages("user/installations", "installations", token, cancel))
                if (place["suspended_at"] is null) all.AddRange(await Pages($"user/installations/{(long)place["id"]!}/repositories", "repositories", token, cancel));
            using var few = new SemaphoreSlim(8);
            var found = await Task.WhenAll(all.DistinctBy(r => (string)r["full_name"]!).Select(async r =>
            {
                await few.WaitAsync(cancel);
                try { return await Look(r, token, cancel); }
                finally { few.Release(); }
            }));
            var campaigns = found.Select(f => f.Campaign).OfType<OnlineCampaign>().OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var unread = found.Count(f => f.Unread);
            return new(campaigns, found.Length - campaigns.Count - unread, unread);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            await Disconnect();
            return new([], Problem: Again);
        }
        catch (HttpRequestException e) when (e.StatusCode is { } status) { return new([], Problem: $"GitHub couldn't list your repositories ({(int)status}). Try again in a moment."); }
        catch (Exception e) when (Unreachable(e, cancel)) { return new([], Problem: Offline); }
    }

    /// <summary>The campaign in a repository, or null if there is none. Unread means GitHub didn't say.</summary>
    private async Task<(OnlineCampaign? Campaign, bool Unread)> Look(JsonNode repository, string token, CancellationToken cancel)
    {
        var name = (string)repository["full_name"]!;
        using var reply = await Call(HttpMethod.Get, $"repos/{name}/contents/campaign.md", token, null, cancel);
        // An empty repository has nothing to find either.
        if (reply.StatusCode == HttpStatusCode.NotFound) return (null, false);
        if (reply.StatusCode == HttpStatusCode.Unauthorized) reply.EnsureSuccessStatusCode();
        // One repository that GitHub won't open must not hide the others.
        if (!reply.IsSuccessStatusCode) return (null, true);
        var file = await reply.Content.ReadFromJsonAsync<JsonNode>(cancel);
        var title = "";
        // A folder with this name comes as a list.
        if (file is not JsonObject || (string?)file["type"] != "file") return (null, false);
        try { title = Encoding.UTF8.GetString(Convert.FromBase64String((string?)file["content"] ?? "")).Split('\n').FirstOrDefault(l => l.StartsWith("# "))?[2..].Trim(); }
        catch (FormatException) { }
        return (new(name, string.IsNullOrEmpty(title) ? name.Split('/')[^1] : title, (string)repository["clone_url"]!, (string)repository["default_branch"]!), false);
    }

    /// <summary>A whole list from GitHub, which gives at most 100 at a time.</summary>
    private async Task<List<JsonNode>> Pages(string path, string list, string token, CancellationToken cancel)
    {
        var all = new List<JsonNode>();
        for (var page = 1; ; page++)
        {
            using var reply = await Call(HttpMethod.Get, $"{path}?per_page=100&page={page}", token, null, cancel);
            reply.EnsureSuccessStatusCode();
            var part = (await reply.Content.ReadFromJsonAsync<JsonNode>(cancel))?[list]?.AsArray().OfType<JsonNode>().ToList() ?? [];
            all.AddRange(part);
            if (part.Count < 100) return all;
        }
    }

    private const string Offline = "GitHub couldn't be reached. Check your connection.";
    private const string Again = "The GitHub sign-in has ended. Connect GitHub again.";
    private const string Expired = "The code ran out before it was entered. Get a new one.";

    private DateTimeOffset Now => clock.GetUtcNow();

    private static bool Unreachable(Exception e, CancellationToken cancel) =>
        e is HttpRequestException or JsonException or SignInException || e is TaskCanceledException && !cancel.IsCancellationRequested;

    private Saved From(JsonNode r, string login, long id)
    {
        // Without a renewal the app was set up in a way this code doesn't support.
        if ((string?)r["access_token"] is not { } token || (string?)r["refresh_token"] is not { } refresh) throw new SignInException("incomplete");
        return new(token, Now.AddSeconds((int?)r["expires_in"] ?? 0), refresh, Now.AddSeconds((int?)r["refresh_token_expires_in"] ?? 0), login, id);
    }

    private async Task<JsonNode> Ask(string url, Dictionary<string, string> fields, CancellationToken cancel)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        ask.Headers.Accept.Add(new("application/json"));
        ask.Headers.UserAgent.Add(new ProductInfoHeaderValue("Fractal-Stories", null));
        using var reply = await http.SendAsync(ask, cancel);
        // Some refusals come with an error status, and say why in the same way.
        if ((int)reply.StatusCode >= 500) throw new HttpRequestException("unavailable");
        return await reply.Content.ReadFromJsonAsync<JsonNode>(cancel) ?? throw new SignInException("empty");
    }

    private async Task<HttpResponseMessage> Call(HttpMethod method, string path, string token, JsonNode? body, CancellationToken cancel)
    {
        using var ask = new HttpRequestMessage(method, $"https://api.github.com/{path}") { Content = body is null ? null : JsonContent.Create(body) };
        ask.Headers.Accept.Add(new("application/vnd.github+json"));
        ask.Headers.UserAgent.Add(new ProductInfoHeaderValue("Fractal-Stories", null));
        ask.Headers.Authorization = new("Bearer", token);
        return await http.SendAsync(ask, cancel);
    }

    private Saved? Current
    {
        get
        {
            if (read) return saved;
            try
            {
                if (File.Exists(file)) saved = JsonSerializer.Deserialize<Saved>(protector.Unprotect(File.ReadAllText(file)));
                else if (old is not null && File.Exists(old.File)) Adopt(old);
            }
            // Copied from another PC or damaged, so it can't be used. The GM connects again.
            catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException) { }
            read = true;
            return saved;
        }
    }

    /// <summary>Moves a sign-in from its old place. The old one is removed only once the new one can be read.</summary>
    private void Adopt(OldSignIn old)
    {
        if (JsonSerializer.Deserialize<Saved>(old.Protector.Unprotect(File.ReadAllText(old.File))) is not { } found) return;
        saved = found;
        Keep(found);
        if (JsonSerializer.Deserialize<Saved>(protector.Unprotect(File.ReadAllText(file))) != found) return;
        File.Delete(old.File);
        var folder = Path.GetDirectoryName(old.File)!;
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    private void Keep(Saved s)
    {
        (saved, read) = (s, true);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, protector.Protect(JsonSerializer.Serialize(s)));
        File.Move(temp, file, overwrite: true);
    }

    private void Forget()
    {
        (saved, read) = (null, true);
        File.Delete(file);
        // Otherwise the next start would bring it back.
        if (old is not null) File.Delete(old.File);
    }
}
