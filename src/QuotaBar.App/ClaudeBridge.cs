using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using QuotaBar.Application;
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

    private static ProcessStartInfo Command(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo(Cli, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false), StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        // API keys or an outer Claude session must not replace the subscription sign-in.
        // CLAUDE_CONFIG_DIR stays unset on purpose. Even with the default path it makes the CLI read
        // ~/.claude/.claude.json, which lacks the account saved by a normal sign-in to ~/.claude.json.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(key);
        return start;
    }

    internal static bool Installed => File.Exists(Cli);

    // Control requests only. No user message is ever written, so the model cannot be called.
    // Safe mode also keeps the user's hooks, plugins and MCP servers from starting.
    internal static async Task<ClaudeReading> UsageAsync(CancellationToken token)
    {
        if (!Installed) return new(null, ReadError.Unavailable);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        Directory.CreateDirectory(PersonalFiles.Root);
        using var app = new Process
        {
            StartInfo = Command(PersonalFiles.Root, "-p", "--input-format", "stream-json", "--output-format", "stream-json",
                "--verbose", "--no-session-persistence", "--safe-mode", "--tools", "")
        };
        bool started = false;
        try
        {
            started = app.Start();
            _ = app.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await app.StandardInput.WriteAsync(
                """{"type":"control_request","request_id":"init","request":{"subtype":"initialize"}}""" + "\n" +
                """{"type":"control_request","request_id":"usage","request":{"subtype":"get_usage","skip_behaviors":true}}""" + "\n");
            await app.StandardInput.FlushAsync(timeout.Token);
            while (await app.StandardOutput.ReadLineAsync(timeout.Token) is string line)
                if (ClaudeLimits.ParseUsage(line, "usage", DateTimeOffset.UtcNow) is { } reading) return reading;
            return new(null, ReadError.Unavailable);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or
            System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return new(null, ex is OperationCanceledException ? ReadError.Timeout : ReadError.Unavailable);
        }
        finally
        {
            try
            {
                if (started)
                {
                    app.StandardInput.Close();
                    if (!app.WaitForExit(0)) app.Kill(true);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    internal static async Task<string?> IdentityAsync(Guid key, CancellationToken token)
    {
        if (!Installed) return null;
        var start = Command(Home, "auth", "status", "--json");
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
