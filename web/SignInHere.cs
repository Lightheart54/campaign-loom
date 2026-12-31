using CampaignLoom.Modules.GitHub;
using Microsoft.JSInterop;

namespace CampaignLoom.Web;

/// <summary>
/// Keeps the sign-in to GitHub in this browser. Only pages of campaignloom.net can read it, so nothing there may run a script from another site.
/// The rules in index.html see to that.
/// </summary>
public sealed class SignInHere(IJSRuntime js) : ISignInPlace
{
    private const string Name = "campaign-loom:github";
    private readonly IJSInProcessRuntime js = (IJSInProcessRuntime)js;

    public string? Read() => Try(() => js.Invoke<string?>("localStorage.getItem", Name));
    public void Write(string text) => Try(() => { js.InvokeVoid("localStorage.setItem", Name, text); return ""; });
    public void Clear() => Try(() => { js.InvokeVoid("localStorage.removeItem", Name); return ""; });

    // A browser that keeps nothing still lets the GM in until the page is closed.
    private static string? Try(Func<string?> what)
    {
        try { return what(); }
        catch (JSException) { return null; }
    }
}
