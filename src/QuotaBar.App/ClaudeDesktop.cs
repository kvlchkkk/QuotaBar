using System.ComponentModel;
using System.Diagnostics;

namespace QuotaBar.App;

// Link identifies the current QuotaBar connection. It is never passed to Desktop.
internal sealed record ClaudeDesktop(Guid Link) : DesktopChat("Claude Desktop")
{
    private const string Current = "AnthropicPBC.Claude_fnn82j28hfe8t";
    private const string Legacy = "Claude_pzs8sxrjxfjjc";

    internal override nint FindWindow()
    {
        using var self = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName("Claude");
        try
        {
            foreach (string family in new[] { Current, Legacy })
            foreach (var process in processes)
            {
                try
                {
                    // Claude Code also uses claude.exe. Only accept the Windows app in this session.
                    if (process.SessionId == self.SessionId && process.MainWindowHandle != 0 &&
                        InPackage(process, family)) return process.MainWindowHandle;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            }
            return 0;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    protected override Task<bool> LaunchAsync(CancellationToken token) => Task.Run(() =>
    {
        // Shell activation can succeed without returning a new process (e.g. hidden in the tray).
        foreach (string family in new[] { Current, Legacy })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var launcher = Process.Start(new ProcessStartInfo(@"shell:AppsFolder\" + family + "!Claude")
                    { UseShellExecute = true });
                return true;
            }
            catch (Win32Exception) when (family == Current) { }
        }
        return false;
    }, token);
}
