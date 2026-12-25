using System.Globalization;
using QuotaBar.Application;
using QuotaBar.Domain;
using QuotaBar.Providers;

namespace QuotaBar.App;

public enum SortBy { Profile, Session, Week, Reset }

public sealed record Meter(string Label, decimal? Remaining, string Text, string Tone,
    string Date, string Until, DateTimeOffset? Deadline)
{
    public double WidthFraction => (double)(Remaining ?? 0m) / 100;
}

public sealed record Card(Guid Id, int Slot, string Service, string Alias, bool Manual, string Note,
    Meter Short, Meter Weekly, string TimeLabel, bool Expanded, string Source, string AccessibleName);

public sealed record BoardModel(Card[] Cards, string NextProfile, string Countdown, string Reset, double Fraction,
    string LastRead)
{
    public static BoardModel Build(DemoSession session, bool en, bool privacy, Guid? expanded = null,
        SortBy sort = SortBy.Profile, bool reverse = false)
    {
        var now = session.Now;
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

        Meter Read(PoolSnapshot pool, WindowKey key, string label)
        {
            var observation = pool.Windows.SingleOrDefault(o => o.Change.Key == key);
            var pct = observation?.CurrentPercent(now);
            var tone = pct switch { >= 60 => "Good", >= 30 => "Mid", >= 10 => "Low", >= 0 => "Bad", _ => "Dim" };
            var reset = observation?.Change.ResetsAt;
            var valid = pct != null ? reset : null;
            var text = pct switch { null => "—", > 0 and < 1 => "<1%", _ => $"{pct:0.#}%" };
            return new(label, pct, text, tone, Date(reset), TimeLeft(valid), valid);
        }

        Card Create(PoolSnapshot pool, int i)
        {
            var binding = pool.Sources[0];
            bool manual = binding.Mode == CaptureMode.Manual;
            var service = manual ? "Claude" : "Codex";
            var alias = privacy ? (manual ? "CL1" : $"C{(i > 3 ? i : i + 1)}") : i switch
            {
                0 => T("Основной", "Main"),
                1 => T("Рабочий", "Work"),
                2 => T("Личный", "Personal"),
                3 => T("Вручную", "Manual"),
                4 => T("Исследовательская группа с длинным названием", "Research group with a long account name"),
                _ => T("Резервный", "Reserve")
            };
            var a = Read(pool, Demo.Short, T("5 часов", "5 hours"));
            var b = Read(pool, Demo.Weekly, T("Неделя", "Weekly"));
            var observed = pool.Windows.FirstOrDefault();
            var state = observed?.StateAt(now);
            var note = state switch
            {
                Freshness.Stale => T("Устарело", "Stale"),
                Freshness.AwaitingConfirmation => T("Ждём данных", "Pending"),
                null when !manual => T("Нет связи", "Offline"),
                null => T("Нет данных", "No data"),
                _ => a.Remaining == 0 ? T("Исчерпан", "Depleted") : ""
            };
            var time = observed?.ObservedAt.ToLocalTime().ToString("HH:mm", culture);
            var source = manual ? T("Ручной ввод", "Manual entry") : T("Демоданные", "Demo data");
            if (time != null) source += " · " + time;
            return new(binding.Id, i, service, alias, manual, note, a, b,
                note.Length > 0 ? note : a.Until, binding.Id == expanded, source,
                $"{service}, {alias}, {a.Label} {a.Text}, {b.Label} {b.Text}, {note}");
        }

        var rows = session.Pools.Select(Create).ToArray();
        var next = rows.SelectMany(card => new[] { (card, meter: card.Short), (card, meter: card.Weekly) })
            .Where(x => x.meter.Deadline > now).OrderBy(x => x.meter.Deadline).FirstOrDefault();
        var profile = next.card == null ? T("Нет свежих данных", "No current data") :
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
        return new(rows, profile, TimeLeft(end), Date(end), fraction, T($"Codex обновлён в {last}", $"Codex updated at {last}"));
    }
}
