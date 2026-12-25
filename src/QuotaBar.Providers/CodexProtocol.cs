using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuotaBar.Application;
using QuotaBar.Domain;

namespace QuotaBar.Providers;

internal sealed class ClientFailure(ReadError error, DateTimeOffset? retry = null) : Exception
{
    internal ReadError Error => error;
    internal DateTimeOffset? Retry => retry;
}

internal static class CodexProtocol
{
    internal static string? Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static (string Login, string? Workspace) Identity(JsonElement response)
    {
        if (!response.TryGetProperty("account", out var account) || Text(account, "type") != "chatgpt")
            throw new ClientFailure(ReadError.SignInRequired);
        var name = Text(account, "email")?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(name)) throw new ClientFailure(ReadError.IdentityMismatch);
        return (name, Text(account, "workspaceName"));
    }

    internal static string Fingerprint(params string?[] fields) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fields)));

    internal static ImmutableArray<WindowChange> Parse(JsonElement response)
    {
        var bucket = response.GetProperty("rateLimits");
        if (response.TryGetProperty("rateLimitsByLimitId", out var groups) && groups.ValueKind != JsonValueKind.Null)
        {
            if (groups.TryGetProperty("codex", out var codex)) bucket = codex;
            else if (groups.EnumerateObject().Any() && Text(bucket, "limitId") != "codex")
                throw new ClientFailure(ReadError.Incompatible);
        }
        if (Text(bucket, "limitId") is string id && id != "codex")
            throw new ClientFailure(ReadError.Incompatible);
        bool? allowed = response.TryGetProperty("ordinaryUsageAllowed", out var permission) &&
            permission.ValueKind != JsonValueKind.Null ? permission.GetBoolean() : null;
        var windows = new Dictionary<WindowKey, WindowChange>();
        foreach (var name in new[] { "primary", "secondary" })
        {
            if (!bucket.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null) continue;
            if (!item.TryGetProperty("windowDurationMins", out var duration) || duration.ValueKind == JsonValueKind.Null)
                continue;
            var key = duration.GetInt32() switch { 300 => Demo.Short, 10080 => Demo.Weekly, _ => null };
            if (key == null) continue;
            var used = item.GetProperty("usedPercent").GetDecimal();
            if (used is < 0 or > 100 || windows.ContainsKey(key))
                throw new ClientFailure(ReadError.InvalidData);
            DateTimeOffset? reset = null;
            if (item.TryGetProperty("resetsAt", out var date) && date.ValueKind != JsonValueKind.Null)
            {
                var seconds = date.GetInt64();
                if (seconds <= 0) throw new ClientFailure(ReadError.InvalidData);
                reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
            windows.Add(key, new WindowChange(key, new Amount(Used: used), reset, UsageAllowed: allowed));
        }
        if (windows.Count == 0) throw new ClientFailure(ReadError.Incompatible);
        // An omitted window must not inherit a previously cached percentage.
        return [windows.GetValueOrDefault(Demo.Short) ?? new(Demo.Short, null),
                windows.GetValueOrDefault(Demo.Weekly) ?? new(Demo.Weekly, null)];
    }

    internal static ClientFailure Error(JsonElement error, DateTimeOffset now)
    {
        var message = Text(error, "message") ?? "";
        var data = error.TryGetProperty("data", out var value) ? value : default;
        int code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number &&
            c.TryGetInt32(out int parsed) ? parsed : 0;
        bool Has(string term) => message.Contains(term, StringComparison.OrdinalIgnoreCase);
        if (code == 429 || Has("429") || Has("too many requests") || Has("rate limit exceeded"))
        {
            double seconds = 60;
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("retryAfterSeconds", out var delay)
                && delay.ValueKind == JsonValueKind.Number && delay.TryGetDouble(out var number))
                seconds = Math.Clamp(number, 60, 31536000);
            var match = Regex.Match(message, @"(?i)retry-after\s*[:=]\s*(\d{1,9})");
            if (match.Success) seconds = Math.Max(seconds, int.Parse(match.Groups[1].Value));
            return new(ReadError.RateLimited, now.AddSeconds(seconds));
        }
        if (code == 401 || Has("401") || Has("not logged in")) return new(ReadError.SignInRequired);
        if (code == 403 || Has("403")) return new(ReadError.Forbidden);
        if (code is -32601 or -32602) return new(ReadError.Incompatible);
        if (Has("timed out") || Has("timeout")) return new(ReadError.Timeout);
        if (Has("network") || Has("connect") || Has("dns")) return new(ReadError.Offline);
        return new(ReadError.Unavailable);
    }
}
