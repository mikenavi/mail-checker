using System.Collections.Concurrent;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Security;
using MailChecker.Core.Services;

namespace MailChecker.Tests.Fakes;

internal sealed class UnavailableCredentialStore : ICredentialStore
{
    public void SavePassword(string mailboxId, string username, string password) =>
        throw new SecretStoreException(AppStrings.SecretServiceUnavailable(AppLanguages.English));

    public bool TryGetPassword(string mailboxId, out string? password)
    {
        password = null;
        throw new SecretStoreException(AppStrings.SecretServiceUnavailable(AppLanguages.English));
    }

    public bool HasPassword(string mailboxId) => false;

    public void DeletePassword(string mailboxId) =>
        throw new SecretStoreException(AppStrings.SecretServiceUnavailable(AppLanguages.English));
}

internal sealed class InMemoryCredentialStore : ICredentialStore
{
    private readonly ConcurrentDictionary<string, string> _passwords = new(StringComparer.OrdinalIgnoreCase);

    public void SavePassword(string mailboxId, string username, string password)
    {
        _passwords[CredentialKeyBuilder.BuildTargetName(mailboxId)] = password;
    }

    public bool TryGetPassword(string mailboxId, out string? password)
    {
        return _passwords.TryGetValue(CredentialKeyBuilder.BuildTargetName(mailboxId), out password);
    }

    public bool HasPassword(string mailboxId)
    {
        return _passwords.ContainsKey(CredentialKeyBuilder.BuildTargetName(mailboxId));
    }

    public void DeletePassword(string mailboxId)
    {
        _passwords.TryRemove(CredentialKeyBuilder.BuildTargetName(mailboxId), out _);
    }
}

internal sealed class InMemoryAutoStartService : IAutoStartService
{
    private readonly string _executablePath;
    private string? _registryValue;

    public InMemoryAutoStartService(
        string executablePath = @"C:\Users\Test\AppData\Local\Programs\MailChecker\MailChecker.exe",
        string? initialRegistryValue = null)
    {
        _executablePath = executablePath;
        _registryValue = initialRegistryValue;
    }

    public string? RegistryValue => _registryValue;
    public int ReadCount { get; private set; }
    public int WriteCount { get; private set; }

    public bool IsEnabled()
    {
        ReadCount++;
        return !string.IsNullOrWhiteSpace(_registryValue);
    }

    public void SetEnabled(bool enabled)
    {
        WriteCount++;
        _registryValue = enabled ? AutoStartCommand.Build(_executablePath) : null;
    }

    public AutoStartSyncResult SyncIfEnabled()
    {
        ReadCount++;
        var plan = AutoStartCommand.Evaluate(_registryValue, _executablePath);
        if (!plan.IsEnabled)
        {
            return new AutoStartSyncResult(IsEnabled: false, Updated: false);
        }

        if (plan.ShouldUpdate)
        {
            WriteCount++;
            _registryValue = plan.TargetCommand;
            return new AutoStartSyncResult(IsEnabled: true, Updated: true);
        }

        return new AutoStartSyncResult(IsEnabled: true, Updated: false);
    }
}

internal sealed class CapturingTestLogger : IAppLogger
{
    private readonly SecretRedactor _redactor = new();
    private readonly ConcurrentQueue<string> _entries = new();

    public IReadOnlyList<string> Entries => _entries.ToArray();

    public void RegisterSecret(string? secret) => _redactor.RegisterSecret(secret);

    public void Info(string message) => _entries.Enqueue("[INFO] " + _redactor.Redact(message));

    public void Warn(string message) => _entries.Enqueue("[WARN] " + _redactor.Redact(message));

    public void Error(string message, Exception? exception = null)
    {
        var text = "[ERROR] " + _redactor.Redact(message);
        if (exception is not null)
        {
            text += " | " + _redactor.Redact(exception.Message);
        }

        _entries.Enqueue(text);
    }
}

internal sealed class SyntheticMailboxBehavior
{
    private readonly object _sync = new();
    private readonly Queue<int> _unreadSequence = new();
    private readonly Queue<ImapCheckException> _connectFailures = new();
    private readonly Queue<Exception> _getUnreadFailures = new();
    private readonly List<(int TargetCount, TaskCompletionSource<bool> Tcs)> _idleWaiters = new();

