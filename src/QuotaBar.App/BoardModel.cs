using System.Globalization;
using QuotaBar.Application;
using QuotaBar.Domain;
using QuotaBar.Providers;

namespace QuotaBar.App;

public enum SortBy { Profile, Session, Week, Reset }

public sealed record Meter(string Label, decimal? Remaining, string Text, string Tone,
    string Date, string Until, DateTimeOffset? Deadline)
{
    internal static string ToneFor(decimal? value) => value switch
    {
        >= 60 => "Good", >= 30 => "Mid", >= 10 => "Low", >= 0 => "Bad", _ => "Dim"
    };

    public string Brief { get; init; } = "";
    public double WidthFraction => (double)(Remaining ?? 0m) / 100;
}

public sealed record Card(Guid Id, int Slot, string Service, string Alias, bool Manual, string Note,
    Meter Short, Meter Weekly, string TimeLabel, bool Expanded, string Source, string AccessibleName,
    bool Live = false, bool ClaudeLinked = false, string? ChatApp = null)
{
    public bool HasMeters => Short.Remaining.HasValue || Weekly.Remaining.HasValue;
    public bool ShowDescription => !HasMeters;
    public string Description { get; init; } = "";
}

public sealed record BoardModel(Card[] Cards, string NextProfile, string Countdown, string Reset, double Fraction,
    string LastRead)
{
    public static BoardModel Build(IBoardSession session, bool en, bool privacy, Guid? expanded = null,
        SortBy sort = SortBy.Profile, bool reverse = false)
    {
        var now = session.Now;
        var live = session as LiveSession;
        string T(string ru, string english) => en ? english : ru;
        var culture = CultureInfo.GetCultureInfo(T("ru-RU", "en-GB"));
        string Date(DateTimeOffset? when) => when?.ToLocalTime().ToString("d MMM · HH:mm", culture) ?? "—";
        string TimeLeft(DateTimeOffset? deadline)
        {
            if (deadline is null) return "—";
            var minutes = Math.Max(0, (int)Math.Ceiling((deadline.Value - now).TotalMinutes));
            var days = minutes / 1440;
            var hours = minutes % 1440 / 60;
            if (days > 0) return T($"{days} д {hours} ч", $"{days}d {hours}h");
            if (hours > 0) return T($"{hours} ч {minutes % 60} мин", $"{hours}h {minutes % 60}m");
            return T($"{minutes} мин", $"{minutes}m");
        }

        // Short countdown for the taskbar. Without a known deadline the window length is shown instead.
        string Brief(DateTimeOffset? deadline, WindowKey key)
        {
            if (deadline is null) return key == Demo.Short ? T("5ч", "5h") : T("7д", "7d");
            var minutes = Math.Max(0, (int)Math.Ceiling((deadline.Value - now).TotalMinutes));
            var (days, hours) = (minutes / 1440, minutes % 1440 / 60);
            const char thin = '\u2009';
            if (days > 0) return T($"{days}д{thin}{hours}ч", $"{days}d{thin}{hours}h");
            if (hours > 0) return T($"{hours}ч{thin}{minutes % 60}м", $"{hours}h{thin}{minutes % 60}m");
            return T($"{minutes}м", $"{minutes}m");
        }

        Meter Read(PoolSnapshot pool, WindowKey key, string label)
        {
            var observation = pool.Windows.SingleOrDefault(o => o.Change.Key == key);
            var pct = observation?.CurrentPercent(now);
            var tone = Meter.ToneFor(pct);
            var reset = observation?.Change.ResetsAt;
            var valid = pct != null ? reset : null;
            var text = pct switch { null => "—", > 0 and < 1 => "<1%", _ => $"{pct:0.#}%" };
            return new(label, pct, text, tone, Date(reset), TimeLeft(valid), valid) { Brief = Brief(valid, key) };
        }

        Card Create(PoolSnapshot pool, int i)
        {
            var binding = pool.Sources[0];
            bool manual = binding.Mode != CaptureMode.Pull; // The pencil remains available in event mode.
            bool linked = binding.Mode == CaptureMode.Event;
            bool automatic = linked && pool.Windows.Any(w => w.Origin == Origin.Provider);
            var service = manual ? "Claude" : "Codex";
            int number = live == null ? (i > 3 ? i : i + 1) : Array.FindIndex(live.Profiles.Codex, p => p.Key == binding.Id) + 1;
            var alias = privacy ? (manual ? "CL1" : $"C{number}") :
                live != null ? live.Catalog.Accounts[i].Alias : i switch
                {
                    0 => T("Основной", "Main"),
                    1 => T("Рабочий", "Work"),
                    2 => T("Личный", "Personal"),
                    3 => T("Вручную", "Manual"),
                    4 => T("Исследовательская группа с длинным названием", "Research group with a long account name"),
                    _ => T("Резервный", "Reserve")
                };
            var result = live?.Results.GetValueOrDefault(binding.Id);
            var error = linked && live != null && (automatic || pool.Windows.IsEmpty)
                ? live.ClaudeError : result?.Error ?? ReadError.None;
            if (error is ReadError.IdentityMismatch or ReadError.SignInRequired or ReadError.Forbidden)
                pool = pool with { Windows = [] };
            var a = Read(pool, Demo.Short, T("5 часов", "5 hours"));
            var b = Read(pool, Demo.Weekly, T("Неделя", "Weekly"));
            var observed = pool.Windows.FirstOrDefault();
            var state = observed?.StateAt(now);
            var note = error switch
            {
                ReadError.IdentityMismatch => T("Другой вход", "Login changed"),
                ReadError.SignInRequired => T("Нужен вход", "Sign in"),
                ReadError.Forbidden => T("Нет доступа", "Forbidden"),
                ReadError.RateLimited => T("Пауза 429", "Paused 429"),
                ReadError.Timeout => T("Тайм-аут", "Timeout"),
                ReadError.InvalidData or ReadError.Incompatible => T("Формат", "Format"),
                ReadError.Offline => T("Нет связи", "Offline"),
                ReadError.StorageFailure => T("База данных", "Storage"),
                ReadError.Unavailable => T("Нет ответа", "Unavailable"),
                _ => ""
            };
            if (note.Length == 0) note = state switch
            {
                Freshness.Stale => T("Устарело", "Stale"),
                _ when pool.Windows.Any(w => w.StateAt(now) == Freshness.AwaitingConfirmation) => T("Ждём данных", "Pending"),
                null when linked => T("Ждём ответа", "Waiting"),
                null when live != null && !manual => T("Проверка…", "Checking…"),
                null when !manual => T("Нет связи", "Offline"),
                null => T("Нет данных", "No data"),
                _ when live != null && pool.Windows.Any(w => w.Change.UsageAllowed == false) => T("Ограничено", "Restricted"),
                _ when live != null && (a.Remaining == null || b.Remaining == null) => T("Частично", "Partial"),
                _ when automatic => T("Авто", "Auto"),
                _ when live != null && manual => T("Вручную", "Manual"),
                _ => a.Remaining == 0 || b.Remaining == 0 ? T("Исчерпан", "Depleted") : ""
            };
            var time = observed?.ObservedAt.ToLocalTime().ToString(live == null ? "HH:mm" : "d MMM HH:mm", culture);
            var source = automatic || (linked && observed == null) ? "Claude Code" : manual ? T("Ручной ввод", "Manual entry") : live == null ? T("Демоданные", "Demo data")
                : (error != ReadError.None || result == null) && time != null ? T("Кэш", "Cache") : "Codex CLI";
            if (time != null) source += " · " + time;
            if (linked && live?.ClaudeRetryAt is { } retryAt && retryAt > now)
                source += T(" · Повтор в ", " · Retry at ") + retryAt.ToLocalTime().ToString("HH:mm");
            if (result?.RetryAfter is { } retry && retry > now)
                source += T(" · Повтор после ", " · Retry after ") + retry.ToLocalTime().ToString("HH:mm");
            return new(binding.Id, i, service, alias, manual, note, a, b,
                note.Length > 0 ? note : a.Until, binding.Id == expanded, source,
                $"{service}, {alias}, {a.Label} {a.Text}, {b.Label} {b.Text}, {note}", live != null, linked,
                live == null ? null : DesktopChat.ForCard(live, binding.Id)?.AppName)
            {
                Description = error switch
                {
                    ReadError.Incompatible or ReadError.InvalidData => T("Не удалось распознать лимиты.", "Unrecognized limit data."),
                    ReadError.Offline or ReadError.Timeout => T("Проверьте подключение к сети.", "Check your network connection."),
                    ReadError.IdentityMismatch or ReadError.SignInRequired => T("Проверьте вход в профиль.", "Check account sign-in."),
                    _ when state == Freshness.Stale => T("Последние лимиты устарели.", "Previous limits are out of date."),
                    _ when manual && !linked => T("Введите остатки вручную.", "Enter remaining limits manually."),
                    _ => T("Нет актуальных значений.", "No current limits.")
                }
            };
        }

        var rows = session.Pools.Select(Create).Where(c => live == null ||
            !live.Profiles.Codex.Any(p => p.Key == c.Id && p.Hidden)).ToArray();
        var next = rows.SelectMany(card => new[] { (card, meter: card.Short), (card, meter: card.Weekly) })
            .Where(x => x.meter.Deadline > now).OrderBy(x => x.meter.Deadline).FirstOrDefault();
        var profile = next.card == null ? T("Нет срока сброса", "No reset time") :
            $"{next.card.Service} · {next.card.Alias}";
        var end = next.meter?.Deadline;
        var duration = next.meter == next.card?.Weekly ? 7 * 24 * 60 : 300;
        var fraction = end == null ? 0 : Math.Clamp(1 - (end.Value - now).TotalMinutes / duration, 0, 1);
        if (sort == SortBy.Profile)
        {
            if (reverse) Array.Reverse(rows);
        }
        else
        {
            decimal? Key(Card card) => sort switch
            {
                SortBy.Session => card.Short.Remaining,
                SortBy.Week => card.Weekly.Remaining,
                _ => card.Short.Deadline?.UtcTicks
            };
            rows = rows.OrderBy(c => Key(c) == null)
                .ThenBy(c => reverse ? -Key(c) : Key(c)).ToArray();
        }
        string last = session.LastRefresh?.ToLocalTime().ToString("HH:mm:ss", culture) ?? "—";
        string status = T($"Codex обновлён в {last}", $"Codex updated at {last}");
        if (live != null)
        {
            int ok = live.Results.Values.Count(r => r.Error == ReadError.None);
            status = live.Profiles.ActiveCount == 0 ? T("Добавьте Codex в настройках", "Add Codex in settings")
                : live.Reading ? T("Проверяем Codex…", "Checking Codex…")
                : live.Results.Count == 0 ? T("Локальные данные", "Local data")
                : ok == 0 ? T("Codex · нет новых данных", "Codex · no new data")
                : $"Codex · {ok}/{live.Profiles.ActiveCount} · {last}";
        }
        return new(rows, profile, TimeLeft(end), Date(end), fraction, status);
    }
}
