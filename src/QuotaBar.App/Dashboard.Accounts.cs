using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QuotaBar.Application;
using QuotaBar.Providers;

namespace QuotaBar.App;

public partial class Dashboard
{
    internal bool PickingDirectory { get; private set; }
    internal bool ManagingAccounts => AccountPage.Visibility == Visibility.Visible;
    private Guid? _editing;
    private LiveSession Personal => (LiveSession)_session!;
    private CodexProfile? Selected => Personal.Profiles.Codex.SingleOrDefault(p => p.Key == _editing);

    private void ManageClick(object sender, RoutedEventArgs e)
    {
        if (_session is LiveSession live) OpenAccount(live.Profiles.Codex.FirstOrDefault()?.Key ?? live.Profiles.ClaudeKey);
    }

    private bool OpenAccount(Guid key)
    {
        if (_session is not LiveSession || _busy || _storageFault) return false;
        _editing = key;
        Home.Visibility = SettingsPage.Visibility = Visibility.Collapsed;
        AccountPage.Visibility = Visibility.Visible;
        RenderAccounts();
        ViewChanged?.Invoke();
        AccountsBack.Focus();
        return true;
    }

    private void BackFromAccounts(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (Removal.Visibility == Visibility.Visible) { RenderAccounts(); return; }
        AccountPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        ManageButton.Focus();
        ViewChanged?.Invoke();
    }

    private void RenderAccounts(string? feedback = null)
    {
        var settings = Personal.Profiles;
        AccountRows.Children.Clear();
        var rows = settings.Codex;
        void Row(Guid id, string label, string state)
        {
            var line = new DockPanel();
            var badge = new TextBlock { Text = state, FontSize = 12 };
            badge.SetResourceReference(ForegroundProperty, id == TrayKey ? "Accent" : "Muted");
            DockPanel.SetDock(badge, Dock.Right);
            line.Children.Add(badge);
            line.Children.Add(new ContentControl
            {
                Content = new { Manual = id == settings.ClaudeKey },
                ContentTemplate = (DataTemplate)FindResource("ProviderIcon"),
                Margin = new Thickness(0, 0, 10, 0)
            });
            line.Children.Add(new TextBlock
            {
                Text = label,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0),
                FontWeight = FontWeights.SemiBold
            });
            var button = new Button
            {
                Content = line,
                Height = 50,
                Padding = new Thickness(13, 0, 13, 0),
                Margin = new Thickness(0, 0, 0, 5),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            button.SetResourceReference(ForegroundProperty, "Ink");
            button.SetResourceReference(BackgroundProperty, id == _editing ? "Wash" : "Surface");
            button.SetResourceReference(BorderBrushProperty, id == _editing ? "Accent" : "Edge");
            System.Windows.Automation.AutomationProperties.SetName(button, label + ", " + state);
            button.Click += (_, _) => { _editing = id; RenderAccounts(); AliasInput.Focus(); AliasInput.SelectAll(); };
            AccountRows.Children.Add(button);
        }

        for (int i = 0; i < rows.Length; i++)
        {
            var p = rows[i];
            string state = p.Archived ? T("Архив", "Archived") : p.Hidden ? T("Скрыт", "Hidden") :
                TrayKey == p.Key ? T("В трее", "In tray") : T("Активен", "Active");
            Row(p.Key, "Codex  ·  " + (_privacy ? $"C{i + 1}" : p.Alias), state);
        }
        Row(settings.ClaudeKey, "Claude  ·  " + (_privacy ? "CL1" : settings.ClaudeAlias),
            (settings.ClaudeLink != null ? "Claude Code" : T("Вручную", "Manual")) + (TrayKey == settings.ClaudeKey ? T(" · В трее", " · In tray") : ""));

        var selected = Selected;
        bool adding = _editing == null, manual = _editing == settings.ClaudeKey;
        int index = Array.FindIndex(rows, p => p.Key == _editing);
        AddProfile.IsEnabled = rows.Length < 4 && !_privacy;
        AliasInput.IsEnabled = SaveAlias.IsEnabled = !_privacy;
        SaveAlias.Visibility = adding ? Visibility.Collapsed : Visibility.Visible;
        AliasInput.Text = _privacy ? "" : adding ? $"Codex {rows.Length + 1}" : selected?.Alias ?? settings.ClaudeAlias;
        EditTitle.Text = adding ? T("Новый профиль", "New profile") :
            manual ? T("Claude · источник лимитов", "Claude · usage source") : T("Название и порядок", "Name and order");
        ClaudeConnect.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
        ClaudeConnect.Content = settings.ClaudeLink == null
            ? T("Подключить Claude", "Connect Claude")
            : T("Отключить Claude", "Disconnect Claude");
        MoveUp.Visibility = MoveDown.Visibility = HideAccount.Visibility = ArchiveAccount.Visibility =
            ConnectionActions.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
        MoveUp.IsEnabled = index > 0;
        MoveDown.IsEnabled = index >= 0 && index < rows.Length - 1;
        ChooseIcon.IsEnabled = !adding && TrayKey != _editing && selected is not { Hidden: true } && selected is not { Archived: true };
        Reconnect.IsEnabled = !_privacy && selected is { Archived: false } &&
            !(Personal.Results.GetValueOrDefault(selected.Key)?.RetryAfter > Personal.Now);
        HideAccount.IsEnabled = selected is { Archived: false };
        HideAccount.Content = selected?.Hidden == true ? T("Показать", "Show") : T("Скрыть", "Hide");
        ArchiveAccount.Content = selected?.Archived == true ? T("Вернуть", "Restore") : T("В архив", "Archive");
        ManageActions.Visibility = adding ? Visibility.Collapsed : Visibility.Visible;
        SelectFolder.Visibility = adding ? Visibility.Visible : Visibility.Collapsed;
        SelectFolder.IsEnabled = !_privacy;
        Removal.Visibility = Visibility.Collapsed;
        AccountMessage.Text = feedback ?? (_privacy ? T("Чтобы изменить название или выбрать папку, выключите приватность.",
            "Turn off privacy to rename or choose a folder.") : adding
            ? T("Выберите отдельный CODEX_HOME, в котором уже выполнен вход через Codex CLI.",
                "Choose a separate CODEX_HOME already signed into Codex CLI.") :
            manual ? settings.ClaudeLink != null
                ? T("Общий расход аккаунта, включая Desktop и веб. Частота задаётся в настройках, запросов модели нет.",
                    "Account-wide usage including Desktop and web. Set the interval in settings. No model requests.")
                : T("Один раз выполните claude auth login в терминале, затем нажмите «Подключить Claude».",
                    "Run claude auth login once in a terminal, then choose Connect Claude.") :
            T("Скрытый профиль обновляется. Архив приостанавливает проверку и сохраняет историю.",
                "Hidden profiles still refresh. Archiving pauses checks and keeps history."));
    }

