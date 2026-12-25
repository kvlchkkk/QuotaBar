using System.Diagnostics;
using QuotaBar.Application;
using QuotaBar.Domain;

namespace QuotaBar.Providers;

public sealed record CodexProfile(Guid Key, string Alias, string Home, string Stamp);
public sealed record LocalProfiles(CodexProfile[] Codex, Guid ClaudeKey, string ClaudeAlias)
{
    public Catalog Catalog()
    {
        if (Codex is not { Length: 3 } || Codex.Any(p => p == null || string.IsNullOrWhiteSpace(p.Alias)
            || !Path.IsPathFullyQualified(p.Home) || p.Stamp is not { Length: 64 }) ||
            Codex.Select(p => p.Stamp).Distinct().Count() != 3 ||
            Codex.Select(p => p.Home).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3)
            throw new InvalidDataException("Expected three bound profiles.");
        var accounts = Codex.Select(p => new Account(p.Key, p.Alias)).Append(new(ClaudeKey, ClaudeAlias)).ToArray();
        return new Catalog(accounts, accounts.Select(a => a.Id == ClaudeKey
            ? new Binding(a.Id, 1, a.Id, "claude", new PoolKey("anthropic", a.Id, a.Id, "plan"),
                CaptureMode.Manual, new Uri("https://claude.ai/settings/usage"))
            : new Binding(a.Id, 1, a.Id, "codex", new PoolKey("openai", a.Id, a.Id, "plan"), CaptureMode.Pull)));
    }

    public static async Task<LocalProfiles> ConnectAsync(string[] homes, string[] aliases, CancellationToken token)
    {
        if (homes.Length != 3 || aliases.Length != 4 || homes.Any(h => !Path.IsPathFullyQualified(h)) ||
            aliases.Any(a => string.IsNullOrWhiteSpace(a) || a.Length > 24 || a.Any(char.IsControl)))
            throw new ArgumentException("Expected three local directories and four short labels.");
        var client = new CodexClient(TimeProvider.System);
        var results = await Task.WhenAll(homes.Select(h => client.ReadAsync(h, token)));
        return Bind(homes, aliases, results);
    }

    internal static LocalProfiles Bind(string[] homes, string[] aliases, ClientReading[] results)
    {
        if (results.Length != 3 || results.Select(r => r.LoginTag).Distinct().Count() != 3 ||
            results.Select(r => r.AccountTag).Distinct().Count() != 3)
            throw new ClientFailure(ReadError.IdentityMismatch);
        var profiles = new LocalProfiles(results.Select((r, i) =>
            new CodexProfile(Guid.NewGuid(), aliases[i], homes[i], r.Stamp)).ToArray(), Guid.NewGuid(), aliases[3]);
        profiles.Catalog();
        return profiles;
    }
}

public sealed class CodexProvider : IQuotaProvider
{
    private readonly Dictionary<Guid, CodexProfile> _profiles;
    private readonly Func<string, CancellationToken, Task<ClientReading>> _read;
    private readonly TimeProvider _clock;
    private readonly Dictionary<Guid, (int Failures, DateTimeOffset Until, ReadResult.Failure Error)> _backoff = new();
    private readonly Dictionary<Guid, (long Sent, long Received)> _times = new();

    public CodexProvider(LocalProfiles profiles, TimeProvider clock)
        : this(profiles, clock, new CodexClient(clock).ReadAsync) { }

    internal CodexProvider(LocalProfiles profiles, TimeProvider clock,
        Func<string, CancellationToken, Task<ClientReading>> read)
    {
        profiles.Catalog();
        _profiles = profiles.Codex.ToDictionary(p => p.Key);
        _read = read;
        _clock = clock;
    }

    public string Client => "codex";
    public Origin Origin => Origin.Provider;

    public void RestoreFailure(RefreshResult failure)
    {
        if (failure.Error == ReadError.None || failure.RetryAfter is not { } until ||
            until <= _clock.GetUtcNow() || !_profiles.ContainsKey(failure.BindingId)) return;
        lock (_backoff) _backoff[failure.BindingId] = (1, until, new ReadResult.Failure(failure.Error, until));
    }

    public double OverlapMilliseconds
    {
        get
        {
            lock (_times) return _times.Count == 3 ? Math.Max(0, _times.Values.Min(t => t.Received)
                - _times.Values.Max(t => t.Sent)) * 1000d / Stopwatch.Frequency : 0;
        }
    }

    public async Task<ReadResult> ReadAsync(ReadRequest request, CancellationToken cancellation)
    {
        var b = request.Binding;
        if (!_profiles.TryGetValue(b.Id, out var profile) || b.Pool.Owner != profile.Key ||
            b.Pool.Scope != profile.Key || b.AccountId != profile.Key || b.Client != Client)
            return new ReadResult.Failure(ReadError.IdentityMismatch);
        lock (_times) _times.Remove(b.Id);
        lock (_backoff)
            if (_backoff.TryGetValue(b.Id, out var paused) && _clock.GetUtcNow() < paused.Until)
                return paused.Error;
        try
        {
            var reading = await _read(profile.Home, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (reading.Stamp != profile.Stamp) throw new ClientFailure(ReadError.IdentityMismatch);
            lock (_times) _times[b.Id] = (reading.Sent, reading.Received);
            lock (_backoff) _backoff.Remove(b.Id);
            return new ReadResult.Success(b.Id, b.Generation, b.Pool, reading.Observed, reading.Changes);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var problem = ex as ClientFailure ?? new ClientFailure(
                ex is TimeoutException or OperationCanceledException ? ReadError.Timeout : ReadError.Unavailable);
            lock (_backoff)
            {
                int count = Math.Min(6, _backoff.GetValueOrDefault(b.Id).Failures + 1);
                var until = _clock.GetUtcNow().AddMinutes(Math.Min(30, 1 << (count - 1)));
                if (problem.Retry > until) until = problem.Retry.Value;
                var error = new ReadResult.Failure(problem.Error, until);
                _backoff[b.Id] = (count, until, error);
                return error;
            }
        }
    }
}
