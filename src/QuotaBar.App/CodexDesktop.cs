using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using QuotaBar.Providers;

namespace QuotaBar.App;

// A desktop profile has two separate stores: CLI identity and Electron session.
// Never choose a window by its title, display alias or position on the bar.
internal sealed record CodexDesktop(string Name, string Home, string UserData) : DesktopChat("Codex")
{
    private const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI-Profiles");

    internal static CodexDesktop? Resolve(string home)
    {
        if (!Path.IsPathFullyQualified(home)) return null;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
        var name = Path.GetFileName(Path.GetDirectoryName(path));
        var profile = FromName(name);
        return profile != null && path.Equals(profile.Home, StringComparison.OrdinalIgnoreCase) ? profile : null;
    }

    internal static CodexDesktop? FromName(string? name)
    {
        if (string.IsNullOrEmpty(name) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) return null;
        var folder = Path.Combine(Root, name);
        return new(name, Path.Combine(folder, "codex-home"), Path.Combine(folder, "user-data"));
    }

    internal static CodexDesktop? ForCard(LocalProfiles profiles, Guid id)
    {
        var account = profiles.Codex.FirstOrDefault(p => p.Key == id && !p.Hidden && !p.Archived);
        return account == null ? null : Resolve(account.Home);
    }

    // A standard CLI home has no Electron directory. Only consider running Store clients
    // with an exact OpenAI-Profiles layout, excluding homes already paired to other cards.
    internal static CodexDesktop? Candidate(string path, LocalProfiles profiles)
    {
        var name = Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)));
        var target = FromName(name);
        return target != null && target.UserData.Equals(Path.TrimEndingDirectorySeparator(path),
            StringComparison.OrdinalIgnoreCase) && !profiles.Codex.Any(p =>
            target.Home.Equals(Path.TrimEndingDirectorySeparator(p.Home), StringComparison.OrdinalIgnoreCase))
            ? target : null;
    }

    internal static CodexDesktop[] RunningCandidates(LocalProfiles profiles)
    {
        var targets = new HashSet<CodexDesktop>();
        foreach (var (pid, command) in Browsers())
        {
            if (UserDataArgument(command) is not string path || Candidate(path, profiles) is not { } target ||
                !target.Available) continue;
            try
            {
                using var process = Process.GetProcessById(pid);
                if (InPackage(process, Family)) targets.Add(target);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
        }
        return targets.ToArray();
    }

    protected override bool Available => Directory.Exists(Home) && Directory.Exists(UserData);

    internal bool Matches(string command) =>
        UserData.Equals(UserDataArgument(command), StringComparison.OrdinalIgnoreCase);

    private static string? UserDataArgument(string command)
    {
        var argv = CommandLineToArgvW(command, out int count);
        if (argv == 0) return null;
        try
        {
            string? found = null;
            for (int i = 1; i < count; i++)
            {
                var arg = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
                if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase)) return null;
                const string key = "--user-data-dir=";
                if (!arg.StartsWith(key, StringComparison.OrdinalIgnoreCase)) continue;
                if (found != null || !Path.IsPathFullyQualified(arg[key.Length..])) return null;
                found = Path.TrimEndingDirectorySeparator(arg[key.Length..]);
            }
            return found;
        }
        finally { LocalFree(argv); }
    }

    private static IEnumerable<(int Id, string Command)> Browsers()
    {
        using var self = Process.GetCurrentProcess();
        using var search = new ManagementObjectSearcher(
            $"SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='ChatGPT.exe' AND SessionId={self.SessionId}");
        search.Options.Timeout = TimeSpan.FromSeconds(3);
        using var processes = search.Get();
        foreach (ManagementObject item in processes)
        {
            using (item)
                if (item["CommandLine"] is string command)
                    yield return ((int)(uint)item["ProcessId"], command);
        }
    }

    internal override nint FindWindow()
    {
        foreach (var (pid, command) in Browsers())
        {
            if (!Matches(command)) continue;
            try
            {
                using var process = Process.GetProcessById(pid);
                if (InPackage(process, Family) && process.MainWindowHandle != 0) return process.MainWindowHandle;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
        }
        return 0;
    }

    // Invoke the same executable inside the Store package. Only a validated folder
    // name crosses the boundary. Do not execute .cmd files from profile folders.
    internal ProcessStartInfo Activation()
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
            @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                $"Invoke-CommandInDesktopPackage -PackageFamilyName {Family} -AppId App " +
                "-Command $env:QB_EXE -Args $env:QB_ARGS -PreventBreakaway -ErrorAction Stop" }
        };
        info.Environment["QB_EXE"] = Environment.ProcessPath!;
        info.Environment["QB_ARGS"] = "--codex-desktop " + Name;
        return info;
    }

    // Called only by the short-lived package helper, before the single-instance lock.
    internal static bool StartInPackage(string name)
    {
        var profile = FromName(name);
        using var self = Process.GetCurrentProcess();
        if (profile is not { Available: true } || !InPackage(self, Family)) return false;
        var location = new StringBuilder(1024);
        int size = location.Capacity;
        if (GetCurrentPackagePath(ref size, location) != 0) return false;
        var app = Path.Combine(location.ToString(), "app");
        var info = new ProcessStartInfo(Path.Combine(app, "ChatGPT.exe"))
        {
            UseShellExecute = false, WorkingDirectory = app,
            ArgumentList = { "--user-data-dir=" + profile.UserData }
        };
        info.Environment["CODEX_HOME"] = profile.Home;
        using var process = Process.Start(info);
        return process != null;
    }

    protected override async Task<bool> LaunchAsync(CancellationToken token)
    {
        using var launcher = Process.Start(Activation());
        if (launcher == null) return false;
        await launcher.WaitForExitAsync(token);
        return launcher.ExitCode == 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackagePath(ref int length, StringBuilder path);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
