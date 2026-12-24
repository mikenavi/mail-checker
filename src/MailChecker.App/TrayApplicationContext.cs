using System.Runtime.InteropServices;
using MailChecker.App.UI;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using Microsoft.Win32;

namespace MailChecker.App;

/// <summary>
/// Главный контекст Windows-приложения в системном трее:
/// управляет NotifyIcon, динамической иконкой, меню со счётчиками по ящикам,
/// системными уведомлениями, звуком, автозапуском и окном настроек.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly SettingsWriter _writer;
    private readonly ICredentialStore _credentialStore;
    private readonly IAutoStartService _autoStartService;
    private readonly IWebLauncher _webLauncher;
    private readonly ISoundNotifier _soundNotifier;
    private readonly MailMonitorCoordinator _coordinator;
    private readonly IAppLogger _logger;
    private readonly GitHubReleaseUpdateChecker _updateChecker = new();
    private readonly NotificationPauseExpiryScheduler _pauseExpiryScheduler = new();

    private readonly Control _uiMarshaller;
    private readonly NotifyIcon _notifyIcon;
    private readonly CleanMenuRenderer _trayMenuRenderer = new();
    private readonly ContextMenuStrip _trayMenu;
    private readonly EventWaitHandle? _activationEvent;
    private readonly EventWaitHandle? _exitEvent;
    private readonly CancellationTokenSource _activationWatchCts = new();
    private Task? _signalWatcherTask;

    private AppSettings _settings;
    private AggregatedMailState _currentState;
    private MainForm? _mainForm;
    private Icon? _currentTrayIcon;
    private string? _lastNotificationWebUrl;
    private DateTimeOffset _lastSoundPlayedUtc = DateTimeOffset.MinValue;
    private readonly ContextMenuStrip _mailboxMenu;
    private readonly Dictionary<ToolStripDropDownMenu, (string Size, int Dpi)> _appliedMenuStyles = new();
    private readonly ToolStripMenuItem _refreshMenuItem = new();
    private readonly ToolStripMenuItem _manageMenuItem = new();
    private readonly ToolStripMenuItem _notificationsMenuItem = new() { CheckOnClick = false };
    private readonly ToolStripMenuItem _resumeAlertsMenuItem = new();
    private readonly ToolStripMenuItem _pauseAlertsMenuItem = new();
    private readonly ToolStripMenuItem _pauseOneHourMenuItem = new();
    private readonly ToolStripMenuItem _pauseUntilMorningMenuItem = new();
    private readonly ToolStripMenuItem _autoStartMenuItem = new() { CheckOnClick = false };
    private readonly ToolStripMenuItem _themeMenuItem = new();
    private readonly ToolStripMenuItem _languageMenuItem = new();
    private readonly ToolStripMenuItem _englishMenuItem = new()
    {
        Text = AppStrings.LanguageNativeName(AppLanguages.English),
        CheckOnClick = false
    };
    private readonly ToolStripMenuItem _russianMenuItem = new()
    {
        Text = AppStrings.LanguageNativeName(AppLanguages.Russian),
        CheckOnClick = false
    };
    private readonly ToolStripMenuItem _exitMenuItem = new();
    private long _mailboxFocusLostAt = -1000;
    private bool _exiting;
    private bool _disposed;

    public TrayApplicationContext(
        ISettingsStore settingsStore,
        ICredentialStore credentialStore,
        IAutoStartService autoStartService,
        IWebLauncher webLauncher,
        ISoundNotifier soundNotifier,
        MailMonitorCoordinator coordinator,
        IAppLogger logger,
        bool startMinimized,
        EventWaitHandle? activationEvent,
        EventWaitHandle? exitEvent = null)
    {
        _writer = new SettingsWriter(settingsStore, credentialStore, autoStartService);
        _credentialStore = credentialStore;
        _autoStartService = autoStartService;
        _webLauncher = webLauncher;
        _soundNotifier = soundNotifier;
        _coordinator = coordinator;
        _logger = logger;
        _activationEvent = activationEvent;
        _exitEvent = exitEvent;

        // Гарантированный маршалинг фоновых событий MailMonitorCoordinator в UI-поток.
        _uiMarshaller = new Control();
        _ = _uiMarshaller.Handle;

        _settings = settingsStore.Load();
        if (_settings.NotificationsPausedUntilUtc.HasValue &&
            !NotificationPauseSchedule.IsActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow))
        {
            _settings.NotificationsPausedUntilUtc = null;
        }
        Theme.Skin = _settings.Skin;
        AppStrings.CurrentLanguage = _settings.Language;
        TrySyncStartupFlagFromRegistry();

        _currentState = _coordinator.CurrentState;
        _trayMenu = CreateTrayMenu(showItemToolTips: true);
        _mailboxMenu = CreateTrayMenu(showItemToolTips: false);
        _mailboxMenu.Closed += (_, e) =>
        {
            // Explorer may take focus on mouse-down before NotifyIcon reports mouse-up.
            if (e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange)
                _mailboxFocusLostAt = Environment.TickCount64;
        };
        BuildServiceMenu();
        ApplyMenuSize(_settings.TrayMenuSize);

        _currentTrayIcon = CreateScaledTrayIcon(0, false, false);

        _notifyIcon = new NotifyIcon
        {
            Icon = _currentTrayIcon,
            Text = AppStrings.TrayStarting(_settings.Language),
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _notifyIcon.MouseClick += OnTrayIconMouseClick;
        _notifyIcon.BalloonTipClicked += OnBalloonTipClicked;

        _coordinator.StateChanged += OnCoordinatorStateChanged;
        _coordinator.MailIncreased += OnCoordinatorMailIncreased;
        SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;

        _coordinator.ApplySettings(_settings);
        _currentState = _coordinator.CurrentState;
        UpdateTrayVisuals(_currentState);
        SchedulePauseExpiryIfNeeded();

        // При первом запуске (0 ящиков) сразу показываем окно настройки, если не передан --minimized.
        if (!startMinimized && _settings.Mailboxes.Count == 0)
        {
            ShowMainWindow();
        }

        StartInstanceSignalWatcher();
    }

    private void TrySyncStartupFlagFromRegistry()
    {
        try
        {
            var syncResult = AutoStartSynchronizer.SyncOnStartup(_autoStartService, isPrimaryInstance: true);
            _settings.LaunchOnStartup = syncResult.IsEnabled;
            if (syncResult.Updated)
            {
                _logger.Info("Обновлён путь автозапуска Windows для актуального EXE.");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Не удалось синхронизировать статус автозапуска Windows: {ex.Message}");
            try
            {
                _settings.LaunchOnStartup = _autoStartService.IsEnabled();
            }
            catch
            {
                // Сохраняем текущее значение флага.
            }
        }
    }

    private void StartInstanceSignalWatcher()
    {
        var handles = new List<WaitHandle>(3);
        var activationIndex = -1;
        var exitIndex = -1;

        if (_activationEvent is not null)
        {
            activationIndex = handles.Count;
            handles.Add(_activationEvent);
        }

        if (_exitEvent is not null)
        {
            exitIndex = handles.Count;
            handles.Add(_exitEvent);
        }

        if (handles.Count == 0)
        {
            return;
        }

        var token = _activationWatchCts.Token;
        handles.Add(token.WaitHandle);
        var waitHandles = handles.ToArray();

        _signalWatcherTask = Task.Run(() =>
        {
            while (!token.IsCancellationRequested)
            {
                var signaled = WaitHandle.WaitAny(waitHandles);
                if (token.IsCancellationRequested)
                {
                    break;
                }

                if (signaled == activationIndex)
                {
                    PostToUi(ShowMainWindow);
                }
                else if (signaled == exitIndex)
                {
                    _logger.Info("Получен внешний сигнал завершения (--exit).");
                    PostToUi(ExitApplication);
                    break;
                }
                else
                {
                    break;
                }
            }
        }, CancellationToken.None);
    }

    private void OnTrayIconMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button is not (MouseButtons.Left or MouseButtons.Middle)) return;

        if (e.Button == MouseButtons.Left && !_trayMenu.Visible &&
            Environment.TickCount64 - _mailboxFocusLostAt < 180) return;

        if (_trayMenu.Visible) _trayMenu.Close();
        if (_mailboxMenu.Visible)
        {
            _mailboxMenu.Close();
            if (e.Button == MouseButtons.Left) return;
        }

        if (e.Button == MouseButtons.Middle)
        {
            var first = _coordinator.CurrentState.Mailboxes.FirstOrDefault(m =>
                m.Enabled && m.UnreadCount > 0 && !string.IsNullOrWhiteSpace(m.WebmailUrl));
            if (first is not null)
            {
                OpenMailbox(first);
                return;
            }
        }

        var position = Cursor.Position;
        PopulateMailboxMenu(_coordinator.CurrentState);
        // Match NotifyIcon's native context menu so outside clicks and Escape dismiss the list.
        SetForegroundWindow(_uiMarshaller.Handle);
        position.Offset(0, -Theme.Scale(6, ResolveMenuDpi(_mailboxMenu)));
        var area = Screen.FromPoint(position).WorkingArea;
        position.Y = Math.Min(position.Y, area.Bottom - 4);
        _mailboxMenu.Show(position, ToolStripDropDownDirection.AboveLeft);
        _mailboxFocusLostAt = -1000;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);

    private void OpenMailbox(MailboxSnapshot mailbox)
    {
        if (!_webLauncher.TryOpen(mailbox.WebmailUrl, out var error))
        {
            _lastNotificationWebUrl = null;
            _notifyIcon.ShowBalloonTip(4000, mailbox.DisplayName, error ?? AppStrings.TrayOpenMailboxUrlMissing(_settings.Language), ToolTipIcon.Warning);
        }
    }

    private void OnBalloonTipClicked(object? sender, EventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastNotificationWebUrl))
        {
            _webLauncher.TryOpen(_lastNotificationWebUrl, out _);
        }
        else
        {
            ShowMainWindow();
        }
    }

    private void OnCoordinatorStateChanged(object? sender, AggregatedMailState state)
    {
        PostToUi(() =>
        {
            if (_exiting)
            {
                return;
            }

            _currentState = state;
            UpdateTrayVisuals(state);
            _mainForm?.UpdateLiveState(state);
        });
    }

    private void OnCoordinatorMailIncreased(object? sender, MailIncreaseNotification notification)
    {
        PostToUi(() =>
        {
            if (_exiting)
            {
                return;
            }

            if (notification.ShouldPlaySound)
            {
                var now = DateTimeOffset.UtcNow;
                if (now - _lastSoundPlayedUtc >= TimeSpan.FromSeconds(2))
                {
                    _lastSoundPlayedUtc = now;
                    _soundNotifier.PlayNewMailSound(_settings.CustomSoundPath);
                }
            }

            if (notification.ShouldShowSystemNotification)
            {
                _lastNotificationWebUrl = string.IsNullOrWhiteSpace(notification.WebmailUrl)
                    ? null
                    : notification.WebmailUrl;
                var (title, body) = UnreadNotificationEngine.FormatNotificationText(notification, _settings.Language);
                _notifyIcon.BalloonTipTitle = title;
                _notifyIcon.BalloonTipText = body;
                _notifyIcon.BalloonTipIcon = ToolTipIcon.Info;
                _notifyIcon.ShowBalloonTip(5000);
            }
        });
    }

    private void UpdateTrayVisuals(AggregatedMailState state)
    {
        var newIcon = CreateScaledTrayIcon(state.TotalUnread, state.ErrorCount > 0, state.IsAnyChecking);
        var oldIcon = _currentTrayIcon;
        _currentTrayIcon = newIcon;
        _notifyIcon.Icon = newIcon;
        oldIcon?.Dispose();

        _notifyIcon.Text = UnreadNotificationEngine.FormatTrayTooltip(state, _settings.Language);
    }

    private ContextMenuStrip CreateTrayMenu(bool showItemToolTips)
    {
        var menu = new ContextMenuStrip
        {
            Renderer = _trayMenuRenderer,
            BackColor = Theme.Surface,
            ForeColor = Theme.TextPrimary,
            ShowImageMargin = true,
            ShowCheckMargin = false,
            ShowItemToolTips = showItemToolTips
        };
        menu.HandleCreated += (s, _) => { if (s is ToolStripDropDownMenu m) ApplyTrayPopupChrome(m); };
        menu.Opening += (s, _) => { if (s is ToolStripDropDownMenu m) ApplyTrayPopupChrome(m); };
        ApplyMenuContainerMetrics(menu, _settings.TrayMenuSize);
        return menu;
    }

    private void ConfigureSubMenu(ToolStripMenuItem parentItem)
    {
        if (parentItem.DropDown is not ToolStripDropDownMenu dropDown)
        {
            return;
        }

        dropDown.Renderer = _trayMenuRenderer;
        dropDown.BackColor = Theme.Surface;
        dropDown.ForeColor = Theme.TextPrimary;
        dropDown.ShowImageMargin = true;
        dropDown.ShowCheckMargin = false;
        dropDown.HandleCreated += (s, _) => { if (s is ToolStripDropDownMenu m) ApplyTrayPopupChrome(m); };
        dropDown.Opening += (_, _) =>
        {
            ApplyMenuMetrics(dropDown, _settings.TrayMenuSize, fallbackDpi: ResolveMenuDpi(_trayMenu));
            ApplyTrayPopupChrome(dropDown);
        };
    }

    private void ApplyTrayPopupChrome(ToolStripDropDownMenu menu)
    {
        if (menu.IsHandleCreated)
        {
            _trayMenuRenderer.SkipSquareBorder = NativeDarkMode.ApplyRoundedPopupChrome(menu.Handle);
        }
    }

    private void ApplyThemeToTrayMenus()
    {
        foreach (var menu in new ToolStripDropDownMenu?[]
        {
            _trayMenu,
            _mailboxMenu,
            _pauseAlertsMenuItem.DropDown as ToolStripDropDownMenu,
            _languageMenuItem.DropDown as ToolStripDropDownMenu,
            _themeMenuItem.DropDown as ToolStripDropDownMenu
        })
        {
            if (menu is null)
            {
                continue;
            }

            menu.BackColor = Theme.Surface;
            menu.ForeColor = Theme.TextPrimary;
            ApplyTrayPopupChrome(menu);
            menu.Invalidate();
        }
    }

    private int ResolveMenuDpi(ToolStripDropDownMenu menu, int? fallbackDpi = null)
    {
        if (menu.IsHandleCreated && menu.DeviceDpi > 0)
        {
            return menu.DeviceDpi;
        }

        if (fallbackDpi is > 0)
        {
            return fallbackDpi.Value;
        }

        return _uiMarshaller.DeviceDpi > 0 ? _uiMarshaller.DeviceDpi : 96;
    }

    private void ApplyMenuContainerMetrics(ToolStripDropDownMenu menu, string menuSize)
    {
        var metrics = Theme.GetTrayMenuMetrics(menuSize);
        var dpi = ResolveMenuDpi(menu);
        var menuPadY = Theme.Scale(metrics.Spec.MenuVerticalPadding96, dpi);
        var iconSize = Theme.Scale(metrics.Spec.IconSize96, dpi);

        menu.Font = metrics.Font;
        menu.Padding = new Padding(0, menuPadY, 0, menuPadY);
        menu.ImageScalingSize = new Size(iconSize, iconSize);
    }

    private void ApplyMenuSize(string menuSize)
    {
        var normalized = TrayMenuSizes.Normalize(menuSize);
        ApplyMenuMetrics(_trayMenu, normalized, force: true);
        ApplyMenuMetrics(_mailboxMenu, normalized, force: true);
    }

    private void ApplyMenuMetrics(ToolStripDropDownMenu menu, string menuSize, bool force = false, int? fallbackDpi = null)
    {
        var normalized = TrayMenuSizes.Normalize(menuSize);
        var dpi = ResolveMenuDpi(menu, fallbackDpi);
        var state = (normalized, dpi);

        if (!force &&
            _appliedMenuStyles.TryGetValue(menu, out var applied) &&
            applied == state)
        {
            return;
        }

        var metrics = Theme.GetTrayMenuMetrics(normalized);
        var itemPadY = Theme.Scale(metrics.Spec.ItemVerticalPadding96, dpi);
        var menuPadY = Theme.Scale(metrics.Spec.MenuVerticalPadding96, dpi);
        var sepMarginY = Theme.Scale(metrics.Spec.SeparatorVerticalMargin96, dpi);
        var iconSize = Theme.Scale(metrics.Spec.IconSize96, dpi);

        menu.SuspendLayout();
        try
        {
            menu.Font = metrics.Font;
            menu.Padding = new Padding(0, menuPadY, 0, menuPadY);
            menu.ImageScalingSize = new Size(iconSize, iconSize);

            foreach (ToolStripItem item in menu.Items)
            {
                if (item is ToolStripMenuItem menuItem)
                {
                    menuItem.Padding = new Padding(0, itemPadY, 0, itemPadY);
                    if (menuItem.HasDropDownItems && menuItem.DropDown is ToolStripDropDownMenu subMenu)
                    {
                        ApplyMenuMetrics(subMenu, normalized, force, fallbackDpi: dpi);
                    }
                }
                else if (item is ToolStripSeparator separator)
                {
                    separator.Margin = new Padding(0, sepMarginY, 0, sepMarginY);
                }
            }

            _appliedMenuStyles[menu] = state;
        }
        finally
        {
            menu.ResumeLayout(true);
        }
    }

    private void PopulateMailboxMenu(AggregatedMailState state)
    {
        var lang = _settings.Language;
        var menuSize = TrayMenuSizes.Normalize(_settings.TrayMenuSize);
        var metrics = Theme.GetTrayMenuMetrics(menuSize);
        var dpi = ResolveMenuDpi(_mailboxMenu);
        var itemPadY = Theme.Scale(metrics.Spec.ItemVerticalPadding96, dpi);
        var menuPadY = Theme.Scale(metrics.Spec.MenuVerticalPadding96, dpi);
        var iconSize = Theme.Scale(metrics.Spec.IconSize96, dpi);

        _mailboxMenu.SuspendLayout();
        try
        {
            foreach (var old in _mailboxMenu.Items.Cast<ToolStripItem>().ToArray())
            {
                old.Image?.Dispose();
                old.Dispose();
            }

            _mailboxMenu.ShowItemToolTips = false;
            _mailboxMenu.Font = metrics.Font;
            _mailboxMenu.Padding = new Padding(0, menuPadY, 0, menuPadY);
            _mailboxMenu.ImageScalingSize = new Size(iconSize, iconSize);

            if (state.Mailboxes.Count == 0)
            {
                var addFirstItem = new ToolStripMenuItem(AppStrings.TrayAddFirstMailbox(lang))
                {
                    Padding = new Padding(0, itemPadY, 0, itemPadY)
                };
                addFirstItem.Click += (_, _) =>
                {
                    ShowMainWindow();
                    _mainForm?.OpenAddMailboxFlow();
                };
                _mailboxMenu.Items.Add(addFirstItem);
            }
            else
            {
                foreach (var mailbox in state.Mailboxes)
                {
                    var countLabel = FormatMenuCount(mailbox, lang);
                    var mutedMark = mailbox.NotificationsEnabled ? string.Empty : AppStrings.TrayMutedSuffix(lang);
                    var item = new ToolStripMenuItem
                    {
                        Text = $"{mailbox.DisplayName}{mutedMark}".Replace("&", "&&"),
                        ShortcutKeyDisplayString = countLabel,
                        ShowShortcutKeys = true,
                        Tag = GetMenuCountTone(mailbox),
                        Image = IconRenderer.CreateProviderBitmap(mailbox.PresetId, mailbox.Enabled, iconSize),
                        Font = (mailbox.UnreadCount ?? 0) > 0 ? metrics.BoldFont : metrics.Font,
                        Padding = new Padding(0, itemPadY, 0, itemPadY)
                    };

                    item.Click += (_, _) => OpenMailbox(mailbox);
                    _mailboxMenu.Items.Add(item);
                }
            }

            // WinForms recalculates the drop-down padding when measuring the image column.
            var first = _mailboxMenu.Items[0];
            var last = _mailboxMenu.Items[_mailboxMenu.Items.Count - 1];
            first.Margin = new Padding(0, menuPadY, 0, 0);
            last.Margin = new Padding(0, last.Margin.Top, 0, menuPadY);

            _appliedMenuStyles[_mailboxMenu] = (menuSize, dpi);
        }
        finally
        {
            _mailboxMenu.ResumeLayout(true);
        }
    }

    private void BuildServiceMenu()
    {
        _refreshMenuItem.Click += (_, _) => _coordinator.TriggerManualRefreshAll();
        _trayMenu.Items.Add(_refreshMenuItem);

        _manageMenuItem.Click += (_, _) => ShowMainWindow();
        _trayMenu.Items.Add(_manageMenuItem);
        _trayMenu.Items.Add(new ToolStripSeparator());

        _notificationsMenuItem.Click += (_, _) => ToggleGlobalNotificationsFromTray();
        _trayMenu.Items.Add(_notificationsMenuItem);

        _resumeAlertsMenuItem.Click += (_, _) => SetNotificationPauseFromTray(NotificationPausePreset.Resume);
        _trayMenu.Items.Add(_resumeAlertsMenuItem);

        _pauseOneHourMenuItem.Click += (_, _) => SetNotificationPauseFromTray(NotificationPausePreset.OneHour);
        _pauseUntilMorningMenuItem.Click += (_, _) => SetNotificationPauseFromTray(NotificationPausePreset.UntilMorning);
        _pauseAlertsMenuItem.DropDownItems.Add(_pauseOneHourMenuItem);
        _pauseAlertsMenuItem.DropDownItems.Add(_pauseUntilMorningMenuItem);
        ConfigureSubMenu(_pauseAlertsMenuItem);
        _trayMenu.Items.Add(_pauseAlertsMenuItem);

        _autoStartMenuItem.Click += (_, _) => ToggleAutoStartFromTray();
        _trayMenu.Items.Add(_autoStartMenuItem);

        _englishMenuItem.Click += (_, _) => SwitchLanguageFromTray(AppLanguages.English);
        _russianMenuItem.Click += (_, _) => SwitchLanguageFromTray(AppLanguages.Russian);
        _languageMenuItem.DropDownItems.Add(_englishMenuItem);
        _languageMenuItem.DropDownItems.Add(_russianMenuItem);
        ConfigureSubMenu(_languageMenuItem);
        _trayMenu.Items.Add(_languageMenuItem);
        foreach (var skin in Enum.GetValues<AppSkin>())
        {
            var item = new ToolStripMenuItem { Tag = skin };
            item.Click += (_, _) =>
            {
                if (_settings.Skin == skin) return;
                var next = _settings.Clone();
                next.Skin = skin;
                if (TryCommitFromTray(next)) _mainForm?.ApplyTheme(fromTray: true);
            };
            _themeMenuItem.DropDownItems.Add(item);
        }
        ConfigureSubMenu(_themeMenuItem);
        _trayMenu.Items.Add(_themeMenuItem);

        _trayMenu.Items.Add(new ToolStripSeparator());

        _exitMenuItem.Click += (_, _) => ExitApplication();
        _trayMenu.Items.Add(_exitMenuItem);

        UpdateServiceMenuTexts();

        _trayMenu.Opening += (_, _) =>
        {
            if (_mailboxMenu.Visible) _mailboxMenu.Close();
            if (_settings.NotificationsPausedUntilUtc.HasValue &&
                !NotificationPauseSchedule.IsActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow))
            {
                HandlePauseExpiredOnUi();
            }

            UpdatePauseMenuItems();
            ApplyMenuMetrics(_trayMenu, _settings.TrayMenuSize);
            _refreshMenuItem.Enabled = _coordinator.CurrentState.ActiveMailboxCount > 0;
            _notificationsMenuItem.Checked = _settings.SoundEnabled || _settings.SystemNotificationsEnabled;
            _autoStartMenuItem.Checked = _settings.LaunchOnStartup;
            _englishMenuItem.Checked = string.Equals(_settings.Language, AppLanguages.English, StringComparison.OrdinalIgnoreCase);
            _russianMenuItem.Checked = string.Equals(_settings.Language, AppLanguages.Russian, StringComparison.OrdinalIgnoreCase);
        };
    }

    private void UpdateServiceMenuTexts()
    {
        var lang = _settings.Language;
        _refreshMenuItem.Text = AppStrings.TrayMenuCheckNow(lang);
        _manageMenuItem.Text = AppStrings.TrayMenuManageMailboxes(lang);
        _notificationsMenuItem.Text = AppStrings.TrayMenuSoundAndNotifications(lang).Replace("&", "&&");
        _pauseAlertsMenuItem.Text = AppStrings.TrayMenuPauseAlerts(lang);
        _pauseOneHourMenuItem.Text = AppStrings.TrayMenuPauseOneHour(lang);
        _pauseUntilMorningMenuItem.Text = AppStrings.TrayMenuPauseUntilMorning(lang);
        UpdatePauseMenuItems();
        _autoStartMenuItem.Text = AppStrings.TrayMenuLaunchOnStartup(lang);
        _themeMenuItem.Text = AppStrings.TrayMenuTheme(lang);
        foreach (ToolStripMenuItem item in _themeMenuItem.DropDownItems)
        {
            var skin = (AppSkin)item.Tag!;
            item.Text = AppStrings.SkinName(skin, lang);
            item.Checked = skin == _settings.Skin;
        }
        _languageMenuItem.Text = AppStrings.TrayMenuLanguage(lang);
        _exitMenuItem.Text = AppStrings.TrayMenuExit(lang);
    }

    private void UpdatePauseMenuItems()
    {
        var now = DateTimeOffset.UtcNow;
        var activeUntil = NotificationPauseSchedule.NormalizeActive(_settings.NotificationsPausedUntilUtc, now);
        if (activeUntil.HasValue)
        {
            var untilText = NotificationPauseSchedule.FormatUntil(activeUntil.Value, now, _settings.Language);
            _resumeAlertsMenuItem.Text = AppStrings.TrayMenuResumeAlerts(untilText, _settings.Language);
            _resumeAlertsMenuItem.Visible = true;
        }
        else
        {
            _resumeAlertsMenuItem.Visible = false;
        }
    }

    private void SetNotificationPauseFromTray(NotificationPausePreset preset)
    {
        var next = _settings.Clone();
        next.NotificationsPausedUntilUtc = NotificationPauseSchedule.CalculatePauseUntilUtc(preset, DateTimeOffset.UtcNow);
        if (TryCommitFromTray(next))
        {
            _mainForm?.SyncNotificationsPausedUntil(next.NotificationsPausedUntilUtc);
        }
    }

    private void SchedulePauseExpiryIfNeeded()
    {
        var activeUntil = NotificationPauseSchedule.NormalizeActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow);
        _pauseExpiryScheduler.Schedule(activeUntil, () => PostToUi(HandlePauseExpiredOnUi));
    }

    private void HandlePauseExpiredOnUi()
    {
        if (_exiting || _disposed || !_settings.NotificationsPausedUntilUtc.HasValue)
        {
            return;
        }

        if (NotificationPauseSchedule.IsActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow))
        {
            SchedulePauseExpiryIfNeeded();
            return;
        }

        _settings.NotificationsPausedUntilUtc = null;
        _coordinator.ApplySettings(_settings);
        _currentState = _coordinator.CurrentState;
        UpdatePauseMenuItems();
        UpdateTrayVisuals(_currentState);
        _mainForm?.SyncNotificationsPausedUntil(null);
    }

    private Task<TestNotificationResult> SendTestNotificationAsync(string language)
    {
        var tcs = new TaskCompletionSource<TestNotificationResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        void Execute()
        {
            if (_exiting || _disposed)
            {
                tcs.TrySetResult(new TestNotificationResult(false, AppStrings.TestNotificationUnavailable(language)));
                return;
            }

            try
            {
                _soundNotifier.PlayNewMailSound(_settings.CustomSoundPath);
                _lastNotificationWebUrl = null;
                _notifyIcon.BalloonTipTitle = AppStrings.TestNotificationTitle(language);
                _notifyIcon.BalloonTipText = AppStrings.TestNotificationBody(language);
                _notifyIcon.BalloonTipIcon = ToolTipIcon.Info;
                _notifyIcon.ShowBalloonTip(5000);
                tcs.TrySetResult(new TestNotificationResult(true));
            }
            catch (Exception ex)
            {
                _logger.Warn($"Failed to display test notification: {ex.Message}");
                tcs.TrySetResult(new TestNotificationResult(false, AppStrings.TestNotificationUnavailable(language)));
            }
        }

        if (!_uiMarshaller.IsDisposed && _uiMarshaller.IsHandleCreated)
        {
            if (!_uiMarshaller.InvokeRequired)
            {
                Execute();
            }
            else
            {
                PostToUi(Execute);
            }
        }
        else
        {
            tcs.TrySetResult(new TestNotificationResult(false, AppStrings.TestNotificationUnavailable(language)));
        }

        return tcs.Task;
    }

    private void SwitchLanguageFromTray(string language)
    {
        var normalized = AppLanguages.Normalize(language);
        if (string.Equals(_settings.Language, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var next = _settings.Clone();
        next.Language = normalized;
        if (TryCommitFromTray(next))
        {
            _mainForm?.SyncLanguage(normalized);
        }
    }

    private void ToggleGlobalNotificationsFromTray()
    {
        var next = _settings.Clone();
        next.ToggleGlobalNotificationsFromTray();
        if (TryCommitFromTray(next))
        {
            _mainForm?.SyncGlobalNotificationToggles(
                next.SoundEnabled,
                next.SystemNotificationsEnabled,
                next.RestoreSoundEnabled,
                next.RestoreSystemNotificationsEnabled);
        }
    }

    private void ToggleAutoStartFromTray()
    {
        var next = _settings.Clone();
        next.LaunchOnStartup = !next.LaunchOnStartup;
        if (TryCommitFromTray(next))
            _mainForm?.SyncAutoStartToggle(next.LaunchOnStartup);
    }

    private bool TryCommitFromTray(AppSettings next)
    {
        try
        {
            CommitSettings(next, null, null);
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Ошибка изменения настроек из трея.", ex);
            _lastNotificationWebUrl = null;
            _notifyIcon.ShowBalloonTip(4000, AppStrings.TraySettingsNotSavedTitle(_settings.Language), ex.Message, ToolTipIcon.Warning);
            return false;
        }
    }

    private void CommitSettings(AppSettings next, string? mailboxId, string? password)
    {
        next.Normalize();
        var previousLanguage = _settings.Language;
        var previousMenuSize = _settings.TrayMenuSize;
        var previousPause = _settings.NotificationsPausedUntilUtc;
        _writer.Save(_settings, next, mailboxId, password);
        _settings = next.Clone();
        AppStrings.CurrentLanguage = _settings.Language;
        if (Theme.Skin != _settings.Skin)
        {
            Theme.Skin = _settings.Skin;
            UpdateServiceMenuTexts();
            ApplyThemeToTrayMenus();
            _mainForm?.ApplyTheme();
        }
        var restart = mailboxId != null && !string.IsNullOrEmpty(password)
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { mailboxId }
            : null;
        _coordinator.ApplySettings(_settings, restart);
        _currentState = _coordinator.CurrentState;

        if (previousPause != _settings.NotificationsPausedUntilUtc)
        {
            SchedulePauseExpiryIfNeeded();
            UpdatePauseMenuItems();
            UpdateTrayVisuals(_currentState);
        }

        if (!string.Equals(previousLanguage, _settings.Language, StringComparison.OrdinalIgnoreCase))
        {
            UpdateServiceMenuTexts();
            UpdateTrayVisuals(_currentState);
            _mainForm?.ApplyLanguage(_settings.Language);
        }

        if (!string.Equals(previousMenuSize, _settings.TrayMenuSize, StringComparison.OrdinalIgnoreCase))
        {
            ApplyMenuSize(_settings.TrayMenuSize);
        }
    }

    private void ShowMainWindow()
    {
        if (_mailboxMenu.Visible) _mailboxMenu.Close();
        if (_exiting)
        {
            return;
        }

        if (_mainForm is null || _mainForm.IsDisposed)
        {
            _mainForm = new MainForm(
                initialSettings: _settings,
                initialState: _currentState,
                credentialStore: _credentialStore,
                webLauncher: _webLauncher,
                coordinator: _coordinator,
                logger: _logger,
                onSettingsCommitted: CommitSettings,
                updateChecker: _updateChecker,
                sendTestNotificationAsync: SendTestNotificationAsync);
        }

        _mainForm.ShowAndFocus();
    }

    private void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _logger.Info("Завершение Почтовой чекалки.");
        _activationWatchCts.Cancel();
        _pauseExpiryScheduler.Cancel();

        _coordinator.StateChanged -= OnCoordinatorStateChanged;
        _coordinator.MailIncreased -= OnCoordinatorMailIncreased;

        if (_mailboxMenu.Visible)
        {
            _mailboxMenu.Close();
        }

        if (_trayMenu.Visible)
        {
            _trayMenu.Close();
        }

        _notifyIcon.Visible = false;

        if (_mainForm is not null && !_mainForm.IsDisposed)
        {
            _mainForm.AllowApplicationExit();
            _mainForm.Close();
            _mainForm.Dispose();
            _mainForm = null;
        }

        try
        {
            _coordinator.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Не блокируем выход приложения.
        }

        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
            _activationWatchCts.Cancel();
            try
            {
                _signalWatcherTask?.Wait(TimeSpan.FromMilliseconds(500));
            }
            catch
            {
                // Не блокируем освобождение ресурсов при завершении.
            }

            _activationWatchCts.Dispose();
            _pauseExpiryScheduler.Dispose();
            _updateChecker.Dispose();

            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();

            foreach (ToolStripItem item in _mailboxMenu.Items)
            {
                item.Image?.Dispose();
            }

            _mailboxMenu.Dispose();
            _trayMenu.Dispose();
            _currentTrayIcon?.Dispose();
            _uiMarshaller.Dispose();
        }

        base.Dispose(disposing);
    }

    private void OnSystemUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.Locale || _exiting || _disposed)
        {
            return;
        }

        PostToUi(() =>
        {
            if (_exiting || _disposed)
            {
                return;
            }

            SystemTimeFormat.RefreshSystemCache();
            UpdateServiceMenuTexts();
            UpdateTrayVisuals(_currentState);
            _mainForm?.RefreshSystemTimeFormat();
        });
    }

    private void PostToUi(Action action)
    {
        if (_exiting || _uiMarshaller.IsDisposed || !_uiMarshaller.IsHandleCreated)
        {
            return;
        }

        try
        {
            _uiMarshaller.BeginInvoke(action);
        }
        catch (ObjectDisposedException)
        {
            // Приложение завершает работу.
        }
        catch (InvalidOperationException)
        {
            // Дескриптор уже уничтожен.
        }
    }

    private static Icon CreateScaledTrayIcon(int totalUnread, bool hasErrors, bool isChecking)
    {
        var iconSize = Math.Max(16, Math.Max(SystemInformation.SmallIconSize.Width, 32));
        return IconRenderer.CreateTrayIcon(totalUnread, hasErrors, isChecking, iconSize);
    }

    private static TrayMenuCountTone GetMenuCountTone(MailboxSnapshot mailbox)
    {
        if (!mailbox.Enabled || mailbox.State == MailboxConnectionState.Pending)
        {
            return TrayMenuCountTone.Muted;
        }

        if (mailbox.HasError)
        {
            return TrayMenuCountTone.Error;
        }

        return (mailbox.UnreadCount ?? 0) == 0
            ? TrayMenuCountTone.Muted
            : TrayMenuCountTone.Default;
    }

    private static string FormatMenuCount(MailboxSnapshot mailbox, string language)
    {
        if (!mailbox.Enabled)
        {
            return AppStrings.TrayCountOff(language);
        }

        if (mailbox.HasError)
        {
            return mailbox.UnreadCount.HasValue ? $"{mailbox.UnreadCount} (!)" : AppStrings.TrayCountError(language);
        }

        if (mailbox.State == MailboxConnectionState.Reconnecting)
        {
            return mailbox.UnreadCount is > 0 ? $"{mailbox.UnreadCount} …" : "…";
        }

        if (mailbox.State == MailboxConnectionState.Pending)
        {
            return "…";
        }

        return mailbox.UnreadCount is > 0 ? mailbox.UnreadCount.Value.ToString() : string.Empty;
    }
}
