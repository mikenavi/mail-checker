using System.Globalization;
using MailChecker.Core.Localization;

namespace MailChecker.Core.Services;

public enum NotificationPausePreset
{
    Resume = 0,
    OneHour = 1,
    UntilMorning = 2
}

/// <summary>
/// Pure helper for temporary notification pause scheduling (1 hour or until next 08:00 local time)
/// and concise localized display of the expiration time.
/// </summary>
public static class NotificationPauseSchedule
{
    public const int MorningResumeHour = 8;

    public static bool IsActive(DateTimeOffset? pausedUntilUtc, DateTimeOffset nowUtc) =>
        pausedUntilUtc.HasValue && pausedUntilUtc.Value.ToUniversalTime() > nowUtc.ToUniversalTime();

    public static DateTimeOffset? NormalizeActive(DateTimeOffset? pausedUntilUtc, DateTimeOffset nowUtc) =>
        IsActive(pausedUntilUtc, nowUtc) ? pausedUntilUtc!.Value.ToUniversalTime() : null;

    public static DateTimeOffset? CalculatePauseUntilUtc(
        NotificationPausePreset preset,
        DateTimeOffset nowUtc,
        TimeZoneInfo? localTimeZone = null)
    {
        var utc = nowUtc.ToUniversalTime();
        return preset switch
        {
            NotificationPausePreset.Resume => null,
            NotificationPausePreset.OneHour => utc.AddHours(1),
            NotificationPausePreset.UntilMorning => CalculateUntilNextMorningUtc(utc, localTimeZone),
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unsupported notification pause preset.")
        };
    }

    public static DateTimeOffset CalculateUntilNextMorningUtc(
        DateTimeOffset nowUtc,
        TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var localNow = TimeZoneInfo.ConvertTime(nowUtc.ToUniversalTime(), tz);
        var targetDate = localNow.TimeOfDay < TimeSpan.FromHours(MorningResumeHour)
            ? localNow.Date
            : localNow.Date.AddDays(1);

        var targetLocal = DateTime.SpecifyKind(targetDate.AddHours(MorningResumeHour), DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(targetLocal))
        {
            // Rare DST spring-forward gap at 08:00 local time: advance out of the gap.
            targetLocal = targetLocal.AddHours(1);
        }

        var offset = tz.GetUtcOffset(targetLocal);
        return new DateTimeOffset(targetLocal, offset).ToUniversalTime();
    }

    public static string FormatUntil(
        DateTimeOffset pausedUntilUtc,
        DateTimeOffset nowUtc,
        string? language = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var localNow = TimeZoneInfo.ConvertTime(nowUtc.ToUniversalTime(), tz);
        var localUntil = TimeZoneInfo.ConvertTime(pausedUntilUtc.ToUniversalTime(), tz);
        var timePart = localUntil.ToString("HH:mm", CultureInfo.InvariantCulture);

        if (localUntil.Date == localNow.Date)
        {
            return timePart;
        }

        if (localUntil.Date == localNow.Date.AddDays(1))
        {
            return AppStrings.PauseTomorrowTime(timePart, language);
        }

        var culture = AppStrings.IsRussian(language)
            ? CultureInfo.GetCultureInfo("ru-RU")
            : CultureInfo.InvariantCulture;
        return $"{localUntil.ToString("dd.MM", culture)} {timePart}";
    }
}

/// <summary>
/// Lightweight cancellable timer that invokes a callback once a temporary notification pause expires.
/// Safe to reschedule repeatedly and dispose from any thread.
/// </summary>
public sealed class NotificationPauseExpiryScheduler : IDisposable
{
    private static readonly TimeSpan MaxDelayChunk = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ExpiryBuffer = TimeSpan.FromMilliseconds(250);

    private readonly object _sync = new();
    private readonly Func<DateTimeOffset> _clock;
    private CancellationTokenSource? _activeCts;
    private bool _disposed;

    public NotificationPauseExpiryScheduler(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public void Schedule(DateTimeOffset? pausedUntilUtc, Action onExpired)
    {
        ArgumentNullException.ThrowIfNull(onExpired);

        CancellationTokenSource? previous;
        CancellationTokenSource? next = null;

        lock (_sync)
        {
            previous = _activeCts;
            _activeCts = null;

            if (_disposed || !pausedUntilUtc.HasValue)
            {
                // Cancelled or disposed; nothing new to schedule.
            }
            else
            {
                next = new CancellationTokenSource();
                _activeCts = next;
            }
        }

        CancelAndDispose(previous);

        if (next is null)
        {
            return;
        }

        var targetUtc = pausedUntilUtc.Value.ToUniversalTime();
        var token = next.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var remaining = targetUtc - _clock().ToUniversalTime();
                    if (remaining <= TimeSpan.Zero)
                    {
                        break;
                    }

                    var chunk = remaining > MaxDelayChunk
                        ? MaxDelayChunk
                        : remaining + ExpiryBuffer;
                    await Task.Delay(chunk, token).ConfigureAwait(false);
                }

                if (!token.IsCancellationRequested)
                {
                    onExpired();
                }
            }
            catch (OperationCanceledException)
            {
                // Rescheduled or disposed.
            }
            catch
            {
                // Never crash background scheduler thread.
            }
        }, CancellationToken.None);
    }

    public void Cancel()
    {
        CancellationTokenSource? previous;
        lock (_sync)
        {
            previous = _activeCts;
            _activeCts = null;
        }

        CancelAndDispose(previous);
    }

    public void Dispose()
    {
        CancellationTokenSource? previous;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            previous = _activeCts;
            _activeCts = null;
        }

        CancelAndDispose(previous);
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }
        finally
        {
            cts.Dispose();
        }
    }
}