    private TaskCompletionSource<IdleWakeReason>? _activeIdleWaiter;
    private ImapCheckException? _pendingIdleDrop;
    private int _currentUnread;
    private int _connectAttempts;
    private int _getUnreadCalls;
    private int _idleCalls;
    private int _disconnectCalls;

    public bool SupportsIdle { get; set; } = true;
    public ImapCheckException? PermanentConnectError { get; set; }
    public Exception? PermanentIdleError { get; set; }
    public Func<CancellationToken, Task>? OnBeforeGetUnreadAsync { get; set; }
    public string? ExpectedPassword { get; set; }

    public int ConnectAttempts => Volatile.Read(ref _connectAttempts);
    public int GetUnreadCalls => Volatile.Read(ref _getUnreadCalls);
    public int IdleCalls => Volatile.Read(ref _idleCalls);
    public int DisconnectCalls => Volatile.Read(ref _disconnectCalls);

    public SyntheticMailboxBehavior(int initialUnread = 0)
    {
        _currentUnread = initialUnread;
    }

    public void EnqueueUnread(params int[] counts)
    {
        lock (_sync)
        {
            foreach (var c in counts)
            {
                _unreadSequence.Enqueue(c);
            }
        }
    }

    public void SetCurrentUnread(int count)
    {
        lock (_sync)
        {
            _currentUnread = count;
        }
    }

    public void EnqueueConnectFailure(ImapCheckException ex)
    {
        lock (_sync)
        {
            _connectFailures.Enqueue(ex);
        }
    }

    public void EnqueueGetUnreadFailure(Exception ex)
    {
        lock (_sync)
        {
            _getUnreadFailures.Enqueue(ex);
        }
    }

    public void TriggerServerPush(int nextUnreadCount)
    {
        TaskCompletionSource<IdleWakeReason>? waiter;
        lock (_sync)
        {
            _currentUnread = nextUnreadCount;
            waiter = _activeIdleWaiter;
            _activeIdleWaiter = null;
        }

        waiter?.TrySetResult(IdleWakeReason.ServerEvent);
    }

    public void TriggerIdleDrop()
    {
        TaskCompletionSource<IdleWakeReason>? waiter;
        lock (_sync)
        {
            waiter = _activeIdleWaiter;
            _activeIdleWaiter = null;
            if (waiter is null)
            {
                _pendingIdleDrop = new ImapCheckException(ImapErrorCode.IdleInterrupted, isAuthError: false);
            }
        }

        waiter?.TrySetException(new ImapCheckException(ImapErrorCode.IdleInterrupted, isAuthError: false));
    }

    internal void OnConnect(string password)
    {
        Interlocked.Increment(ref _connectAttempts);

        if (PermanentConnectError is not null)
        {
            throw PermanentConnectError;
        }

        if (ExpectedPassword is not null && !string.Equals(password, ExpectedPassword, StringComparison.Ordinal))
        {
            throw new ImapCheckException("Неверный пароль приложения.", isAuthError: true);
        }

        ImapCheckException? queued = null;
        lock (_sync)
        {
            if (_connectFailures.Count > 0)
            {
                queued = _connectFailures.Dequeue();
            }
        }

        if (queued is not null)
        {
            throw queued;
        }
    }

    internal async Task<int> NextUnreadCountAsync(CancellationToken ct)
    {
        if (OnBeforeGetUnreadAsync is not null)
        {
            await OnBeforeGetUnreadAsync(ct).ConfigureAwait(false);
        }

        Interlocked.Increment(ref _getUnreadCalls);
        lock (_sync)
        {
            if (_getUnreadFailures.Count > 0)
            {
                throw _getUnreadFailures.Dequeue();
            }

            if (_unreadSequence.Count > 0)
            {
                _currentUnread = _unreadSequence.Dequeue();
            }

            return _currentUnread;
        }
    }

    public Task WaitForIdleEnteredAsync(int expectedIdleCount = 1, int timeoutMs = 4000)
    {
        TaskCompletionSource<bool> tcs;
        lock (_sync)
        {
            if (_idleCalls >= expectedIdleCount && _activeIdleWaiter is not null)
            {
                return Task.CompletedTask;
            }

            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _idleWaiters.Add((expectedIdleCount, tcs));
        }

        return tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
    }

