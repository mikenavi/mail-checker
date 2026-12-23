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
    private const int IdleFallbackThreshold = 3;
    private static readonly TimeSpan MaxIdleCycle = TimeSpan.FromMinutes(9);
    private static readonly TimeSpan MinHealthyIdleDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IdleFallbackCooldown = TimeSpan.FromMinutes(30);

    private readonly IImapClientFactory _clientFactory;
    private readonly ICredentialStore _credentialStore;
    private readonly UnreadNotificationEngine _engine;
    private readonly ReconnectBackoffPolicy _backoffPolicy;
    private readonly IAppLogger _logger;
    private readonly SecretRedactor _redactor = new();
    private readonly TimeSpan _idleEventDebounce;
    private readonly Func<DateTimeOffset> _clock;

    private readonly object _sync = new();
    private readonly Dictionary<string, WorkerHandle> _workers = new(StringComparer.OrdinalIgnoreCase);

    private int _pollIntervalSeconds = AppSettings.DefaultPollIntervalSeconds;
    private volatile string _language = AppLanguages.Default;
    private long _stateVersion;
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
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _engine = engine ?? new UnreadNotificationEngine(_clock);
        _backoffPolicy = backoffPolicy ?? new ReconnectBackoffPolicy();
        _logger = logger ?? NullAppLogger.Instance;
        _idleEventDebounce = idleEventDebounce ?? TimeSpan.FromMilliseconds(350);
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
        AggregatedMailState? stateToPublish = null;
        long publishVersion = 0;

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
                normalized.Language,
                normalized.NotificationsPausedUntilUtc);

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
                    var identityChanged = !string.Equals(existing.Signature.IdentityKey, newSignature.IdentityKey, StringComparison.Ordinal);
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

            stateToPublish = _engine.GetSnapshot();
            publishVersion = Interlocked.Increment(ref _stateVersion);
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
            handle.Start(Task.Run(() => RunMailboxLoopAsync(config, handle), CancellationToken.None));
        }

        if (stateToPublish is not null)
        {
            PublishState(stateToPublish, publishVersion);
        }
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
        if (string.IsNullOrEmpty(password))
        {
            var stored = await Task.Run(
                () => _credentialStore.TryGetPassword(config.Id, out var pwd) ? pwd : null,
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrEmpty(stored))
            {
                return new ConnectionTestResult(
                    Success: false,
                    UnreadCount: null,
                    SupportsIdle: false,
                    Message: AppStrings.ConnectionTestPasswordRequired(resolvedLanguage));
            }

            password = stored;
        }

        if (!string.IsNullOrEmpty(password))
        {
            _logger.RegisterSecret(password);
            _redactor.RegisterSecret(password);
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
        var consecutiveIdleFailures = 0;
        var lastFailureInIdle = false;
        var idleFallbackUntil = DateTimeOffset.MinValue;
        var idleWasDegraded = false;
        var nextQuietReconnect = DateTimeOffset.MinValue;
        var reconnecting = false;

        while (!ct.IsCancellationRequested)
        {
            IImapMailboxClient? client = null;
            var inIdlePhase = false;
            try
            {
                // Keep the retry or error state visible until a successful unread check.
                if (!reconnecting && consecutiveFailures == 0)
                {
                    if (!TryMarkChecking(handle))
                    {
                        break;
                    }
                }

                if (!_credentialStore.TryGetPassword(config.Id, out var password) || string.IsNullOrEmpty(password))
                {
                    throw new ImapCheckException(
                        ImapErrorCode.PasswordMissingInStore,
                        isAuthError: true);
                }

                _logger.RegisterSecret(password);
                _redactor.RegisterSecret(password);

                client = _clientFactory.Create();
                await client.ConnectAndAuthenticateAsync(config, password, ct).ConfigureAwait(false);

                var idleAllowed = config.UseIdle && client.SupportsIdle && _clock() >= idleFallbackUntil;
                var checkGen = handle.RefreshChannel.CurrentGeneration;
                var unread = await client.GetUnreadCountAsync(config.EffectiveFolderName, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                if (reconnecting || (!lastFailureInIdle && consecutiveFailures > 0))
                {
                    _logger.Info($"Mailbox [{config.Id}] IMAP check recovered.");
                    reconnecting = false;
                }

                if (!lastFailureInIdle)
                {
                    consecutiveFailures = 0;
                    consecutiveIdleFailures = 0;
                }

                if (idleAllowed)
                {
                    if (!TryRecordSuccess(handle, unread, usingIdle: true))
                    {
                        break;
                    }

                    inIdlePhase = true;
                    var idleOutcome = await RunIdleSessionAsync(
                        client,
                        config,
                        handle,
                        checkGen,
                        onIdleCycleHealthy: () =>
                        {
                            consecutiveFailures = 0;
                            consecutiveIdleFailures = 0;
                            lastFailureInIdle = false;
                            idleWasDegraded = false;
                            reconnecting = false;
                        },
                        ct).ConfigureAwait(false);

                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    if (idleOutcome.Kind == IdleSessionOutcomeKind.DegradeToPolling)
                    {
                        idleFallbackUntil = _clock().Add(IdleFallbackCooldown);
                        idleWasDegraded = true;
                        consecutiveIdleFailures = 0;
                        consecutiveFailures = 0;
                        lastFailureInIdle = false;
                        reconnecting = false;
                        _logger.Warn($"Mailbox [{config.Id}] IMAP IDLE unavailable ({idleOutcome.Reason}); falling back to polling.");

                        await SafeDisconnectAndDisposeAsync(client, ct).ConfigureAwait(false);
                        client = null;

                        if (!TryRecordIdleFallback(handle, idleOutcome.LatestUnread ?? unread, MailboxEventReasonCode.IdleCommandRejected))
                        {
                            break;
                        }

                        await WaitInterruptibleAsync(handle.RefreshChannel, idleOutcome.LastGeneration, GetPollWaitTime(), ct)
                            .ConfigureAwait(false);
                        continue;
                    }

                    if (idleOutcome.Kind == IdleSessionOutcomeKind.IdleError && idleOutcome.Error is { } idleEx)
                    {
                        if (idleOutcome.IdleElapsed >= MinHealthyIdleDuration)
                        {
                            consecutiveIdleFailures = 0;
                            consecutiveFailures = 0;
                        }

                        if (idleOutcome.FromIdleEntry)
                        {
                            consecutiveIdleFailures++;

                            // Repeated immediate EXAMINE/IDLE failures despite working STATUS:
                            // degrade to polling instead of repeating login + STATUS + failed IDLE.
                            if (idleWasDegraded || consecutiveIdleFailures >= IdleFallbackThreshold)
                            {
                                idleFallbackUntil = _clock().Add(IdleFallbackCooldown);
                                idleWasDegraded = true;
                                consecutiveIdleFailures = 0;
                                consecutiveFailures = 0;
                                lastFailureInIdle = false;
                                reconnecting = false;
                                _logger.Warn($"Mailbox [{config.Id}] IMAP IDLE failed repeatedly; falling back to polling.");

                                await SafeDisconnectAndDisposeAsync(client, ct).ConfigureAwait(false);
                                client = null;

                                if (!TryRecordIdleFallback(handle, idleOutcome.LatestUnread ?? unread, MailboxEventReasonCode.IdleRepeatedDrops))
                                {
                                    break;
                                }

                                await WaitInterruptibleAsync(handle.RefreshChannel, idleOutcome.LastGeneration, GetPollWaitTime(), ct)
                                    .ConfigureAwait(false);
                                continue;
                            }
                        }

                        if (_clock() >= nextQuietReconnect)
                        {
                            // Reopen a dropped IDLE session once. Repeated drops and failed logins use normal backoff.
                            reconnecting = true;
                            lastFailureInIdle = true;
                            if (!TryMarkReconnecting(
                                handle,
                                idleEx.ErrorCode ?? ImapErrorCode.IdleInterrupted,
                                idleEx.ErrorArgument,
                                idleEx.ErrorCode is null ? idleEx.Message : null,
                                MailboxEventOutcomeCode.ReopeningIdle))
                            {
                                break;
                            }

                            nextQuietReconnect = _clock().AddMinutes(1);
                            _logger.Info($"Mailbox [{config.Id}] IDLE reconnect ({idleEx.GetBaseException().GetType().Name}).");
                            continue;
                        }

                        throw idleEx;
                    }
                }
                else
                {
                    consecutiveFailures = 0;
                    consecutiveIdleFailures = 0;
                    lastFailureInIdle = false;
                    reconnecting = false;

                    await SafeDisconnectAndDisposeAsync(client, ct).ConfigureAwait(false);
                    client = null;

                    if (!TryRecordSuccess(handle, unread, usingIdle: false))
                    {
                        break;
                    }

                    await WaitInterruptibleAsync(handle.RefreshChannel, checkGen, GetPollWaitTime(), ct)
                        .ConfigureAwait(false);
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
                var backoffGen = handle.RefreshChannel.CurrentGeneration;
                lastFailureInIdle = inIdlePhase;
                consecutiveFailures++;
                var failure = ex is SecretStoreException
                    ? new ImapCheckException(ex.Message, isAuthError: true)
                    : ex as ImapCheckException;
                var auth = failure?.IsAuthError == true;
                if (failure is null)
                {
                    _logger.Error($"Mailbox [{config.Id}] unexpected error (attempt {consecutiveFailures})", ex);
                }
                else
                {
                    _logger.Warn($"Mailbox [{config.Id}] check failed (attempt {consecutiveFailures}): {failure.Message}");
                }

                bool published;
                if (!auth && consecutiveFailures < FailureThreshold)
                {
                    published = TryMarkReconnecting(
                        handle,
                        failure is { ErrorCode: null } ? null : (failure?.ErrorCode ?? ImapErrorCode.TemporaryCheckError),
                        failure?.ErrorArgument,
                        failure is { ErrorCode: null } ? failure.Message : null,
                        MailboxEventOutcomeCode.RetryingInBackground);
                }
                else if (failure is { ErrorCode: null })
                {
                    published = TryRecordError(handle, failure.Message, auth);
                }
                else
                {
                    published = TryRecordError(handle,
                        failure?.ErrorCode ?? ImapErrorCode.TemporaryCheckError,
                        failure?.ErrorArgument, auth);
                }

                if (!published)
                {
                    break;
                }

                var delay = _backoffPolicy.GetDelay(consecutiveFailures, auth);
                await WaitInterruptibleAsync(handle.RefreshChannel, backoffGen, delay, ct).ConfigureAwait(false);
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

    private TimeSpan GetPollWaitTime() =>
        TimeSpan.FromSeconds(Math.Clamp(
            Volatile.Read(ref _pollIntervalSeconds),
            AppSettings.MinPollIntervalSeconds,
            AppSettings.MaxPollIntervalSeconds));

    private static async Task SafeDisconnectAndDisposeAsync(IImapMailboxClient client, CancellationToken ct)
    {
        try
        {
            await client.DisconnectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Ignore disconnect errors when switching to polling or ending a poll check.
        }
        finally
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

    private async Task<IdleSessionOutcome> RunIdleSessionAsync(
        IImapMailboxClient client,
        MailboxConfig config,
        WorkerHandle handle,
        long observedGeneration,
        Action onIdleCycleHealthy,
        CancellationToken ct)
    {
        var currentGen = observedGeneration;
        var completedAnyCycle = false;
        int? latestUnread = null;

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

            var idleStartedAt = _clock();
            IdleWakeReason wakeReason;
            try
            {
                using var lease = handle.RefreshChannel.CreateWaitLease(currentGen);
                wakeReason = await client.IdleUntilChangedAsync(
                    config.EffectiveFolderName,
                    idleDuration,
                    lease.Token,
                    ct).ConfigureAwait(false);
            }
            catch (ImapCheckException ex) when (ex.ErrorCode == ImapErrorCode.CommandRejected && !ct.IsCancellationRequested)
            {
                return new IdleSessionOutcome(
                    IdleSessionOutcomeKind.DegradeToPolling,
                    Error: ex,
                    Reason: ex.GetBaseException().GetType().Name,
                    IdleElapsed: _clock() - idleStartedAt,
                    FromIdleEntry: !completedAnyCycle,
                    LatestUnread: latestUnread,
                    LastGeneration: handle.RefreshChannel.CurrentGeneration);
            }
            catch (ImapCheckException ex) when (
                ex.ErrorCode is ImapErrorCode.IdleInterrupted or ImapErrorCode.ConnectionInterrupted &&
                !ct.IsCancellationRequested)
            {
                return new IdleSessionOutcome(
                    IdleSessionOutcomeKind.IdleError,
                    Error: ex,
                    Reason: ex.GetBaseException().GetType().Name,
                    IdleElapsed: _clock() - idleStartedAt,
                    FromIdleEntry: !completedAnyCycle,
                    LatestUnread: latestUnread,
                    LastGeneration: handle.RefreshChannel.CurrentGeneration);
            }

            currentGen = handle.RefreshChannel.CurrentGeneration;

            if (wakeReason == IdleWakeReason.ServerEvent && _idleEventDebounce > TimeSpan.Zero)
            {
                await Task.Delay(_idleEventDebounce, ct).ConfigureAwait(false);
            }
            else if (wakeReason == IdleWakeReason.ManualRefresh)
            {
                if (!TryMarkChecking(handle))
                {
                    break;
                }
            }

            int unread;
            try
            {
                unread = await client.GetUnreadCountAsync(config.EffectiveFolderName, ct).ConfigureAwait(false);
            }
            catch (ImapCheckException ex) when (
                ex.ErrorCode is ImapErrorCode.IdleInterrupted or ImapErrorCode.ConnectionInterrupted &&
                !ct.IsCancellationRequested)
            {
                return new IdleSessionOutcome(
                    IdleSessionOutcomeKind.IdleError,
                    Error: ex,
                    Reason: ex.GetBaseException().GetType().Name,
                    IdleElapsed: _clock() - idleStartedAt,
                    FromIdleEntry: false,
                    LatestUnread: latestUnread,
                    LastGeneration: handle.RefreshChannel.CurrentGeneration);
            }

            if (ct.IsCancellationRequested)
            {
                break;
            }

            completedAnyCycle = true;
            latestUnread = unread;
            onIdleCycleHealthy();

            if (!TryRecordSuccess(handle, unread, usingIdle: true))
            {
                break;
            }
        }

        return new IdleSessionOutcome(
            IdleSessionOutcomeKind.Ended,
            Error: null,
            Reason: null,
            IdleElapsed: TimeSpan.Zero,
            FromIdleEntry: false,
            LatestUnread: latestUnread,
            LastGeneration: currentGen);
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

    private bool IsActiveWorkerUnsafe(WorkerHandle handle) =>
        !_disposed &&
        !handle.CancellationToken.IsCancellationRequested &&
        _workers.TryGetValue(handle.MailboxId, out var active) &&
        ReferenceEquals(active, handle);

    private bool TryMarkChecking(WorkerHandle handle)
    {
        AggregatedMailState state;
        long version;
        lock (_sync)
        {
            if (!IsActiveWorkerUnsafe(handle))
            {
                return false;
            }

            state = _engine.MarkChecking(handle.MailboxId);
            version = Interlocked.Increment(ref _stateVersion);
        }

        PublishState(state, version);
        return true;
    }

    private bool TryMarkReconnecting(
        WorkerHandle handle,
        ImapErrorCode? errorCode,
        string? errorArgument,
        string? customReason,
        MailboxEventOutcomeCode outcomeCode)
    {
        AggregatedMailState state;
        long version;
        var safeReason = customReason is null ? null : _redactor.Redact(customReason);
        lock (_sync)
        {
            if (!IsActiveWorkerUnsafe(handle))
            {
                return false;
            }

            state = _engine.MarkReconnecting(
                handle.MailboxId,
                _clock(),
                errorCode,
                errorArgument,
                safeReason,
                outcomeCode);
            version = Interlocked.Increment(ref _stateVersion);
        }

        PublishState(state, version);
        return true;
    }

    private bool TryRecordIdleFallback(WorkerHandle handle, int unreadCount, MailboxEventReasonCode reasonCode)
    {
        AggregatedMailState state;
        MailIncreaseNotification? notification;
        long version;
        lock (_sync)
        {
            if (!IsActiveWorkerUnsafe(handle))
            {
                return false;
            }

            (state, notification) = _engine.RecordIdleFallback(handle.MailboxId, unreadCount, _clock(), reasonCode);
            version = Interlocked.Increment(ref _stateVersion);
        }

        PublishState(state, version);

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

        return true;
    }

    private bool TryRecordError(WorkerHandle handle, string errorMessage, bool isAuthError)
    {
        AggregatedMailState state;
        long version;
        var safeMessage = _redactor.Redact(errorMessage);
        lock (_sync)
        {
            if (!IsActiveWorkerUnsafe(handle))
            {
                return false;
            }

            state = _engine.RecordError(handle.MailboxId, safeMessage, isAuthError, _clock());
            version = Interlocked.Increment(ref _stateVersion);
        }

        PublishState(state, version);
        return true;
    }

    private bool TryRecordError(WorkerHandle handle, ImapErrorCode errorCode, string? errorArgument, bool isAuthError)
    {
        AggregatedMailState state;
        long version;
        lock (_sync)
        {
            if (!IsActiveWorkerUnsafe(handle))
            {
                return false;
            }

            state = _engine.RecordError(handle.MailboxId, errorCode, errorArgument, isAuthError, _clock());
            version = Interlocked.Increment(ref _stateVersion);
        }

        PublishState(state, version);
        return true;
    }

    private bool TryRecordSuccess(WorkerHandle handle, int unreadCount, bool usingIdle)
    {
        AggregatedMailState state;
        MailIncreaseNotification? notification;
        long version;
        lock (_sync)
        {
            if (!IsActiveWorkerUnsafe(handle))
            {
                return false;
            }

            (state, notification) = _engine.RecordSuccess(handle.MailboxId, unreadCount, usingIdle, _clock());
            version = Interlocked.Increment(ref _stateVersion);
        }

        PublishState(state, version);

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

        return true;
    }

    private void PublishState(AggregatedMailState state, long version)
    {
        if (Volatile.Read(ref _stateVersion) != version)
        {
            return;
        }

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
            Interlocked.Increment(ref _stateVersion);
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

    private enum IdleSessionOutcomeKind
    {
        Ended = 0,
        IdleError = 1,
        DegradeToPolling = 2
    }

    private readonly record struct IdleSessionOutcome(
        IdleSessionOutcomeKind Kind,
        ImapCheckException? Error,
        string? Reason,
        TimeSpan IdleElapsed,
        bool FromIdleEntry,
        int? LatestUnread,
        long LastGeneration);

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
            config.Username.Trim(),
            MailboxConfig.NormalizeFolderIdentity(config.EffectiveFolderName),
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
