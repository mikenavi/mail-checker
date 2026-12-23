using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Security;
using MailChecker.Core.Services;

namespace MailChecker.Core.Imap;

public sealed record ConnectionTestResult(
    bool Success,
    int? UnreadCount,
    bool SupportsIdle,
    string Message);

/// <summary>
/// Координатор фоновой проверки почтовых ящиков.
/// Каждый ящик работает в изолированной задаче (IDLE + периодический опрос + переподключение с backoff).
/// Ошибка одного ящика никогда не останавливает остальные.
/// </summary>
public sealed class MailMonitorCoordinator : IAsyncDisposable
{
    private const int FailureThreshold = 3;
    private static readonly TimeSpan MaxIdleCycle = TimeSpan.FromMinutes(9);

    private readonly IImapClientFactory _clientFactory;
    private readonly ICredentialStore _credentialStore;
    private readonly UnreadNotificationEngine _engine;
    private readonly ReconnectBackoffPolicy _backoffPolicy;
    private readonly IAppLogger _logger;
    private readonly TimeSpan _idleEventDebounce;
    private readonly Func<DateTimeOffset> _clock;

    private readonly object _sync = new();
    private readonly Dictionary<string, WorkerHandle> _workers = new(StringComparer.OrdinalIgnoreCase);

    private int _pollIntervalSeconds = AppSettings.DefaultPollIntervalSeconds;
    private volatile string _language = AppLanguages.Default;
    private bool _disposed;

    public event EventHandler<AggregatedMailState>? StateChanged;
    public event EventHandler<MailIncreaseNotification>? MailIncreased;

    public MailMonitorCoordinator(
        IImapClientFactory clientFactory,
        ICredentialStore credentialStore,
        UnreadNotificationEngine? engine = null,
        ReconnectBackoffPolicy? backoffPolicy = null,
        IAppLogger? logger = null,
        TimeSpan? idleEventDebounce = null,
        Func<DateTimeOffset>? clock = null)
    {
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _credentialStore = credentialStore ?? throw new ArgumentNullException(nameof(credentialStore));
        _engine = engine ?? new UnreadNotificationEngine();
        _backoffPolicy = backoffPolicy ?? new ReconnectBackoffPolicy();
        _logger = logger ?? NullAppLogger.Instance;
        _idleEventDebounce = idleEventDebounce ?? TimeSpan.FromMilliseconds(350);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public AggregatedMailState CurrentState => _engine.GetSnapshot();

    /// <summary>
    /// Применяет актуальные настройки, запуская, перезапуская или останавливая только затронутые ящики.
    /// </summary>
    public void ApplySettings(AppSettings settings, IReadOnlySet<string>? forceRestartMailboxIds = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = settings.Clone();
        normalized.Normalize();

        List<WorkerHandle> toStop = new();
        List<(WorkerHandle Handle, MailboxConfig Config)> toStart = new();

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            Volatile.Write(ref _pollIntervalSeconds, normalized.PollIntervalSeconds);
            _language = normalized.Language;
            _engine.Configure(
                normalized.Mailboxes,
                normalized.SoundEnabled,
                normalized.SystemNotificationsEnabled,
                normalized.Language);

            var desiredById = normalized.Mailboxes.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);

            // Останавливаем удалённые или отключённые ящики.
            foreach (var existingId in _workers.Keys.ToList())
            {
                if (!desiredById.TryGetValue(existingId, out var desired) || !desired.Enabled)
                {
                    toStop.Add(_workers[existingId]);
                    _workers.Remove(existingId);
                }
            }

            // Запускаем новые или перезапускаем те, у которых изменились параметры подключения / пароль.
            foreach (var config in normalized.Mailboxes)
            {
                if (!config.Enabled)
                {
                    continue;
                }

                var forceRestart = forceRestartMailboxIds is not null && forceRestartMailboxIds.Contains(config.Id);
                var newSignature = ConnectionSignature.From(config);

                if (_workers.TryGetValue(config.Id, out var existing))
                {
                    var identityChanged = !string.Equals(existing.Signature.IdentityKey, newSignature.IdentityKey, StringComparison.OrdinalIgnoreCase);
                    if (!forceRestart && existing.Signature.Equals(newSignature))
                    {
                        continue;
                    }

                    toStop.Add(existing);
                    _workers.Remove(config.Id);

                    if (identityChanged)
                    {
                        _engine.ResetBaseline(config.Id);
                    }
                }

                var handle = new WorkerHandle(config.Id, newSignature);
                _workers[config.Id] = handle;
                toStart.Add((handle, config.Clone()));
            }
        }