    internal async Task<IdleWakeReason> WaitInIdleAsync(
        TimeSpan maxDuration,
        CancellationToken wakeToken,
        CancellationToken ct)
    {
        TaskCompletionSource<IdleWakeReason> tcs;
        List<TaskCompletionSource<bool>> toSignal = new();
        lock (_sync)
        {
            var currentCount = Interlocked.Increment(ref _idleCalls);
            if (PermanentIdleError is not null)
            {
                throw PermanentIdleError;
            }

            if (_pendingIdleDrop is not null)
            {
                var ex = _pendingIdleDrop;
                _pendingIdleDrop = null;
                throw ex;
            }

            tcs = new TaskCompletionSource<IdleWakeReason>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeIdleWaiter = tcs;

            for (var i = _idleWaiters.Count - 1; i >= 0; i--)
            {
                if (currentCount >= _idleWaiters[i].TargetCount)
                {
                    toSignal.Add(_idleWaiters[i].Tcs);
                    _idleWaiters.RemoveAt(i);
                }
            }
        }

        foreach (var signal in toSignal)
        {
            signal.TrySetResult(true);
        }

        using var wakeReg = wakeToken.Register(() => tcs.TrySetResult(IdleWakeReason.ManualRefresh));
        using var cancelReg = ct.Register(() => tcs.TrySetCanceled(ct));
        using var timeoutCts = new CancellationTokenSource(maxDuration);
        using var timeoutReg = timeoutCts.Token.Register(() => tcs.TrySetResult(IdleWakeReason.PeriodicTimeout));

        try
        {
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activeIdleWaiter, tcs))
                {
                    _activeIdleWaiter = null;
                }
            }
        }
    }

    internal void OnDisconnect() => Interlocked.Increment(ref _disconnectCalls);
}

internal sealed class SyntheticImapClientFactory : IImapClientFactory
{
    private readonly ConcurrentDictionary<string, SyntheticMailboxBehavior> _behaviors = new(StringComparer.OrdinalIgnoreCase);

    public SyntheticMailboxBehavior Register(string mailboxId, SyntheticMailboxBehavior behavior)
    {
        _behaviors[mailboxId] = behavior;
        return behavior;
    }

    public IImapMailboxClient Create() => new SyntheticImapMailboxClient(_behaviors);

    private sealed class SyntheticImapMailboxClient : IImapMailboxClient
    {
        private readonly ConcurrentDictionary<string, SyntheticMailboxBehavior> _behaviors;
        private SyntheticMailboxBehavior? _activeBehavior;

        public SyntheticImapMailboxClient(ConcurrentDictionary<string, SyntheticMailboxBehavior> behaviors)
        {
            _behaviors = behaviors;
        }

        public bool IsConnected { get; private set; }

        public bool SupportsIdle => IsConnected && (_activeBehavior?.SupportsIdle ?? false);

        public Task ConnectAndAuthenticateAsync(MailboxConfig config, string password, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!_behaviors.TryGetValue(config.Id, out var behavior))
            {
                throw new ImapCheckException($"Не зарегистрировано синтетическое поведение для {config.Id}.");
            }

            behavior.OnConnect(password);
            _activeBehavior = behavior;
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task<int> GetUnreadCountAsync(string folderName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsConnected || _activeBehavior is null)
            {
                throw new ImapCheckException("Клиент не подключён.");
            }

            return _activeBehavior.NextUnreadCountAsync(cancellationToken);
        }

        public async Task<IdleWakeReason> IdleUntilChangedAsync(
            string folderName,
            TimeSpan maxIdleDuration,
            CancellationToken wakeToken,
            CancellationToken cancellationToken)
        {
            if (!IsConnected || _activeBehavior is null)
            {
                throw new ImapCheckException("Клиент не подключён.");
            }

            try
            {
                return await _activeBehavior.WaitInIdleAsync(maxIdleDuration, wakeToken, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ImapCheckException)
            {
                IsConnected = false;
                throw;
            }
        }

        public Task DisconnectAsync(CancellationToken cancellationToken)
        {
            if (IsConnected)
            {
                IsConnected = false;
                _activeBehavior?.OnDisconnect();
            }

            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsConnected = false;
            return ValueTask.CompletedTask;
        }
    }
}
