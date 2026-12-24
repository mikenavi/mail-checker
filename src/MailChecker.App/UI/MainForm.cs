using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using MailChecker.Core.WebView;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MailChecker.App.UI;

/// <summary>
/// Тонкий WinForms-хост поверх Microsoft Edge WebView2 для окна настройки ящиков.
/// Фронтенд загружается из встроенных EmbeddedResource по виртуальному HTTPS-origin без локального сервера.
/// </summary>
internal sealed class MainForm : Form
{
    private const string WebView2DownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";
    private const int MaxAutoReloadAttempts = 1;
    private static readonly TimeSpan CrashReloadResetWindow = TimeSpan.FromMinutes(1);

    private enum FallbackKind
    {
        None = 0,
        MissingWebDist = 1,
        RuntimeNotFound = 2,
        InitFailed = 3,
        ProcessExited = 4
    }

    private readonly IWebLauncher _webLauncher;
    private readonly IAppLogger _logger;
    private readonly EmbeddedWebAssets _assets;
    private readonly WebViewBridge _bridge;
    private readonly WebViewIdleReleaseController _lifecycle;
    private readonly Icon _appIcon;

    private string _language;
    private FallbackKind _activeFallback = FallbackKind.None;
    private WebView2? _webView;
    private Panel? _fallbackPanel;
    private int _crashReloadAttempts;
    private DateTimeOffset _lastCrashUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastWebViewReleaseUtc = DateTimeOffset.MinValue;
    private long _webViewSessionId;
    private long _activeInitSessionId;
    private bool _allowClose;
    private bool _initializing;
    private bool _coreConfigured;

    public MainForm(
        AppSettings initialSettings,
        AggregatedMailState initialState,
        ICredentialStore credentialStore,
        IWebLauncher webLauncher,
        MailMonitorCoordinator coordinator,
        IAppLogger logger,
        Action<AppSettings, string?, string?> onSettingsCommitted,
        IUpdateChecker? updateChecker = null,
        Func<string, Task<TestNotificationResult>>? sendTestNotificationAsync = null)
    {
        _webLauncher = webLauncher;
        _logger = logger;
        _assets = new EmbeddedWebAssets(
            assembly: typeof(MainForm).Assembly,
            resourcePrefix: EmbeddedWebAssets.DefaultResourcePrefix,
            allowedScheme: Uri.UriSchemeHttps);
        _appIcon = IconRenderer.CreateAppWindowIcon();
        _language = AppLanguages.Normalize(initialSettings.Language);

        WebViewIdleReleaseController? lifecycle = null;
        _bridge = new WebViewBridge(
            initialSettings: initialSettings,
            initialState: initialState,
            credentialStore: credentialStore,
            webLauncher: webLauncher,
            coordinator: coordinator,
            logger: logger,
            onSettingsCommitted: onSettingsCommitted,
            onHideWindow: HideWindowToTray,
            postJsonToUi: PostJsonToWebView,
            dispatchToUi: DispatchToUiThread,
            chooseBackupFile: ChooseBackupFile,
            updateChecker: updateChecker,
            sendTestNotificationAsync: sendTestNotificationAsync,
            onRetentionStateChanged: () => lifecycle?.NotifyRetentionStateChanged());

        _lifecycle = new WebViewIdleReleaseController(
            isRetentionActive: () => _bridge.ShouldRetainWebView,
            onReleaseRequested: OnIdleReleaseRequested,
            trayAvailable: true);
        lifecycle = _lifecycle;

        SuspendLayout();

        Text = AppStrings.AppName(_language);
        Icon = _appIcon;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Canvas;
        ForeColor = Theme.TextPrimary;
        Font = Theme.FontBody;

        var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
        var minW = Math.Min(ScalePx(800), Math.Max(640, workArea.Width - 40));
        var minH = Math.Min(ScalePx(540), Math.Max(460, workArea.Height - 40));
        var initW = Math.Clamp(ScalePx(960), minW, Math.Max(minW, workArea.Width - 48));
        var initH = Math.Clamp(ScalePx(766), minH, Math.Max(minH, workArea.Height - 48));
        MinimumSize = new Size(minW, minH);
        Size = new Size(initW, initH);

        ResumeLayout(true);

        Load += OnFormLoad;
    }