        foreach (var stopped in toStop)
        {
            stopped.Cancel();
            if (stopped.RunningTask is { } running)
            {
                _ = running.ContinueWith(
                    static (_, state) => ((WorkerHandle)state!).Dispose(),
                    stopped,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            else
            {
                stopped.Dispose();
            }
        }

        foreach (var (handle, config) in toStart)
        {
            handle.Start(RunMailboxLoopAsync(config, handle));
        }

        PublishState(_engine.GetSnapshot());
    }

    /// <summary>
    /// Немедленно запускает внеочередную проверку всех активных ящиков (выводит из IDLE и пауз ожидания).
    /// </summary>
    public void TriggerManualRefreshAll()
    {
        List<WorkerHandle> handles;
        lock (_sync)
        {
            handles = _workers.Values.ToList();
        }

        foreach (var handle in handles)
        {
            handle.RefreshChannel.SignalRefresh();
        }
    }

    /// <summary>
    /// Немедленно проверяет конкретный ящик.
    /// </summary>
    public void TriggerManualRefresh(string mailboxId)
    {
        WorkerHandle? handle;
        lock (_sync)
        {
            _workers.TryGetValue(mailboxId, out handle);
        }

        handle?.RefreshChannel.SignalRefresh();
    }

    /// <summary>
    /// Одноразовая проверка подключения для формы настройки ящика.
    /// </summary>
    public async Task<ConnectionTestResult> TestConnectionAsync(
        MailboxConfig config,
        string? passwordOverride,
        CancellationToken cancellationToken,
        string? language = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        var resolvedLanguage = language is null ? _language : AppLanguages.Normalize(language);

        var password = passwordOverride;
        if (string.IsNullOrEmpty(password) &&
            !_credentialStore.TryGetPassword(config.Id, out password))
        {
            return new ConnectionTestResult(
                Success: false,
                UnreadCount: null,
                SupportsIdle: false,
                Message: AppStrings.ConnectionTestPasswordRequired(resolvedLanguage));
        }

        if (!string.IsNullOrEmpty(password))
        {
            _logger.RegisterSecret(password);
        }

        await using var client = _clientFactory.Create();
        try
        {
            await client.ConnectAndAuthenticateAsync(config, password!, cancellationToken).ConfigureAwait(false);
            var unread = await client.GetUnreadCountAsync(config.EffectiveFolderName, cancellationToken).ConfigureAwait(false);
            var idle = client.SupportsIdle;
            await client.DisconnectAsync(cancellationToken).ConfigureAwait(false);

            return new ConnectionTestResult(
                Success: true,
                UnreadCount: unread,
                SupportsIdle: idle,
                Message: AppStrings.ConnectionTestSuccess(unread, idle, resolvedLanguage));
        }
        catch (OperationCanceledException)
        {
            return new ConnectionTestResult(false, null, false, AppStrings.ConnectionTestCancelled(resolvedLanguage));
        }
        catch (ImapCheckException ex)
        {
            var localizedMessage = ex.FormatMessage(resolvedLanguage);
            _logger.Warn($"Connection test [{config.Id}] failed: {ex.Message}");
            return new ConnectionTestResult(false, null, false, localizedMessage);
        }
        catch (Exception ex)
        {
            _logger.Error($"Unexpected connection test error [{config.Id}]", ex);
            return new ConnectionTestResult(false, null, false, AppStrings.ConnectionTestUnexpectedError(resolvedLanguage));
        }
    }

    private async Task RunMailboxLoopAsync(MailboxConfig config, WorkerHandle handle)
    {
        var ct = handle.CancellationToken;
        var consecutiveFailures = 0;
        var nextQuietReconnect = DateTimeOffset.MinValue;
        var reconnecting = false;

        while (!ct.IsCancellationRequested)
        {
            var iterationGen = handle.RefreshChannel.CurrentGeneration;
            IImapMailboxClient? client = null;
            try
            {
                // Keep the retry or error state visible until a successful unread check.
                if (!reconnecting && consecutiveFailures == 0)
                    PublishState(_engine.MarkChecking(config.Id));

                if (!_credentialStore.TryGetPassword(config.Id, out var password) || string.IsNullOrEmpty(password))
                {
                    throw new ImapCheckException(
                        ImapErrorCode.PasswordMissingInStore,
                        isAuthError: true);
                }

                _logger.RegisterSecret(password);

                client = _clientFactory.Create();
                await client.ConnectAndAuthenticateAsync(config, password, ct).ConfigureAwait(false);

                var useIdle = config.UseIdle && client.SupportsIdle;
                var unread = await client.GetUnreadCountAsync(config.EffectiveFolderName, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                if (reconnecting || consecutiveFailures > 0)
                {
                    _logger.Info($"Mailbox [{config.Id}] IMAP check recovered.");
                    reconnecting = false;
                }
                consecutiveFailures = 0;

                if (useIdle)
                {
                    RecordAndPublishSuccess(config.Id, unread, usingIdle: true);
                    try
                    {
                        await RunIdleSessionAsync(client, config, handle, iterationGen, ct).ConfigureAwait(false);
                    }
                    catch (ImapCheckException ex) when (
                        ex.ErrorCode is ImapErrorCode.IdleInterrupted or ImapErrorCode.ConnectionInterrupted
                        && !ct.IsCancellationRequested && _clock() >= nextQuietReconnect)
                    {
                        // Reopen a dropped IDLE session once. Repeated drops and failed logins use normal backoff.
                        reconnecting = true;
                        PublishState(_engine.MarkReconnecting(config.Id));
                        nextQuietReconnect = _clock().AddMinutes(1);
                        _logger.Info($"Mailbox [{config.Id}] IDLE reconnect ({ex.GetBaseException().GetType().Name}).");
                        continue;
                    }
                }
                else
                {
                    await client.DisconnectAsync(ct).ConfigureAwait(false);
                    await client.DisposeAsync().ConfigureAwait(false);
                    client = null;

                    RecordAndPublishSuccess(config.Id, unread, usingIdle: false);

                    var waitTime = TimeSpan.FromSeconds(Math.Clamp(
                        Volatile.Read(ref _pollIntervalSeconds),
                        AppSettings.MinPollIntervalSeconds,
                        AppSettings.MaxPollIntervalSeconds));

                    await WaitInterruptibleAsync(handle.RefreshChannel, iterationGen, waitTime, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                consecutiveFailures++;
                var failure = ex is SecretStoreException
                    ? new ImapCheckException(ex.Message, isAuthError: true)
                    : ex as ImapCheckException;
                var auth = failure?.IsAuthError == true;
                if (failure is null)
                    _logger.Error($"Mailbox [{config.Id}] unexpected error (attempt {consecutiveFailures})", ex);
                else
                    _logger.Warn($"Mailbox [{config.Id}] check failed (attempt {consecutiveFailures}): {failure.Message}");

                if (!auth && consecutiveFailures < FailureThreshold)
                {
                    PublishState(_engine.MarkReconnecting(config.Id));
                }
                else if (failure is { ErrorCode: null })
                {
                    PublishState(_engine.RecordError(config.Id, failure.Message, auth, _clock()));
                }
                else
                {
                    PublishState(_engine.RecordError(config.Id,
                        failure?.ErrorCode ?? ImapErrorCode.TemporaryCheckError,
                        failure?.ErrorArgument, auth, _clock()));
                }

                var delay = _backoffPolicy.GetDelay(consecutiveFailures, auth);
                await WaitInterruptibleAsync(handle.RefreshChannel, iterationGen, delay, ct).ConfigureAwait(false);
            }
            finally
            {
                if (client is not null)
                {
                    try
                    {
                        await client.DisposeAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // ignore cleanup error
                    }
                }
            }
        }
    }

    private async Task RunIdleSessionAsync(
        IImapMailboxClient client,
        MailboxConfig config,
        WorkerHandle handle,
        long observedGeneration,
        CancellationToken ct)
    {
        var currentGen = observedGeneration;
        while (!ct.IsCancellationRequested && client.IsConnected)
        {
            var pollSec = Math.Clamp(
                Volatile.Read(ref _pollIntervalSeconds),
                AppSettings.MinPollIntervalSeconds,
                AppSettings.MaxPollIntervalSeconds);

            var idleDuration = TimeSpan.FromSeconds(pollSec);
            if (idleDuration > MaxIdleCycle)
            {
                idleDuration = MaxIdleCycle;
            }

            IdleWakeReason wakeReason;
            using (var lease = handle.RefreshChannel.CreateWaitLease(currentGen))
            {
                wakeReason = await client.IdleUntilChangedAsync(
                    config.EffectiveFolderName,
                    idleDuration,
                    lease.Token,
                    ct).ConfigureAwait(false);
            }

            currentGen = handle.RefreshChannel.CurrentGeneration;

            if (wakeReason == IdleWakeReason.ServerEvent && _idleEventDebounce > TimeSpan.Zero)
            {
                await Task.Delay(_idleEventDebounce, ct).ConfigureAwait(false);
            }
            else if (wakeReason == IdleWakeReason.ManualRefresh)
            {
                PublishState(_engine.MarkChecking(config.Id));
            }

            var unread = await client.GetUnreadCountAsync(config.EffectiveFolderName, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                break;
            }

            RecordAndPublishSuccess(config.Id, unread, usingIdle: true);
        }
    }

    private static async Task WaitInterruptibleAsync(
        RefreshChannel channel,
        long observedGeneration,
        TimeSpan duration,
        CancellationToken ct)
    {
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        using var lease = channel.CreateWaitLease(observedGeneration);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lease.Token);
        try
        {
            await Task.Delay(duration, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Ожидание прервано ручным обновлением.
        }
    }

    private void RecordAndPublishSuccess(string mailboxId, int unreadCount, bool usingIdle)
    {
        var (state, notification) = _engine.RecordSuccess(mailboxId, unreadCount, usingIdle, _clock());
        PublishState(state);

        if (notification is not null)
        {
            try
            {
                MailIncreased?.Invoke(this, notification);
            }
            catch (Exception ex)
            {
                _logger.Error("Ошибка в обработчике события нового письма.", ex);
            }
        }
    }

    private void PublishState(AggregatedMailState state)
    {
        try
        {
            StateChanged?.Invoke(this, state);
        }
        catch (Exception ex)
        {
            _logger.Error("Ошибка в обработчике обновления состояния ящиков.", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<WorkerHandle> handles;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            handles = _workers.Values.ToList();
            _workers.Clear();
        }

        foreach (var handle in handles)
        {
            handle.Cancel();
        }

        var tasks = handles
            .Select(h => h.RunningTask)
            .Where(t => t is not null)
            .Cast<Task>()
            .ToArray();

        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Не блокируем выход приложения, если удалённый сокет завис.
            }
        }

        foreach (var handle in handles)
        {
            handle.Dispose();
        }
    }

    private sealed record ConnectionSignature(
        string Host,
        int Port,
        ImapSecurityMode SecurityMode,
        string Username,
        string FolderName,
        bool UseIdle)
    {
        public string IdentityKey => $"{Host}|{Port}|{Username}|{FolderName}";

        public static ConnectionSignature From(MailboxConfig config) => new(
            config.ImapHost.Trim().ToLowerInvariant(),
            config.ImapPort,
            config.SecurityMode,
            config.Username.Trim().ToLowerInvariant(),
            config.EffectiveFolderName,
            config.UseIdle);
    }

    private sealed class WorkerHandle : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private int _disposed;

        public string MailboxId { get; }
        public ConnectionSignature Signature { get; }
        public RefreshChannel RefreshChannel { get; } = new();
        public Task? RunningTask { get; private set; }
        public CancellationToken CancellationToken => _cts.Token;

        public WorkerHandle(string mailboxId, ConnectionSignature signature)
        {
            MailboxId = mailboxId;
            Signature = signature;
        }

        public void Start(Task task) => RunningTask = task;

        public void Cancel()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // already disposed
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _cts.Dispose();
            }
        }
    }

