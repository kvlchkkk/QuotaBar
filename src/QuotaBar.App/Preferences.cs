using System.IO;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;

namespace QuotaBar.App;

internal sealed record Preferences(Palette Theme = Palette.Dark, bool English = false, bool Compact = false,
    bool Private = false, bool Pinned = false, SortBy Sort = SortBy.Profile, bool Reverse = false,
    char? Shortcut = 'Q', Guid? Tray = null, bool Background = false, BarSettings? Bar = null,
    int RefreshMinutes = 15, bool AutoUpdate = true);

internal sealed class PreferenceStore(string folder)
{
    private readonly string _file = Path.Combine(folder, "settings.local.json");
    public Preferences Current { get; private set; } = new();
    public bool ReadOnly { get; private set; }
    public bool Failed { get; private set; }
    public void Load()
    {
        try
        {
            if (!File.Exists(_file)) return;
            var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(_file));
            if (value == null || !Enum.IsDefined(value.Theme) || !Enum.IsDefined(value.Sort)
                || value.Shortcut is < 'A' or > 'Z' || value.Bar is { Valid: false }) throw new InvalidDataException();
            Current = value;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {
            Current = new Preferences(Private: true);
            Failed = ReadOnly = true;
        }
    }

    public void Save(Preferences next)
    {
        if (ReadOnly || Current == next && !Failed) return;
        try
        {
            PersonalFiles.Save(_file, next);
            Current = next;
            Failed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failed = true;
        }
    }
}

internal sealed class StartupRegistration(string executable, string registryPath = @"Software\Microsoft\Windows\CurrentVersion\Run")
{
    private const string ValueName = "QuotaBar";
    internal string Command => $"\"{executable}\" --autostart";
    internal bool? Enabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(registryPath);
            var entry = key?.GetValue(ValueName);
            if (entry == null) return false;
            if (entry is not string command || !command.StartsWith('"') ||
                !command.EndsWith(".exe\" --autostart", StringComparison.OrdinalIgnoreCase)) return null;
            if (!string.Equals(command, Command, StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(command.Split('"')[1]).StartsWith("QuotaBar", StringComparison.OrdinalIgnoreCase)) return null;
            return string.Equals(command, Command, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    internal bool TrySet(bool enabled)
    {
        try
        {
            if (Enabled() == null || !Path.IsPathFullyQualified(executable)
                || executable.Contains('"') || (enabled && (Command.Length > 260 || !File.Exists(executable)))) return false;
            using var key = Registry.CurrentUser.CreateSubKey(registryPath);
            if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
            else if (Enabled() == true) key.DeleteValue(ValueName, false);
            return Enabled() == enabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { return false; }
    }
}