    private async void ToggleClaude(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed || _editing != Personal.Profiles.ClaudeKey) return;
        await RunAsync(async () =>
        {
            var current = Personal.Profiles;
            bool enable = current.ClaudeLink == null;
            var owner = current.ClaudeOwner;
            if (enable)
            {
                AccountMessage.Text = T("Проверяем вход…", "Checking sign-in…");
                var found = await Personal.ClaudeIdentity(current.ClaudeKey, Personal.Lifetime);
                if (found == null || (owner != null && found != owner))
                {
                    AccountMessage.Text = found == null
                        ? T("Не удалось подтвердить вход. Выполните claude auth login в терминале и повторите.",
                            "Could not verify sign-in. Run claude auth login in a terminal and retry.")
                        : T("Другой аккаунт. Верните исходный вход Claude Code.", "Restore the original Claude Code account.");
                    return;
                }
                owner = found;
            }
            Personal.Lifetime.ThrowIfCancellationRequested();
            var link = current.ClaudeLink ?? Guid.NewGuid();
            try
            {
                // Usage is read directly. Only a statusLine left by version 0.9 needs cleaning up.
                var rollback = enable ? () => { }
                    : ClaudeBridge.Configure(ClaudeBridge.Settings, Environment.ProcessPath!, link, false);
                try { await Personal.ManageAsync(current with { ClaudeOwner = owner, ClaudeLink = enable ? link : null }); }
                catch { rollback(); throw; }
                if (enable) await Personal.ImportClaudeAsync();
                if (_closed) return;
                Present();
                RenderAccounts(enable ? Personal.ClaudeError == ReadError.None
                    ? T("Подключено. Лимиты получены.", "Connected. Limits received.")
                    : T("Подключено, но лимиты пока недоступны. Повторим автоматически.",
                        "Connected, but limits are unavailable. Retrying automatically.")
                    : T("Отключено. Доступен ручной ввод.", "Disconnected. Manual entry is available."));
            }
            catch (InvalidOperationException)
            {
                AccountMessage.Text = T("Не удалось сохранить подключение. Повторите ещё раз.",
                    "Could not save the connection. Try again.");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                AccountMessage.Text = T("Проверьте доступ и формат settings.json Claude Code.",
                    "Check Claude Code settings.json and write permissions.");
            }
        });
    }

    private void BeginAdd(object sender, RoutedEventArgs e)
    {
        _editing = null;
        RenderAccounts();
        AliasInput.Focus();
        AliasInput.SelectAll();
    }

    private async Task CommitAccounts(Func<Task<LocalProfiles>> change, bool erase = false)
    {
        if (_busy || _closed) return;
        await RunAsync(async () =>
        {
            try
            {
                var next = await change();
                await Personal.ManageAsync(next, erase);
                if (_closed) return;
                if (Bar.Favorites is { Length: > 0 } favorites)
                {
                    var retained = favorites.Where(id => id == next.ClaudeKey || next.Codex.Any(p => p.Key == id)).ToArray();
                    if (retained.Length != favorites.Length) ChangeBar(Bar with { Favorites = retained });
                }
                _expanded = null;
                if (_editing == null) _editing = next.Codex.Last().Key;
                else if (Selected == null && _editing != next.ClaudeKey) _editing = next.Codex.FirstOrDefault()?.Key ?? next.ClaudeKey;
                Present();
                RenderAccounts(T("Изменения сохранены.", "Changes saved."));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (_closed) return;
                AccountMessage.Text = ex is InvalidDataException
                    ? T("Повтор профиля или изменился владелец. Проверьте вход.", "Duplicate profile or different owner. Check sign-in.")
                    : ex is UnauthorizedAccessException or IOException
                    ? T("Не удалось записать изменения. Проверьте доступ и место на диске.", "Could not save changes. Check permissions and disk space.")
                    : T("Подключение не удалось. Проверьте папку и вход в Codex CLI.", "Check the folder and Codex CLI sign-in.");
            }
        });
    }

    private Task SaveRows(CodexProfile[] rows, bool erase = false) =>
        CommitAccounts(() => Task.FromResult(Personal.Profiles with { Codex = rows }), erase);

    private string? ReadAlias()
    {
        string alias = AliasInput.Text.Trim();
        if (!_privacy && LocalProfiles.ValidName(alias)) return alias;
        AccountMessage.Text = T("Введите название длиной до 24 символов.", "Enter a name of up to 24 characters.");
        return null;
    }

    private async void RenameAccount(object sender, RoutedEventArgs e)
    {
        if (ReadAlias() is not string alias) return;
        var profiles = Personal.Profiles;
        if (_editing == profiles.ClaudeKey)
            await CommitAccounts(() => Task.FromResult(profiles with { ClaudeAlias = alias }));
        else await SaveRows(profiles.Codex.Select(p => p.Key == _editing ? p with { Alias = alias } : p).ToArray());
    }

    private async void ChangeState(object sender, RoutedEventArgs e)
    {
        await SaveRows(Personal.Profiles.Codex.Select(p => p.Key != _editing ? p :
            sender == ArchiveAccount ? p with { Archived = !p.Archived, Hidden = false } :
            p with { Hidden = !p.Hidden }).ToArray());
    }

    private async void MoveAccount(object sender, RoutedEventArgs e)
    {
        var rows = Personal.Profiles.Codex.ToArray();
        int i = Array.FindIndex(rows, p => p.Key == _editing);
        int j = i + (sender == MoveUp ? -1 : 1);
        if (i < 0 || j < 0 || j >= rows.Length) return;
        (rows[i], rows[j]) = (rows[j], rows[i]);
        await SaveRows(rows);
    }

    private void IconClick(object sender, RoutedEventArgs e)
    {
        if (_editing is not Guid key) return;
        ChooseTray(key);
        Present();
        RenderAccounts();
    }

    private async void PickProfile(object sender, RoutedEventArgs e)
    {
        if (_busy || _privacy || ReadAlias() is not string alias) return;
        var picker = new OpenFolderDialog { Title = (string)Resources["SelectHome"], Multiselect = false };
        PickingDirectory = true;
        try { if (picker.ShowDialog(Window.GetWindow(this)) != true) return; }
        finally { PickingDirectory = false; }
        AccountMessage.Text = T("Проверяем вход и лимиты…", "Checking sign-in and limits…");
        await CommitAccounts(() => Personal.Profiles.PairAsync(picker.FolderName, alias, _editing, Personal.Lifetime));
        if (!_closed && Personal.Due) await RefreshLiveAsync();
    }

    private void AskRemove(object sender, RoutedEventArgs e)
    {
        if (Selected == null) return;
        ManageActions.Visibility = Visibility.Collapsed;
        EraseHistory.IsChecked = false;
        Removal.Visibility = Visibility.Visible;
    }

    private void CancelRemove(object sender, RoutedEventArgs e) => RenderAccounts();

    private async void ConfirmRemove(object sender, RoutedEventArgs e)
    {
        if (Selected == null || Removal.Visibility != Visibility.Visible) return;
        await SaveRows(Personal.Profiles.Codex.Where(p => p.Key != _editing).ToArray(), EraseHistory.IsChecked == true);
    }
}
