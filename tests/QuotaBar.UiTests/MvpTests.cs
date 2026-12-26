using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using QuotaBar.App;
using QuotaBar.Providers;
using QuotaBar.Storage;

namespace QuotaBar.UiTests;

public sealed class MvpTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("QB-MVP-");
    private readonly string _registry = @"Software\QuotaBar-Test-" + Guid.NewGuid().ToString("N");
    private string Database => Path.Combine(_folder.FullName, "quotas.sqlite3");
    private string ProfileFile => Path.Combine(_folder.FullName, "profiles.local.json");

    private LocalProfiles Fixtures() => new(new[] { "Основной", "Работа", "Проекты" }.Select((name, i) =>
        new CodexProfile(Guid.NewGuid(), name, Path.Combine(_folder.FullName, i.ToString()),
            new string((char)('A' + i), 64))).ToArray(), Guid.NewGuid(), "Личный");

    [Fact]
    public void StartupIsExplicitQuotedReversibleAndScoped()
    {
        var path = Path.Combine(_folder.FullName, "QuotaBar Test.exe");
        File.WriteAllBytes(path, []);
        var startup = new StartupRegistration(path, _registry);
        Assert.False(startup.Enabled());
        Assert.True(startup.TrySet(true));
        Assert.True(startup.Enabled());
        using var key = Registry.CurrentUser.OpenSubKey(_registry, true)!;
        Assert.Equal($"\"{path}\" --autostart", key.GetValue("QuotaBar"));
        key.SetValue("Another", "keep");
        Assert.True(startup.TrySet(false));
        Assert.Null(key.GetValue("QuotaBar"));
        Assert.Equal("keep", key.GetValue("Another"));
        key.SetValue("QuotaBar", "unrelated");
        Assert.False(startup.TrySet(true));
        Assert.Equal("unrelated", key.GetValue("QuotaBar"));
    }

    [Fact]
    public void UpdatesDefaultOnForLegacySettingsAndRespectOptOut()
    {
        var path = Path.Combine(_folder.FullName, "settings.local.json");
        File.WriteAllText(path, """{"Background":false,"RefreshMinutes":5}""");
        var store = new PreferenceStore(_folder.FullName);
        store.Load();
        Assert.True(store.Current.AutoUpdate);
        store.Save(store.Current with { AutoUpdate = false });
        var reopened = new PreferenceStore(_folder.FullName);
        reopened.Load();
        Assert.False(reopened.Current.AutoUpdate);
        Assert.Equal(5, reopened.Current.RefreshMinutes);
        Assert.Equal(TimeSpan.FromHours(6), Dashboard.CheckInterval);
    }

    [Fact]
    public void SettingsRoundTripAndCorruptionNeverOverwritesFile()
    {
        var expected = new Preferences(Palette.Oled, true, true, true, true, SortBy.Reset, true, null, Guid.NewGuid(), true);
        new PreferenceStore(_folder.FullName).Save(expected);
        var loaded = new PreferenceStore(_folder.FullName);
        loaded.Load();
        Assert.Equal(expected, loaded.Current);
        var path = Path.Combine(_folder.FullName, "settings.local.json");
        File.WriteAllText(path, "{bad");
        loaded.Load();
        Assert.True(loaded.ReadOnly);
        Assert.True(loaded.Current.Private);
        loaded.Save(new Preferences());
        Assert.Equal("{bad", File.ReadAllText(path));
    }

    [Fact]
    public Task ManagerEditsReordersArchivesRestoresAndRemoves() => PrototypeTests.RunSta(async () =>
    {
        var clock = new LiveSessionTests.Clock();
        var provider = new LiveSessionTests.FixtureProvider();
        var settings = Fixtures();
        var key = settings.Codex[0].Key;
        var store = new PreferenceStore(_folder.FullName);
        using (var view = new Dashboard(clock))
        {
            view.LoadPreferences(store, new StartupRegistration(Environment.ProcessPath!, _registry));
            var live = new LiveSession(settings, Database, clock, provider);
            await view.StartLiveAsync(live);
            await view.RefreshLiveAsync();
            await live.SetManualAsync(55, 33);
            T Get<T>(string name) where T : class => Assert.IsAssignableFrom<T>(view.FindName(name));
            async Task Press(string name)
            {
                var control = Get<ButtonBase>(name);
                Assert.True(control.IsEnabled);
                if (control is RadioButton r) r.IsChecked = true;
                control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                for (int i = 0; i < 200 && !Get<ScrollViewer>("AccountPage").IsEnabled; i++) await Task.Delay(10);
                Assert.True(Get<ScrollViewer>("AccountPage").IsEnabled);
            }
            await Press("Setup");
            // Simulate the installed layout without contacting GitHub or starting Velopack.
            view.UpdatesPanel.Visibility = Visibility.Visible;
            view.VersionText.Text = "QuotaBar 1.0.0";
            view.UpdateFeedback.Text = "Установлена последняя версия.";
            LiveSessionTests.Preview(view, "mvp-settings");
            Assert.True(view.UpdateToggle.IsChecked);
            Assert.Equal(Visibility.Collapsed, view.ThemeOptions.Visibility);
            await Press("CustomizeButton");
            Assert.Equal(Visibility.Visible, view.ThemeOptions.Visibility);
            await Press("CustomizeButton");
            Assert.False(Get<UniformGrid>("Intervals").IsEnabled);
            Assert.Equal(15, live.Interval);
            Get<CheckBox>("BackgroundToggle").IsChecked = true;
            await Press("BackgroundToggle");
            await Press("Every1");
            Assert.Equal(1, live.Interval);
            Assert.Equal(1, store.Current.RefreshMinutes);
            await Press("Every15");
            Assert.Equal(15, live.Interval);
            Assert.Equal(0d, Get<ScrollViewer>("SettingsPage").ScrollableHeight);
            await Press("ManageButton");
            LiveSessionTests.Preview(view, "mvp-accounts");
            Assert.Equal(0d, Get<ScrollViewer>("AccountPage").ScrollableHeight);
            Get<TextBox>("AliasInput").Text = "Профиль A";
            await Press("SaveAlias");
            Assert.Equal("Профиль A", live.Profiles.Codex[0].Alias);
            view.ChangeBar(view.Bar with { Group = BarGroup.Favorites, Favorites = [key, settings.ClaudeKey] });
            await Press("MoveDown");
            Assert.Equal(key, live.Profiles.Codex[1].Key);
            Assert.Equal(key, view.TrayKey);
            await Press("HideAccount");
            Assert.DoesNotContain(view.Snapshot()!.Cards, c => c.Id == key);
            Assert.Equal(3, live.Profiles.ActiveCount);
            Assert.NotEqual(key, view.TrayKey);
            await Press("ArchiveAccount");
            Assert.Equal(2, live.Profiles.ActiveCount);
            Assert.Contains(key, view.Bar.Favorites!);
            Assert.True(Assert.Single(BarCell.Build(view.Snapshot()!, view.Bar, false)).Profile.Manual);
            clock.Time = clock.Time.AddMinutes(16);
            Assert.True(live.BackgroundDue);
            await view.RefreshLiveAsync();
            Assert.Equal(5, provider.Calls);
            Assert.False(live.BackgroundDue);
            await Press("ArchiveAccount");
            Assert.Equal(3, live.Profiles.ActiveCount);
            await Press("ChooseIcon");
            Assert.Equal(key, store.Current.Tray);
            await Press("PrivacyButton");
            Assert.Empty(Get<TextBox>("AliasInput").Text);
            Assert.False(Get<Button>("AddProfile").IsEnabled);
            Assert.DoesNotContain("Профиль A", view.Snapshot()!.Cards.Select(c => c.Alias));
            await Press("PrivacyButton");
            await Press("RemoveProfile");
            Assert.Equal(3, live.Profiles.Codex.Length);
            Get<CheckBox>("EraseHistory").IsChecked = true;
            await Press("ConfirmDelete");
            Assert.Equal(settings.ClaudeKey, Assert.Single(view.Bar.Favorites!));
            Assert.Equal(2, live.Profiles.Codex.Length);
            await Press("AccountsBack");
            await Press("Light");
            await Press("English");
            await Press("ReturnButton");
            await Press("CompactMode");
            await Press("PinButton");
            await Press("PrivacyButton");
        }
        var saved = JsonSerializer.Deserialize<LocalProfiles>(File.ReadAllBytes(ProfileFile))!;
        Assert.DoesNotContain(saved.Codex, p => p.Key == key);
        using (var db = SqliteQuotaStore.OpenPersonal(Database))
        {
            var current = await db.CurrentAsync();
            Assert.DoesNotContain(current, o => o.BindingId == key);
            Assert.Equal(2, current.Count(o => o.BindingId == settings.ClaudeKey));
        }
        var preferences = new PreferenceStore(_folder.FullName);
        using var restored = new Dashboard(clock);
        restored.LoadPreferences(preferences, null);
        await restored.StartLiveAsync(new LiveSession(saved, Database, clock, provider));
        Assert.Equal(settings.ClaudeKey, Assert.Single(restored.Bar.Favorites!));
        Assert.True(restored.IsEnglish && restored.IsPrivate && restored.Pinned && preferences.Current.Compact);
        Assert.Equal(Palette.Light, preferences.Current.Theme);
        Assert.Equal(3, restored.Snapshot()!.Cards.Length);
    });

    [Fact]
    public async Task RemovalWithoutPurgeRetainsHistoryAndManualSlot()
    {
        var clock = new LiveSessionTests.Clock();
        var settings = Fixtures();
        using (var live = new LiveSession(settings, Database, clock, new LiveSessionTests.FixtureProvider()))
        {
            await live.InitializeAsync();
            await live.RefreshAsync();
            await live.ManageAsync(settings with { Codex = settings.Codex[1..] });
            Assert.Equal(3, live.Pools.Length);
        }
        using var db = SqliteQuotaStore.OpenPersonal(Database);
        Assert.Equal(6, (await db.CurrentAsync()).Count);
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKey(_registry, false);
        foreach (var file in _folder.GetFiles()) file.Delete();
        _folder.Delete();
    }
}
