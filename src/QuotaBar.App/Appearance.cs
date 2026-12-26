using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace QuotaBar.App;

public enum Palette { Dark, Light, Oled, System }

internal static class Appearance
{
    internal static void Apply(ResourceDictionary host, Palette mode, bool english)
    {
        bool light = mode == Palette.Light || (mode == Palette.System &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 1);
        bool oled = mode == Palette.Oled;

        void Brush(string key, string night, string day, string? black = null)
        {
            var color = ColorConverter.ConvertFromString("#" + (light ? day : oled ? black ?? night : night));
            var brush = new SolidColorBrush((Color)color);
            brush.Freeze();
            host[key] = brush;
        }

        Brush("Canvas", "14141E", "FCFCFF", "000000");
        Brush("Surface", "20202E", "F0EFF9", "101013");
        Brush("Edge", "333344", "DCDBEE", "2C2B33");
        Brush("Hover", "2A293E", "E6E4F6", "212027");
        Brush("Selected", "352E53", "E2DBFF", "251D3E");
        Brush("Ink", "F6F5FF", "191932", "FFFFFF");
        Brush("Muted", "ABAAC1", "605F77", "ACAAB8");
        Brush("Dim", "979DB3", "646C81");
        Brush("Accent", "B3A1FF", "6543CD", "B3A1FF");
        Brush("Wash", "352E53", "E6DFFF", "251D3E");
        Brush("HeroEnd", "20202E", "F0EFF9", "100F18");
        Brush("HeroEdge", "473C6A", "DCD5FF", "3B3255");
        Brush("Track", "39394D", "D4D3E5", "2C2B33");
        Brush("Good", "59DFB9", "00765C");
        Brush("Mid", "BCA9FF", "6543CD");
        Brush("Low", "FFBA76", "AD4E00");
        Brush("Bad", "FF899B", "C32445");
        Brush("Codex", "8CB6FF", "225DC1");
        Brush("CodexBg", "253450", "E3EDFF");
        Brush("Claude", "FF996F", "BC4C20");
        Brush("ClaudeBg", "422E29", "FDEAE1");
        Brush("Action", "7551DE", "6543CD");
        if (SystemParameters.HighContrast)
        {
            foreach (var key in new[] { "Canvas", "Surface", "Wash", "HeroEnd", "CodexBg", "ClaudeBg" })
                host[key] = SystemColors.WindowBrush;
            foreach (var key in new[] { "Ink", "Muted", "Dim", "Good", "Mid", "Low", "Bad", "Codex", "Claude", "Edge", "HeroEdge", "Accent" })
                host[key] = SystemColors.WindowTextBrush;
            foreach (var key in new[] { "Hover", "Selected", "Action", "Track" })
                host[key] = SystemColors.HighlightBrush;
        }
        host["HeroFill"] = new LinearGradientBrush(((SolidColorBrush)host["Wash"]).Color,
            ((SolidColorBrush)host["HeroEnd"]).Color, 12);
        foreach (var (key, ru, en) in Labels)
            host[key] = english ? en : ru;
    }

