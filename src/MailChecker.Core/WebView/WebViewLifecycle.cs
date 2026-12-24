namespace MailChecker.Core.WebView;

/// <summary>
/// Non-secret UI activity flags reported by the embedded settings frontend.
/// Never carries passwords, draft field values, or account identifiers.
/// </summary>
public readonly record struct WebViewUiRetentionState(
    bool HasUnsavedDraft,
    bool HasPasswordInput,
    bool HasOpenDialog,
    bool HasActiveOperation)
{
    public static WebViewUiRetentionState Idle => default;

    public bool ShouldRetain =>
        HasUnsavedDraft || HasPasswordInput || HasOpenDialog || HasActiveOperation;
}

/// <summary>
/// Shared, thread-safe delayed WebView release coordinator used by Windows, Linux, and macOS hosts.
/// Releases the native WebView only after the settings window stays hidden to the tray for
/// <see cref="DefaultReleaseDelay"/> with no unsaved drafts, password input, open dialogs,
/// active operations, or queued tray commands.
/// </summary>
public sealed class WebViewIdleReleaseController : IDisposable
{
    public static readonly TimeSpan DefaultReleaseDelay = TimeSpan.FromSeconds(20);

    private readonly object _sync = new();
    private readonly Func<bool> _isRetentionActive;
    private readonly Action<long> _onReleaseRequested;
    private readonly Func<TimeSpan, Action, IDisposable> _scheduleTimer;
    private readonly TimeSpan _releaseDelay;

    private bool _windowVisible;
    private bool _trayAvailable;
    private bool _webViewAttached;
    private long _generation;
    private long? _pendingReleaseToken;
    private IDisposable? _activeTimer;
    private bool _disposed;

    public WebViewIdleReleaseController(
        Func<bool> isRetentionActive,
        Action<long> onReleaseRequested,
        bool trayAvailable = true,
        TimeSpan? releaseDelay = null,
        Func<TimeSpan, Action, IDisposable>? scheduleTimer = null)
    {
        _isRetentionActive = isRetentionActive ?? throw new ArgumentNullException(nameof(isRetentionActive));
        _onReleaseRequested = onReleaseRequested ?? throw new ArgumentNullException(nameof(onReleaseRequested));
        _trayAvailable = trayAvailable;

        var effectiveDelay = releaseDelay ?? DefaultReleaseDelay;
        if (effectiveDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(releaseDelay), "Release delay cannot be negative.");
        }

