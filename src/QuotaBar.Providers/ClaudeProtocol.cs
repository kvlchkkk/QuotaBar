using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuotaBar.Application;
using QuotaBar.Domain;

namespace QuotaBar.Providers;

// An untouched window has no reset time yet. It starts with the first message.
public sealed record ClaudeWindow(decimal Used, DateTimeOffset? Reset)
{
    public bool Valid(DateTimeOffset at, TimeSpan span) => Used is >= 0 and <= 100 &&
        (Reset is { } reset ? reset > at && reset - at <= span + TimeSpan.FromMinutes(5) : Used == 0);
}

public sealed record ClaudeReading(ClaudeLimits? Limits, ReadError Error = ReadError.None);

public sealed record ClaudeLimits(ClaudeWindow? Short, ClaudeWindow? Weekly)
{
    public bool Valid(DateTimeOffset at) => (Short != null || Weekly != null)
        && Short?.Valid(at, TimeSpan.FromHours(5)) != false
        && Weekly?.Valid(at, TimeSpan.FromDays(7)) != false;

    public static WindowChange Change(WindowKey key, ClaudeWindow? window) =>
        window == null ? new(key, null) : new(key, new(Used: window.Used), window.Reset);

    // Nothing outside these two rate windows is retained from the status line.
    public static ClaudeLimits? Parse(ReadOnlyMemory<byte> input, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(input);
            if (!doc.RootElement.TryGetProperty("rate_limits", out var limits)) return null;
            ClaudeWindow? Read(string key)
            {
                if (!limits.TryGetProperty(key, out var item) || item.ValueKind == JsonValueKind.Null) return null;
                if (!item.TryGetProperty("used_percentage", out var used) ||
                    !item.TryGetProperty("resets_at", out var reset)) return null;
                var at = DateTimeOffset.FromUnixTimeSeconds(reset.GetInt64());
                return at <= now ? null : new(used.GetDecimal(), at);
            }
            var value = new ClaudeLimits(Read("five_hour"), Read("seven_day"));
            return value.Valid(now) ? value : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
        { return null; }
    }

    // Reply to the CLI control request get_usage. Null means the line answers something else.
    public static ClaudeReading? ParseUsage(string line, string id, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) ||
                type.GetString() != "control_response" || !root.TryGetProperty("response", out var reply) ||
                !reply.TryGetProperty("request_id", out var request) || request.GetString() != id) return null;
            if (!reply.TryGetProperty("subtype", out var status) || status.GetString() != "success")
                return new(null, ReadError.Incompatible);
            if (!reply.TryGetProperty("response", out var body) ||
                !body.TryGetProperty("rate_limits", out var limits) || limits.ValueKind != JsonValueKind.Object)
                return new(null, ReadError.Unavailable);
            ClaudeWindow? Read(string key)
            {
                if (!limits.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("utilization", out var used) || used.ValueKind != JsonValueKind.Number) return null;
                var spent = Math.Clamp(used.GetDecimal(), 0, 100);
                if (!item.TryGetProperty("resets_at", out var reset) || reset.ValueKind == JsonValueKind.Null)
                    return spent == 0 ? new(0, null) : null;
                var at = DateTimeOffset.Parse(reset.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                return at <= now ? null : new(spent, at);
            }
            var value = new ClaudeLimits(Read("five_hour"), Read("seven_day"));
            return value.Valid(now) ? new(value) : new(null, ReadError.InvalidData);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
        { return new(null, ReadError.InvalidData); }
    }

    public static string? Owner(string json, Guid key)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string? Field(string name) => root.TryGetProperty(name, out var value) ? value.GetString()?.Trim() : null;
        if (!root.TryGetProperty("loggedIn", out var login) || login.ValueKind != JsonValueKind.True ||
            Field("authMethod") != "claude.ai" || Field("email") is not { Length: > 0 } email) return null;
        var scope = Field("orgId") ?? Field("organizationId") ?? "";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{key:N}\n{email.ToLowerInvariant()}\n{scope}")));
    }
}
