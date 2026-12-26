using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using QuotaBar.Application;
using QuotaBar.Providers;

namespace QuotaBar.App;

internal abstract record DesktopChat(string AppName)
{
    internal static DesktopChat? ForCard(LiveSession live, Guid key)
    {
        var profiles = live.Profiles;
        if (key == profiles.ClaudeKey)
            return profiles.ClaudeLink is Guid link && !live.ClaudeBlocked ? new ClaudeDesktop(link) : null;
        if (live.Results.GetValueOrDefault(key)?.Error == ReadError.IdentityMismatch) return null;
        if (CodexDesktop.ForCard(profiles, key) is { } direct) return direct;
        var profile = profiles.Codex.FirstOrDefault(p => p.Key == key && !p.Hidden && !p.Archived);
        string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        return profile != null && Path.TrimEndingDirectorySeparator(profile.Home).Equals(standard, StringComparison.OrdinalIgnoreCase)
            ? new StandardCodexDesktop(profiles, key, live.DirectoryPath) : null;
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

    internal virtual async Task<nint> OpenAsync(CancellationToken token)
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

// The default CLI home can share an account with an isolated desktop client.
// Never raise a window by alias, index or a guess at which profile is active.
internal sealed record StandardCodexDesktop(LocalProfiles Profiles, Guid Key, string DirectoryPath) : DesktopChat("Codex")
{
    internal override nint FindWindow() => 0;
    protected override Task<bool> LaunchAsync(CancellationToken token) => Task.FromResult(false);

    internal async Task<CodexDesktop?> MatchAsync(CancellationToken token)
    {
        var account = Profiles.Codex.Single(p => p.Key == Key);
        // Remember only the folder name. The association is a hint, never a proof of identity.
        var hint = Path.Combine(DirectoryPath, $"desktop-{Key:N}.local.json");
        if (File.Exists(hint))
        {
            try
            {
                var name = System.Text.Json.JsonSerializer.Deserialize<string>(await File.ReadAllTextAsync(hint, token));
                var known = CodexDesktop.FromName(name);
                if (known != null && CodexDesktop.Candidate(known.UserData, Profiles) != null &&
                    Directory.Exists(known.UserData) && await LocalProfiles.MatchesLoginAsync(known.Home, account.Stamp, token))
                    return known;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        }
        var candidates = await Task.Run(() => CodexDesktop.RunningCandidates(Profiles), token);
        CodexDesktop? verified = null;
        foreach (var target in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (!await LocalProfiles.MatchesLoginAsync(target.Home, account.Stamp, token)) continue;
            if (verified != null) return null;
            verified = target;
        }
        if (verified != null)
        {
            token.ThrowIfCancellationRequested();
            try { PersonalFiles.Save(hint, verified.Name); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return verified;
    }

    internal override async Task<nint> OpenAsync(CancellationToken token)
    {
        var target = await MatchAsync(token);
        token.ThrowIfCancellationRequested();
        return target == null ? 0 : await target.OpenAsync(token);
    }
}