        _releaseDelay = effectiveDelay;
        _scheduleTimer = scheduleTimer ?? ScheduleSystemTimer;
    }

    public bool IsWindowVisible
    {
        get
        {
            lock (_sync)
            {
                return _windowVisible;
            }
        }
    }

    public bool IsTrayAvailable
    {
        get
        {
            lock (_sync)
            {
                return _trayAvailable;
            }
        }
    }

    public bool IsWebViewAttached
    {
        get
        {
            lock (_sync)
            {
                return _webViewAttached;
            }
        }
    }

    public bool HasPendingRelease
    {
        get
        {
            lock (_sync)
            {
                return _activeTimer is not null || _pendingReleaseToken.HasValue;
            }
        }
    }

    public void OnWindowShown()
    {
        IDisposable? timerToDispose;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _windowVisible = true;
            timerToDispose = CancelScheduledUnsafe();
        }

        timerToDispose?.Dispose();
    }

    public void OnWindowHiddenToTray()
    {
        UpdateAndReevaluate(static state => state._windowVisible = false);
    }

    public void OnWebViewAttached()
    {
        UpdateAndReevaluate(static state => state._webViewAttached = true);
    }

    public void OnWebViewDetached()
    {
        IDisposable? timerToDispose;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _webViewAttached = false;
            timerToDispose = CancelScheduledUnsafe();
        }

        timerToDispose?.Dispose();
    }

    public void SetTrayAvailable(bool trayAvailable)
    {
        UpdateAndReevaluate(state => state._trayAvailable = trayAvailable);
    }

    public void NotifyRetentionStateChanged()
    {
        UpdateAndReevaluate(static _ => { });
    }

    /// <summary>
    /// Called on the host UI thread right before detaching the WebView.
    /// Returns true only if the release token is still current and all release conditions still hold,
    /// atomically marking the WebView as detached so duplicate or stale callbacks become no-ops.
    /// </summary>
    public bool TryConsumeRelease(long releaseToken)
    {
        lock (_sync)
        {
            if (_disposed ||
                _pendingReleaseToken != releaseToken ||
                _generation != releaseToken ||
                !CanReleaseUnsafe())
            {
                if (_pendingReleaseToken == releaseToken)
                {
                    _pendingReleaseToken = null;
                }

                return false;
            }

            _pendingReleaseToken = null;
            _webViewAttached = false;
            _generation++;
            return true;
        }
    }

    public void Dispose()
    {
        IDisposable? timerToDispose;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            timerToDispose = CancelScheduledUnsafe();
        }

        timerToDispose?.Dispose();
    }

    private void UpdateAndReevaluate(Action<WebViewIdleReleaseController> mutate)
    {
        IDisposable? timerToDispose = null;
        long? generationToSchedule = null;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            mutate(this);

            if (!CanReleaseUnsafe())
            {
                timerToDispose = CancelScheduledUnsafe();
            }
            else if (_activeTimer is null && !_pendingReleaseToken.HasValue)
            {
                _generation++;
                generationToSchedule = _generation;
            }
        }

        timerToDispose?.Dispose();

        if (generationToSchedule.HasValue)
        {
            ArmTimer(generationToSchedule.Value);
        }
    }

    private void ArmTimer(long scheduledGeneration)
    {
        IDisposable timer;
        try
        {
            timer = _scheduleTimer(_releaseDelay, () => OnTimerElapsed(scheduledGeneration));
        }
        catch
        {
            return;
        }

        var keep = false;
        lock (_sync)
        {
            if (!_disposed &&
                _generation == scheduledGeneration &&
                _activeTimer is null &&
                !_pendingReleaseToken.HasValue)
            {
                _activeTimer = timer;
                keep = true;
            }
        }

        if (!keep)
        {
            timer.Dispose();
        }
    }

    private void OnTimerElapsed(long expectedGeneration)
    {
        IDisposable? timerToDispose;
        long? releaseToken = null;

        lock (_sync)
        {
            if (_disposed || _generation != expectedGeneration)
            {
                return;
            }

            timerToDispose = _activeTimer;
            _activeTimer = null;

            if (!CanReleaseUnsafe())
            {
                _generation++;
                _pendingReleaseToken = null;
            }
            else
            {
                _generation++;
                releaseToken = _generation;
                _pendingReleaseToken = releaseToken;
            }
        }

        timerToDispose?.Dispose();

        if (releaseToken.HasValue)
        {
            _onReleaseRequested(releaseToken.Value);
        }
    }

    private bool CanReleaseUnsafe() =>
        !_disposed &&
        !_windowVisible &&
        _trayAvailable &&
        _webViewAttached &&
        !_isRetentionActive();

    private IDisposable? CancelScheduledUnsafe()
    {
        var previous = _activeTimer;
        _activeTimer = null;
        if (previous is not null || _pendingReleaseToken.HasValue)
        {
            _pendingReleaseToken = null;
            _generation++;
        }

        return previous;
    }

    private static Timer ScheduleSystemTimer(TimeSpan delay, Action callback)
    {
        var invoked = 0;
        return new Timer(
            _ =>
            {
                if (Interlocked.Exchange(ref invoked, 1) == 0)
                {
                    callback();
                }
            },
            state: null,
            dueTime: delay,
            period: Timeout.InfiniteTimeSpan);
    }
}
