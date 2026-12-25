using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuotaBar.Domain;

namespace QuotaBar.Providers;

public sealed record ClaudeWindow(decimal Used, DateTimeOffset Reset)
{
    public bool Valid(DateTimeOffset at, TimeSpan span) =>
        Used is >= 0 and <= 100 && Reset > at && Reset - at <= span + TimeSpan.FromMinutes(5);
}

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
