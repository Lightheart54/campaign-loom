using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace CampaignLoom.Modules.GitHub;

/// <summary>
/// Keeps the sign-in encrypted in one file outside the library. Old holds the sign-ins of GitHub Apps this app no longer uses. They
/// can't be renewed, so they are only removed, once the GM has connected again.
/// </summary>
public sealed class SignInFile(IDataProtectionProvider protection, string file, IReadOnlyList<string>? old = null) : ISignInPlace
{
    // Changing this would make every saved sign-in unreadable.
    private readonly IDataProtector protector = protection.CreateProtector("CampaignLoom.GitHub.SignIn");

    public string? Read()
    {
        try { return File.Exists(file) ? protector.Unprotect(File.ReadAllText(file)) : null; }
        // Copied from another PC or damaged.
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void Write(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, protector.Protect(text));
        File.Move(temp, file, overwrite: true);
    }

    public void Clear() => File.Delete(file);

    public void Tidy()
    {
        foreach (var gone in old ?? [])
            try { if (File.Exists(gone)) File.Delete(gone); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The next sign-in tries again. */ }
    }
}
