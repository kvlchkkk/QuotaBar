using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using QuotaBar.Application;
using QuotaBar.Domain;

namespace QuotaBar.Providers;

internal sealed record ClientReading(string LoginTag, string AccountTag, string Stamp,
    DateTimeOffset Observed, ImmutableArray<WindowChange> Changes, long Sent, long Received);

internal sealed class CodexClient(TimeProvider clock, int participants = 3)
{
    // Bound the wait so a failed, sleeping or rate-limited peer cannot block healthy clients.
    private sealed class Round(int count)
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _remaining = count;
        public int Participants { get; set; }
        public void Arrive()
        {
            if (Interlocked.Decrement(ref _remaining) == 0) _ready.TrySetResult();
        }

        public async Task WaitAsync(CancellationToken token)
        {
            try { await _ready.Task.WaitAsync(TimeSpan.FromSeconds(2), token); }
            catch (TimeoutException) { _ready.TrySetResult(); }
        }
    }

    private readonly object _gate = new();
    private Round? _round;
    private long _opened;

    internal static readonly string Executable = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "OpenAI", "Codex", "bin", "codex.exe");

    internal static ProcessStartInfo Options(string home, string cwd)
    {
        var info = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "app-server", "--stdio", "-c", "analytics.enabled=false" }
        };
        info.Environment.Clear();
        foreach (var key in new[] { "SYSTEMROOT", "WINDIR", "USERPROFILE", "LOCALAPPDATA", "APPDATA",
            "TEMP", "TMP", "PATH", "PATHEXT", "PROGRAMDATA", "HOMEDRIVE", "HOMEPATH", "COMSPEC",
            "PROGRAMFILES", "PROGRAMFILES(X86)", "NUMBER_OF_PROCESSORS", "USERNAME", "USERDOMAIN",
            "PROCESSOR_ARCHITECTURE" })
            if (Environment.GetEnvironmentVariable(key) is string value) info.Environment[key] = value;
        info.Environment["CODEX_HOME"] = home;
        return info;
    }

    private async Task<JsonElement> Call(Process app, int id, string method, object args, CancellationToken token)
    {
        var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = args });
        await app.StandardInput.WriteLineAsync(line.AsMemory(), token);
        while (await app.StandardOutput.ReadLineAsync(token) is string input)
        {
            if (input.Length > 4_194_304) throw new ClientFailure(ReadError.InvalidData);
            using var doc = JsonDocument.Parse(input);
            var r = doc.RootElement;
            if (r.TryGetProperty("method", out _) || !r.TryGetProperty("id", out var number) ||
                number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out int n) || n != id) continue;
            if (r.TryGetProperty("error", out var error)) throw CodexProtocol.Error(error, clock.GetUtcNow());
            return r.GetProperty("result").Clone();
        }
        throw new ClientFailure(ReadError.Unavailable);
    }

    internal Task<ClientReading> ReadAsync(string home, CancellationToken cancellation)
    {
        Round round;
        lock (_gate)
        {
            if (_round == null || _round.Participants >= participants || Stopwatch.GetElapsedTime(_opened).TotalSeconds > 1)
            {
                _round = new Round(participants);
                _opened = Stopwatch.GetTimestamp();
            }
            round = _round;
            round.Participants++;
        }
        return Task.Run(async () =>
        {
            bool arrived = false;
            try
            {
                return await ReadProcess(home, cancellation, async token =>
                {
                    arrived = true;
                    round.Arrive();
                    await round.WaitAsync(token);
                });
            }
            finally { if (!arrived) round.Arrive(); }
        }, cancellation);
    }

    private async Task<ClientReading> ReadProcess(string home, CancellationToken cancellation,
        Func<CancellationToken, Task> ready)
    {
        if (!Directory.Exists(home) || !File.Exists(Executable)) throw new ClientFailure(ReadError.Unavailable);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        var token = limit.Token;
        var folder = Directory.CreateTempSubdirectory("QuotaBar-");
        using var app = new Process { StartInfo = Options(home, folder.FullName) };
        bool started = false;
        void Stop()
        {
            try { if (started && !app.HasExited) app.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }
        try
        {
            token.ThrowIfCancellationRequested();
            started = app.Start();
            using var abort = token.Register(Stop);
            _ = app.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            app.StandardInput.AutoFlush = true;
            await Call(app, 1, "initialize", new { clientInfo = new { name = "quotabar", title = "QuotaBar", version = "0.9.1" } }, token);
            await app.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"initialized","params":{}}""".AsMemory(), token);
            var before = CodexProtocol.Identity(await Call(app, 2, "account/read", new { refreshToken = false }, token));
            await ready(token);
            long sent = Stopwatch.GetTimestamp();
            var snapshot = await Call(app, 3, "account/rateLimits/read", new { excludeResetCreditDetails = true }, token);
            long received = Stopwatch.GetTimestamp();
            var observed = clock.GetUtcNow();
            var after = CodexProtocol.Identity(await Call(app, 4, "account/read", new { refreshToken = false }, token));
            var id = CodexProtocol.Text(snapshot, "accountId");
            if (before != after || string.IsNullOrWhiteSpace(id)) throw new ClientFailure(ReadError.IdentityMismatch);
            return new(CodexProtocol.Fingerprint(before.Login), CodexProtocol.Fingerprint(id),
                CodexProtocol.Fingerprint(id, before.Login, before.Workspace), observed,
                CodexProtocol.Parse(snapshot), sent, received);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new ClientFailure(ReadError.Timeout);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or
            InvalidOperationException or ArgumentOutOfRangeException or OverflowException)
        { throw new ClientFailure(ReadError.Incompatible); }
        finally
        {
            if (started)
            {
                try
                {
                    app.StandardInput.Close();
                    using var grace = new CancellationTokenSource(700);
                    await app.WaitForExitAsync(grace.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException) { Stop(); }
            }
            try { folder.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