    public void AllowApplicationExit() => _allowClose = true;

    public void ShowAndFocus()
    {
        if (IsDisposed)
        {
            return;
        }

        _lifecycle.OnWindowShown();

        if (!Visible)
        {
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        _ = EnsureWebViewActiveAsync();
    }

    public void UpdateLiveState(AggregatedMailState state)
    {
        if (IsDisposed)
        {
            return;
        }

        _bridge.UpdateLiveState(state);
    }

    public void SyncAutoStartToggle(bool enabled)
    {
        if (IsDisposed)
        {
            return;
        }

        _bridge.SyncAutoStartToggle(enabled);
    }

    public void SyncGlobalNotificationToggles(
        bool soundEnabled,
        bool systemNotificationsEnabled,
        bool? restoreSoundEnabled = null,
        bool? restoreSystemNotificationsEnabled = null)
    {
        if (IsDisposed)
        {
            return;
        }

        _bridge.SyncGlobalNotificationToggles(
            soundEnabled,
            systemNotificationsEnabled,
            restoreSoundEnabled,
            restoreSystemNotificationsEnabled);
    }

    public void SyncNotificationsPausedUntil(DateTimeOffset? pausedUntilUtc)
    {
        if (IsDisposed)
        {
            return;
        }

        _bridge.SyncNotificationsPausedUntil(pausedUntilUtc);
    }

    public void RefreshSystemTimeFormat()
    {
        if (IsDisposed)
        {
            return;
        }

        _bridge.RefreshSystemTimeFormat();
    }

    public void ApplyLanguage(string language)
    {
        if (IsDisposed)
        {
            return;
        }

        _language = AppLanguages.Normalize(language);
        Text = AppStrings.AppName(_language);

        if (_activeFallback != FallbackKind.None && _fallbackPanel is not null)
        {
            ShowFallbackPanel(_activeFallback);
        }
    }

    public void SyncLanguage(string language)
    {
        if (IsDisposed)
        {
            return;
        }

        ApplyLanguage(language);
        _bridge.SyncLanguage(_language);
    }

    public void ApplyTheme(bool fromTray = false)
    {
        if (IsDisposed) return;
        BackColor = Theme.Canvas;
        ForeColor = Theme.TextPrimary;
        if (IsHandleCreated) NativeDarkMode.ApplyWindowDarkChrome(Handle);
        if (_webView is not null) _webView.DefaultBackgroundColor = Theme.Canvas;
        if (fromTray) _bridge.SyncTheme(Theme.Skin);
    }

    public void OpenAddMailboxFlow(string presetId = ProviderPresets.GmailId)
    {
        if (IsDisposed)
        {
            return;
        }

        _bridge.RequestAddMailboxFlow(presetId);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeDarkMode.ApplyWindowDarkChrome(Handle);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Load -= OnFormLoad;
            _lifecycle.Dispose();
            DetachWebView(markReleaseTimestamp: false, notifyLifecycleDetached: false);
            _fallbackPanel?.Dispose();
            _fallbackPanel = null;
            _bridge.Dispose();
            _appIcon.Dispose();
        }

        base.Dispose(disposing);
    }

    private void CreateWebViewControl()
    {
        DetachWebView(markReleaseTimestamp: false, notifyLifecycleDetached: false, advanceSession: false);

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Theme.Canvas
        };