    private static readonly (string Key, string Ru, string En)[] Labels =
    [
        ("BarTitle", "Плавающая полоса", "Floating bar"),
        ("BarCenter", "Вернуть наверх", "Reset position"),
        ("BarEnabled", "Показывать полосу", "Show floating bar"),
        ("BarViewLabel", "Вид и окно лимита", "View and quota window"),
        ("BarBoth", "Два окна", "Both windows"),
        ("BarNumbers", "Проценты", "Percentages"),
        ("BarCompact", "Компактно", "Compact"),
        ("BarSegments", "Деления", "Segments"),
        ("BarRings", "Кольца", "Rings"),
        ("BarReset", "До сброса", "Next reset"),
        ("BarShort", "5 часов", "5 hours"),
        ("BarWeek", "Неделя", "Weekly"),
        ("BarMinimum", "Минимум", "Minimum"),
        ("BarAccountsLabel", "Аккаунты на полосе", "Accounts on the bar"),
        ("BarAll", "Все", "All"),
        ("BarCodex", "Codex", "Codex"),
        ("BarClaude", "Claude", "Claude"),
        ("BarFavorites", "Избранные", "Favorites"),
        ("BarLayoutLabel", "Ориентация и край экрана", "Orientation and screen edge"),
        ("BarHorizontal", "Горизонтально", "Horizontal"),
        ("BarVertical", "Вертикально", "Vertical"),
        ("BarTaskbar", "Панель задач", "Taskbar"),
        ("BarOffset", "Положение", "Position"),
        ("BarFree", "Свободно", "Free"),
        ("BarTop", "Сверху", "Top"),
        ("BarBottom", "Снизу", "Bottom"),
        ("BarLeft", "Слева", "Left"),
        ("BarRight", "Справа", "Right"),
        ("BarScale", "Масштаб", "Scale"),
        ("BarOpacity", "Непрозрачность", "Opacity"),
        ("BarTopmost", "Поверх других окон", "Always on top"),
        ("BarLocked", "Зафиксировать положение", "Lock position"),
        ("BarAutoHide", "Свернуть через 3 секунды без наведения", "Collapse after 3 seconds away"),
        ("BarFullscreen", "Скрывать поверх полноэкранных приложений", "Hide during fullscreen apps"),
        ("BarPass", "Пропускать клики сквозь полосу", "Pass clicks through the bar"),
        ("BarShortcutLabel", "Показать или скрыть полосу · A–Z", "Toggle floating bar · A–Z"),
        ("DemoLabel", "ДЕМО", "DEMO"), ("Settings", "Настройки", "Settings"),
        ("General", "Общие", "General"), ("Interface", "Интерфейс", "Interface"),
        ("ApplicationSection", "Приложение", "Application"), ("Customize", "Оформление и язык", "Appearance and language"),
        ("Placement", "Размещение", "Placement"), ("Behavior", "Поведение", "Behavior"),
        ("ContentTab", "Содержимое", "Content"), ("PreviewLabel", "Предпросмотр", "Preview"),
        ("Manage", "Аккаунты", "Manage accounts"), ("ManageTitle", "Аккаунты", "Accounts"),
        ("AddCodex", "+ Добавить Codex", "+ Add Codex"), ("NameLabel", "Название", "Name"),
        ("Startup", "Запускать в трее вместе с Windows", "Start in tray at Windows sign-in"),
        ("AutoUpdate", "Автообновление QuotaBar", "Update QuotaBar automatically"),
        ("CheckUpdate", "Проверить обновления", "Check for updates"),
        ("BackgroundLabel", "Обновлять лимиты в фоне", "Refresh limits in background"),
        ("EveryMinute", "Каждую минуту", "Every minute"), ("EveryFive", "5 минут", "5 minutes"), ("EveryQuarter", "15 минут", "15 minutes"),
        ("Down", "Переместить ниже", "Move down"), ("Up", "Переместить выше", "Move up"),
        ("UseIcon", "На значок", "Use in tray"), ("Remove", "Удалить", "Remove"),
        ("Reconnect", "Переподключить папку", "Reconnect folder"),
        ("SelectHome", "Выбрать папку CODEX_HOME", "Choose CODEX_HOME folder"),
        ("RemoveHelp", "Убрать этот профиль из QuotaBar? Папка Codex и вход сохранятся.",
            "Remove from QuotaBar? The Codex folder and sign-in will be preserved."),
        ("Erase", "Удалить также историю в QuotaBar", "Also delete local QuotaBar history"),
        ("Close", "Скрыть в трей", "Hide to tray"), ("Pin", "Закрепить панель", "Pin panel"),
        ("Unpin", "Открепить панель", "Unpin panel"), ("Quit", "Выйти из QuotaBar", "Quit QuotaBar"),
        ("Shortcut", "Открыть или скрыть панель · A–Z", "Toggle panel · A–Z"),
        ("Apply", "Применить", "Apply"), ("Disable", "Отключить", "Disable"),
        ("Privacy", "Скрыть имена", "Hide names"), ("Next", "Ближайший сброс", "Next reset"),
        ("Accounts", "Остатки", "Remaining by account"), ("CardsLabel", "Карточки", "Cards"),
        ("TableLabel", "Компактно", "Compact"), ("Refresh", "Обновить", "Refresh"),
        ("Back", "Назад", "Back"), ("Theme", "Тема", "Theme"), ("Language", "Язык", "Language"),
        ("Dark", "Тёмная", "Dark"), ("Light", "Светлая", "Light"), ("SystemMode", "Система", "System"),
        ("Profiles", "Аккаунт", "Account"), ("Five", "5 часов", "5 hours"), ("Week", "Неделя", "Weekly"),
        ("Reset", "Сброс", "Reset"), ("Edit", "Изменить", "Edit"), ("Save", "Сохранить", "Save"),
        ("Cancel", "Отмена", "Cancel"), ("Scenario", "Сценарий", "Scenario"),
        ("Standard", "Обычный", "Standard"), ("Offline", "Нет связи с C2", "C2 offline"),
        ("Exhausted", "Лимиты исчерпаны", "All depleted"), ("Stale", "Устаревший C1", "C1 stale"),
        ("Missing", "Claude без данных", "Empty Claude"), ("Extended", "6 аккаунтов", "6 accounts"),
        ("DemoHelp", "Все значения вымышлены. При смене сценария ручной ввод сбрасывается.",
          "All values are simulated. Changing scenario resets manual entries."),
        ("Manual", "Claude · ручной ввод", "Claude · manual entry"),
        ("ManualHelp", "Введите остаток в процентах. Изменения действуют только в этом демосеансе.",
          "Enter the remaining percentages. Changes apply only to this demo session."),
        ("Range", "Введите целые числа от 0 до 100.", "Enter whole numbers from 0 to 100."),
        ("ShortInput", "Остаток на 5 часов, %", "5-hour remaining, %"),
        ("WeekInput", "Остаток на неделю, %", "Weekly remaining, %"),
        ("ProgressLabel", "Остаток", "Remaining"), ("ManualTip", "Ручной ввод Claude", "Edit Claude manually")
    ];
}
