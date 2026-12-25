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

        Brush("Canvas", "131419", "F4F5FA", "000000");
        Brush("Surface", "1D1F26", "FFFFFF", "0C0D11");
        Brush("Edge", "2C2F3A", "DFE2EB", "252631");
        Brush("Hover", "303342", "E5E8F4", "222433");
        Brush("Selected", "393C4C", "FFFFFF", "30313D");
        Brush("Ink", "F4F5FB", "191C28");
        Brush("Muted", "B4B8CA", "545C70");
        Brush("Dim", "979DB3", "646C81");
        Brush("Accent", "B5A7FF", "6045BC");
        Brush("Wash", "30294C", "EAE4FF", "1C1533");
        Brush("HeroEnd", "201F32", "F0EDFF", "100D1C");
        Brush("HeroEdge", "473C6A", "DCD5FF", "3B3255");
        Brush("Track", "373A46", "E7EAF1", "292932");
        Brush("Good", "5CDBAD", "007B57");
        Brush("Mid", "F2CB68", "946400");
        Brush("Low", "FF9F64", "B04808");
        Brush("Bad", "FF798A", "C42B47");
        Brush("Codex", "8CB6FF", "225DC1");
        Brush("CodexBg", "253450", "E3EDFF");
        Brush("Claude", "FF996F", "BC4C20");
        Brush("ClaudeBg", "422E29", "FDEAE1");
        Brush("Action", "7256D9", "684BCF");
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
        ("Manage", "Управление аккаунтами", "Manage accounts"), ("ManageTitle", "Аккаунты", "Accounts"),
        ("AddCodex", "+ Добавить Codex", "+ Add Codex"), ("NameLabel", "Название", "Name"),
        ("Startup", "Запускать в трее при входе в Windows", "Start in tray at Windows sign-in"),
        ("AutoUpdate", "Обновлять QuotaBar автоматически", "Update QuotaBar automatically"),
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
        ("Accounts", "Остатки по аккаунтам", "Remaining by account"), ("CardsLabel", "Карточки", "Cards"),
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