        Controls.Add(_webView);
        _webView.BringToFront();
        _lifecycle.OnWebViewAttached();
    }

    private void DetachWebView(
        bool markReleaseTimestamp = false,
        bool notifyLifecycleDetached = true,
        bool advanceSession = true)
    {
        if (advanceSession)
        {
            Interlocked.Increment(ref _webViewSessionId);
        }

        _coreConfigured = false;
        if (notifyLifecycleDetached)
        {
            _lifecycle.OnWebViewDetached();
        }

        _bridge.ResetUiReady();

        if (_webView is null)
        {
            return;
        }

        if (markReleaseTimestamp)
        {
            _lastWebViewReleaseUtc = DateTimeOffset.UtcNow;
        }

        try
        {
            if (_webView.CoreWebView2 is { } core)
            {
                core.WebResourceRequested -= OnWebResourceRequested;
                core.ContextMenuRequested -= OnContextMenuRequested;
                core.WebMessageReceived -= OnWebMessageReceived;
                core.NavigationStarting -= OnNavigationStarting;
                core.FrameNavigationStarting -= OnFrameNavigationStarting;
                core.NewWindowRequested -= OnNewWindowRequested;
                core.DownloadStarting -= OnDownloadStarting;
                core.PermissionRequested -= OnPermissionRequested;
                core.ProcessFailed -= OnProcessFailed;
            }
        }
        catch
        {
            // Игнорируем отписку при уже завершённом процессе WebView2.
        }

        Controls.Remove(_webView);
        _webView.Dispose();
        _webView = null;
    }

    private void OnFormLoad(object? sender, EventArgs e)
    {
        if (Visible && !IsDisposed)
        {
            _lifecycle.OnWindowShown();
            _ = EnsureWebViewActiveAsync();
        }
    }

    private bool HasActiveInitialization() =>
        _initializing && Volatile.Read(ref _webViewSessionId) == _activeInitSessionId;

    private Task EnsureWebViewActiveAsync()
    {
        if (IsDisposed || !Visible)
        {
            return Task.CompletedTask;
        }

        if (HasActiveInitialization() || (_webView is not null && !_webView.IsDisposed && _coreConfigured))
        {
            return Task.CompletedTask;
        }

        return InitializeWebViewAsync();
    }

    private bool IsSessionStale(long sessionId) =>
        IsDisposed || Volatile.Read(ref _webViewSessionId) != sessionId;

    private async Task InitializeWebViewAsync()
    {
        if (HasActiveInitialization() || IsDisposed)
        {
            return;
        }

        _initializing = true;
        var sessionId = Interlocked.Increment(ref _webViewSessionId);
        _activeInitSessionId = sessionId;

        try
        {
            HideFallbackPanel();

            if (!_assets.HasIndexHtml)
            {
                _logger.Error("Встроенная сборка интерфейса (dist/index.html) отсутствует в ресурсах приложения.");
                ShowFallbackPanel(FallbackKind.MissingWebDist);
                return;
            }

            var userDataFolder = GetWebViewUserDataFolder();
            Directory.CreateDirectory(userDataFolder);

            var retriedAfterRecentRelease = false;
            while (true)
            {
                if (IsSessionStale(sessionId))
                {
                    return;
                }

                if (!_coreConfigured || _webView is null || _webView.IsDisposed)
                {
                    CreateWebViewControl();
                }

                var webView = _webView;
                if (webView is null || webView.IsDisposed)
                {
                    return;
                }

                try
                {
                    var environment = await CoreWebView2Environment.CreateAsync(
                        browserExecutableFolder: null,
                        userDataFolder: userDataFolder,
                        options: null);

                    if (IsSessionStale(sessionId) || !ReferenceEquals(_webView, webView) || webView.IsDisposed)
                    {
                        return;
                    }

                    await webView.EnsureCoreWebView2Async(environment);

                    if (IsSessionStale(sessionId) || !ReferenceEquals(_webView, webView) || webView.IsDisposed || webView.CoreWebView2 is null)
                    {
                        return;
                    }

                    var core = webView.CoreWebView2;
                    if (!_coreConfigured)
                    {
                        ConfigureCoreWebView2(core);
                        _coreConfigured = true;
                    }

                    _crashReloadAttempts = 0;
                    _lastCrashUtc = DateTimeOffset.MinValue;
                    webView.Visible = true;
                    core.Navigate(EmbeddedWebAssets.EntryUrl);
                    return;
                }
                catch (WebView2RuntimeNotFoundException)
                {
                    throw;
                }
                catch (Exception) when (
                    !IsSessionStale(sessionId) &&
                    !retriedAfterRecentRelease &&
                    DateTimeOffset.UtcNow - _lastWebViewReleaseUtc < TimeSpan.FromSeconds(5))
                {
                    // Previous WebView2 browser process may still be finishing graceful shutdown on this userDataFolder.
                    retriedAfterRecentRelease = true;
                    DetachWebView(markReleaseTimestamp: false, notifyLifecycleDetached: true, advanceSession: false);
                    await Task.Delay(350);
                }
            }
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            if (IsSessionStale(sessionId))
            {
                return;
            }

            _logger.Warn($"Microsoft Edge WebView2 Runtime не установлен: {ex.Message}");
            DetachWebView(markReleaseTimestamp: false, notifyLifecycleDetached: true, advanceSession: false);
            ShowFallbackPanel(FallbackKind.RuntimeNotFound);
        }
        catch (Exception ex)
        {
            if (IsSessionStale(sessionId))
            {
                return;
            }

            _logger.Error("Не удалось инициализировать WebView2.", ex);
            DetachWebView(markReleaseTimestamp: false, notifyLifecycleDetached: true, advanceSession: false);
            ShowFallbackPanel(FallbackKind.InitFailed);
        }
        finally
        {
            if (_activeInitSessionId == sessionId)
            {
                _initializing = false;
            }
        }
    }

    private void OnIdleReleaseRequested(long releaseToken)
    {
        DispatchToUiThread(() =>
        {
            if (IsDisposed || _allowClose || Visible)
            {
                return;
            }

            if (!_lifecycle.TryConsumeRelease(releaseToken))
            {
                return;
            }

            DetachWebView(markReleaseTimestamp: true, notifyLifecycleDetached: false);
            _logger.Info("WebView2 освобождён после скрытия окна настроек в трей.");
        });
    }

    private void ConfigureCoreWebView2(CoreWebView2 core)
    {
        var settings = core.Settings;
        settings.IsScriptEnabled = true;
        settings.IsWebMessageEnabled = true;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDefaultContextMenusEnabled = true;
        settings.AreDevToolsEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;

        try
        {
            core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Auto;
            core.Profile.IsGeneralAutofillEnabled = false;
            core.Profile.IsPasswordAutosaveEnabled = false;
        }
        catch (Exception ex)
        {
            _logger.Warn($"Дополнительные настройки профиля WebView2 не применились: {ex.Message}");
        }

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.ContextMenuRequested += OnContextMenuRequested;
        core.WebMessageReceived += OnWebMessageReceived;
        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.DownloadStarting += OnDownloadStarting;
        core.PermissionRequested += OnPermissionRequested;
        core.ProcessFailed += OnProcessFailed;
    }

    private static void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        if (!args.ContextMenuTarget.IsEditable)
        {
            args.Handled = true;
            return;
        }

        for (var i = args.MenuItems.Count - 1; i >= 0; i--)
        {
            if (args.MenuItems[i].Name is not ("cut" or "copy" or "paste" or "selectAll" or "undo" or "redo"))
            {
                args.MenuItems.RemoveAt(i);
            }
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (IsDisposed || _webView?.CoreWebView2 is not { } core || !ReferenceEquals(core, sender))
        {
            return;
        }

        if (!EmbeddedWebAssets.IsTrustedOrigin(e.Request.Uri, out var requestUri) || requestUri is null)
        {
            e.Response = core.Environment.CreateWebResourceResponse(
                Stream.Null,
                403,
                "Forbidden",
                "Content-Type: text/plain; charset=utf-8\r\nX-Content-Type-Options: nosniff");
            return;
        }

        var method = e.Request.Method;
        var isGet = string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase);
        var isHead = string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);
        if (!isGet && !isHead)
        {
            e.Response = core.Environment.CreateWebResourceResponse(
                Stream.Null,
                405,
                "Method Not Allowed",
                "Content-Type: text/plain; charset=utf-8\r\nX-Content-Type-Options: nosniff");
            return;
        }

        if (!_assets.TryOpenAsset(requestUri, out var stream, out var contentType) || stream is null)
        {
            e.Response = core.Environment.CreateWebResourceResponse(
                Stream.Null,
                404,
                "Not Found",
                "Content-Type: text/plain; charset=utf-8\r\nX-Content-Type-Options: nosniff");
            return;
        }

        var headers = EmbeddedWebAssets.BuildResponseHeaders(contentType);
        if (isHead)
        {
            stream.Dispose();
            e.Response = core.Environment.CreateWebResourceResponse(Stream.Null, 200, "OK", headers);
            return;
        }

        e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK", headers);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!EmbeddedWebAssets.IsAllowedDocumentNavigation(e.Uri))
        {
            e.Cancel = true;
            _logger.Warn("WebView2: заблокирована внешняя или неразрешённая навигация.");
        }
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        e.Cancel = true;
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
    }

    private async Task<string?> ChooseBackupFile(bool export)
    {
        // Leave the WebView2 message callback before starting a modal message loop.
        await Task.Yield();
        if (IsDisposed) return null;
        using FileDialog dialog = export
            ? new SaveFileDialog { FileName = $"MailChecker-{DateTime.Now:yyyy-MM-dd}.json" }
            : new OpenFileDialog();
        dialog.Title = AppStrings.BackupTitle(export, _language);
        dialog.Filter = "JSON (*.json)|*.json";
        dialog.DefaultExt = "json";
        dialog.RestoreDirectory = true;
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Cancel = true;
        e.Handled = true;
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        e.State = CoreWebView2PermissionState.Deny;
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        _logger.Error($"Сбой процесса WebView2: {e.ProcessFailedKind}.");
        var kind = e.ProcessFailedKind;
        if (kind is not (CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited))
            return;

        _bridge.ResetUiReady();
        BeginInvoke(() =>
        {
            if (IsDisposed || sender is not CoreWebView2 core || _webView?.CoreWebView2 != core) return;
            if (kind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                var now = DateTimeOffset.UtcNow;
                if (now - _lastCrashUtc > CrashReloadResetWindow)
                {
                    _crashReloadAttempts = 0;
                }

                _lastCrashUtc = now;
                if (_crashReloadAttempts < MaxAutoReloadAttempts)
                {
                    _crashReloadAttempts++;
                    core.Navigate(EmbeddedWebAssets.EntryUrl);
                    return;
                }
            }
            DetachWebView();
            ShowFallbackPanel(FallbackKind.ProcessExited);
        });
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (IsDisposed || _webView?.CoreWebView2 is not { } core || !ReferenceEquals(core, sender))
        {
            return;
        }

        if (!EmbeddedWebAssets.IsTrustedIpcSource(e.Source))
        {
            _logger.Warn("IPC: отклонено сообщение от недоверенного источника.");
            return;
        }

        string rawMessage;
        try
        {
            rawMessage = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            rawMessage = e.WebMessageAsJson;
        }
        catch (Exception ex)
        {
            _logger.Warn($"IPC: не удалось прочитать входящее сообщение: {ex.Message}");
            return;
        }

        try
        {
            await _bridge.HandleIncomingMessageAsync(rawMessage);
        }
        catch (Exception ex)
        {
            _logger.Error("IPC: необработанная ошибка обработчика сообщения.", ex);
        }
    }

    private void PostJsonToWebView(string json)
    {
        var sessionId = Volatile.Read(ref _webViewSessionId);
        DispatchToUiThread(() =>
        {
            if (IsDisposed ||
                Volatile.Read(ref _webViewSessionId) != sessionId ||
                _webView is null ||
                _webView.IsDisposed ||
                _webView.CoreWebView2 is null)
            {
                return;
            }

            try
            {
                _webView.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch (Exception ex)
            {
                _logger.Warn($"IPC: не удалось отправить сообщение в UI: {ex.Message}");
            }
        });
    }

    private void DispatchToUiThread(Action action)
    {
        if (IsDisposed)
        {
            return;
        }

        if (!InvokeRequired)
        {
            action();
            return;
        }

        try
        {
            BeginInvoke(action);
        }
        catch (ObjectDisposedException)
        {
            // Окно уже закрывается.
        }
        catch (InvalidOperationException)
        {
            // Дескриптор окна уже уничтожен.
        }
    }

    private void HideToTray()
    {
        if (IsDisposed)
        {
            return;
        }

        if (Visible)
        {
            Hide();
        }

        if (!_allowClose)
        {
            _lifecycle.OnWindowHiddenToTray();
        }
    }

    private void HideWindowToTray()
    {
        DispatchToUiThread(HideToTray);
    }

    private void ShowFallbackPanel(FallbackKind kind)
    {
        if (IsDisposed)
        {
            return;
        }

        var (title, description, showRuntimeDownloadButton) = kind switch
        {
            FallbackKind.MissingWebDist => (
                AppStrings.FallbackMissingDistTitle(_language),
                AppStrings.FallbackMissingDistDescription(_language),
                false),
            FallbackKind.RuntimeNotFound => (
                AppStrings.FallbackRuntimeNotFoundTitle(_language),
                AppStrings.FallbackRuntimeNotFoundDescription(_language),
                true),
            FallbackKind.ProcessExited => (
                AppStrings.FallbackProcessExitedTitle(_language),
                AppStrings.FallbackProcessExitedDescription(_language),
                false),
            _ => (
                AppStrings.FallbackInitFailedTitle(_language),
                AppStrings.FallbackInitFailedDescription(_language),
                true)
        };

        if (_webView is not null)
        {
            _webView.Visible = false;
        }

        HideFallbackPanel();
        _activeFallback = kind;

        var container = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Canvas,
            Padding = new Padding(ScalePx(32))
        };

        var card = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = Theme.Surface,
            Padding = new Padding(ScalePx(24)),
            MaximumSize = new Size(ScalePx(560), 0)
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var heading = new Label
        {
            Text = title,
            Font = Theme.FontTitle,
            ForeColor = Theme.TextPrimary,
            BackColor = Color.Transparent,
            AutoSize = true,
            MaximumSize = new Size(ScalePx(500), 0),
            Margin = new Padding(0, 0, 0, ScalePx(10))
        };

        var body = new Label
        {
            Text = description,
            Font = Theme.FontBody,
            ForeColor = Theme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize = true,
            MaximumSize = new Size(ScalePx(500), 0),
            Margin = new Padding(0, 0, 0, ScalePx(18))
        };

        var buttonsRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        if (showRuntimeDownloadButton)
        {
            var downloadButton = CreateFallbackButton(AppStrings.FallbackDownloadRuntimeButton(_language), isPrimary: true);
            downloadButton.Click += (_, _) => _webLauncher.TryOpen(WebView2DownloadUrl, out _);
            buttonsRow.Controls.Add(downloadButton);
        }

        var retryButton = CreateFallbackButton(AppStrings.FallbackRetryButton(_language), isPrimary: !showRuntimeDownloadButton);
        retryButton.Click += async (_, _) => await InitializeWebViewAsync();
        buttonsRow.Controls.Add(retryButton);

        card.Controls.Add(heading);
        card.Controls.Add(body);
        card.Controls.Add(buttonsRow);

        container.Controls.Add(card);

        void CenterCard()
        {
            card.Location = new Point(
                Math.Max(ScalePx(24), (container.ClientSize.Width - card.Width) / 2),
                Math.Max(ScalePx(24), (container.ClientSize.Height - card.Height) / 2));
        }

        container.Resize += (_, _) => CenterCard();
        container.Paint += (_, e) =>
        {
            var rect = new Rectangle(card.Left - 1, card.Top - 1, card.Width + 1, card.Height + 1);
            using var pen = new Pen(Theme.BorderStrong, 1f);
            e.Graphics.DrawRectangle(pen, rect);
        };

        _fallbackPanel = container;
        Controls.Add(container);
        container.BringToFront();
        CenterCard();
    }

    private void HideFallbackPanel()
    {
        _activeFallback = FallbackKind.None;

        if (_fallbackPanel is null)
        {
            return;
        }

        Controls.Remove(_fallbackPanel);
        _fallbackPanel.Dispose();
        _fallbackPanel = null;
    }

    private Button CreateFallbackButton(string text, bool isPrimary)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat,
            Font = isPrimary ? Theme.FontBodySemiBold : Theme.FontBody,
            BackColor = isPrimary ? Theme.PrimaryBg : Theme.SurfaceHover,
            ForeColor = isPrimary ? Theme.PrimaryFg : Theme.TextPrimary,
            Padding = new Padding(ScalePx(12), ScalePx(6), ScalePx(12), ScalePx(6)),
            Margin = new Padding(0, 0, ScalePx(8), 0),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = isPrimary ? 0 : 1;
        btn.FlatAppearance.BorderColor = Theme.BorderStrong;
        return btn;
    }

    private int ScalePx(int px96) => Theme.Scale(px96, DeviceDpi);

    private static string GetWebViewUserDataFolder() => AppPaths.GetWebViewUserDataDirectory();
}
