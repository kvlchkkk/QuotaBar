using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using QuotaBar.Application;

namespace QuotaBar.App;

internal abstract record DesktopChat(string AppName)
{
    internal static DesktopChat? ForCard(LiveSession live, Guid key)
    {
        var profiles = live.Profiles;
        if (key == profiles.ClaudeKey)
            return profiles.ClaudeLink is Guid link && !live.ClaudeBlocked ? new ClaudeDesktop(link) : null;
        return live.Results.GetValueOrDefault(key)?.Error == ReadError.IdentityMismatch
            ? null : CodexDesktop.ForCard(profiles, key);
    }

    protected virtual bool Available => true;
    internal abstract nint FindWindow();
    protected abstract Task<bool> LaunchAsync(CancellationToken token);

    protected static bool InPackage(Process process, string expected)
    {
        var family = new StringBuilder(128);
        int size = family.Capacity;
        return GetPackageFamilyName(process.SafeHandle, ref size, family) == 0 && family.ToString() == expected;
    }

    internal static bool Focus(nint window)
    {
        if (window == 0 || !Native.IsWindowVisible(window)) return false;
        if (Native.IsIconic(window)) ShowWindowAsync(window, 9); // SW_RESTORE
        return Native.GetForegroundWindow() == window || Native.SetForegroundWindow(window);
    }

    internal async Task<nint> OpenAsync(CancellationToken token)
    {
        if (!Available) return 0;
        var existing = await Task.Run(FindWindow, token);
        token.ThrowIfCancellationRequested();
        // Windows can deny foreground transfer even for a visible window.
        // In that case ask the app's single-instance handler to raise its window.
        if (existing != 0 && Focus(existing)) return existing;
        if (!await LaunchAsync(token)) return 0;
        for (int i = 0; i < 24; i++)
        {
            await Task.Delay(400, token);
            var handle = await Task.Run(FindWindow, token);
            if (handle != 0 && (handle != existing || Native.GetForegroundWindow() == handle || i >= 4))
                return handle;
        }
        return 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(SafeProcessHandle process, ref int length, StringBuilder family);
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);
}
