using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using QuotaBar.Providers;

namespace QuotaBar.App;

internal sealed record ClaudeEvent(Guid Link, DateTimeOffset At, ClaudeLimits Limits);

internal static class ClaudeBridge
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string Config = Path.Combine(Home, ".claude");
    private static readonly string Cli = Path.Combine(Home, ".local", "bin", "claude.exe");
    internal static string Settings => Path.Combine(Config, "settings.json");
    internal static string Inbox(string root) => Path.Combine(root, "claude-event.local.json");

    internal static async Task<string?> IdentityAsync(Guid key, CancellationToken token)
    {
        if (!File.Exists(Cli)) return null;
        var start = new ProcessStartInfo(Cli, "auth status --json")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Home,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        start.Environment["CLAUDE_CONFIG_DIR"] = Config;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(7));
        using var app = new Process { StartInfo = start };
        try
        {
            if (!app.Start()) return null;
            app.StandardInput.Close();
            var drain = app.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var json = await app.StandardOutput.ReadToEndAsync(timeout.Token);
            await app.WaitForExitAsync(timeout.Token);
            await drain;
            return app.ExitCode == 0 ? ClaudeLimits.Owner(json, key) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or
            System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            try { if (!app.HasExited) app.Kill(true); } catch (Exception) { }
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    // Only touch an empty slot or the exact command installed by this connection.
    internal static Action Configure(string path, string executable, Guid link, bool enable)
    {
        var exe = executable.Replace('\\', '/');
        if (exe.Any(c => char.IsControl(c) || "\"$%\u0060!".Contains(c))) throw new InvalidDataException();
        var command = $"\"{exe}\" --claude-status {link:N}";
        var old = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var root = old == null ? new JsonObject() : JsonNode.Parse(File.ReadAllText(path)) as JsonObject
            ?? throw new InvalidDataException();
        var hook = new JsonObject { ["type"] = "command", ["command"] = command };
        if (root.ContainsKey("statusLine") && !JsonNode.DeepEquals(root["statusLine"], hook))
        {
            if (enable) throw new InvalidOperationException("statusLine already in use.");
            return () => { };
        }
        if (enable) root["statusLine"] = hook;
        else if (!root.Remove("statusLine")) return () => { };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true });
        void Replace(byte[]? expected, byte[]? value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if (value != null) File.WriteAllBytes(temp, value);
                if (expected != null && !File.ReadAllBytes(path).SequenceEqual(expected)) throw new IOException();
                if (value == null) File.Delete(path);
                else File.Move(temp, path, expected != null);
            }
            finally { File.Delete(temp); }
        }
        Replace(old, bytes);
        return () => Replace(bytes, old);
    }

    internal static ClaudeEvent? Read(string folder)
    {
        try
        {
            var file = new FileInfo(Inbox(folder));
            if (!file.Exists || file.Length > 4096) return null;
            var data = JsonSerializer.Deserialize<ClaudeEvent>(File.ReadAllBytes(file.FullName));
            return data?.Limits != null && data.Limits.Valid(data.At) ? data : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { return null; }
    }

    // This process can run while the UI is closed. No database or tray access.
    internal static async Task CaptureAsync(Guid link)
    {
        var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrEmpty(dir) && !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)),
                Config, StringComparison.OrdinalIgnoreCase)) return;
        using var input = Console.OpenStandardInput();
        await CollectAsync(link, PersonalFiles.Root, PersonalFiles.Load, IdentityAsync, input, Console.Out, TimeProvider.System);
    }

    internal static async Task CollectAsync(Guid link, string root, Func<LocalProfiles> load,
        Func<Guid, CancellationToken, Task<string?>> identity, Stream input, TextWriter output, TimeProvider clock)
    {
        var profiles = load();
        if (profiles.ClaudeLink != link) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var buffer = new byte[256 * 1024];
        int n = await input.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token);
        if (n == buffer.Length) return;
        var at = clock.GetUtcNow();
        var limits = ClaudeLimits.Parse(buffer.AsMemory(0, n), at);
        if (limits == null)
        {
            output.WriteLine("Claude  5h -  7d -");
            return;
        }
        string Left(ClaudeWindow? w) => w == null ? "-" : $"{100 - w.Used:0.#}%";
        output.WriteLine($"Claude  5h {Left(limits.Short)}  7d {Left(limits.Weekly)}");
        var previous = Read(root);
        if (previous?.Link == link && previous.Limits == limits) return;
        if (profiles.ClaudeOwner == null || await identity(profiles.ClaudeKey, timeout.Token) != profiles.ClaudeOwner)
            return;
        using var gate = new Mutex(false, @"Local\QuotaBar.Claude." + link.ToString("N"));
        try { if (!gate.WaitOne(500)) return; } catch (AbandonedMutexException) { }
        try
        {
            previous = Read(root);
            if (previous?.Link == link && (previous.At >= at || previous.Limits == limits)) return;
            if (load().ClaudeLink == link)
                PersonalFiles.Save(Inbox(root), new ClaudeEvent(link, at, limits));
        }
        finally { gate.ReleaseMutex(); }
    }
}