    private sealed class RefreshChannel
    {
        private readonly object _lock = new();
        private long _generation;
        private readonly List<CancellationTokenSource> _activeWaiters = new();

        public long CurrentGeneration
        {
            get
            {
                lock (_lock)
                {
                    return _generation;
                }
            }
        }

        public void SignalRefresh()
        {
            List<CancellationTokenSource> snapshot;
            lock (_lock)
            {
                _generation++;
                snapshot = new List<CancellationTokenSource>(_activeWaiters);
            }

            foreach (var cts in snapshot)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // waiter already ended
                }
            }
        }

        public WaitLease CreateWaitLease(long observedGeneration)
        {
            var cts = new CancellationTokenSource();
            lock (_lock)
            {
                if (_generation != observedGeneration)
                {
                    cts.Cancel();
                }
                else
                {
                    _activeWaiters.Add(cts);
                }
            }

            return new WaitLease(this, cts);
        }

        private void Release(CancellationTokenSource cts)
        {
            lock (_lock)
            {
                _activeWaiters.Remove(cts);
            }

            cts.Dispose();
        }

        public sealed class WaitLease : IDisposable
        {
            private readonly RefreshChannel _owner;
            private readonly CancellationTokenSource _cts;
            private int _disposed;

            internal WaitLease(RefreshChannel owner, CancellationTokenSource cts)
            {
                _owner = owner;
                _cts = cts;
            }

            public CancellationToken Token => _cts.Token;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _owner.Release(_cts);
                }
            }
        }
    }
}
