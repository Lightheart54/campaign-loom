using System.Diagnostics;

namespace CampaignLoom.Tests;

internal static class StandIn
{
    /// <summary>
    /// Writes a shell script that a test runs in place of a real program. Another program writes the file, because on Linux a file can't be
    /// run while it is open for writing. If this one wrote it, a program that another test starts at that moment could keep it open.
    /// </summary>
    public static void Write(string file, string script)
    {
        using var p = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "cat > \"$1\" && chmod 700 \"$1\"", "sh", file]) { RedirectStandardInput = true })!;
        p.StandardInput.Write(script);
        p.StandardInput.Close();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new IOException($"{file} couldn't be written.");
    }
}
