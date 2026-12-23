namespace MailChecker.Core.Services;

/// <summary>
/// Экспоненциальная задержка переподключения при сетевых сбоях и отдельная длинная пауза при ошибке авторизации.
/// </summary>
public sealed class ReconnectBackoffPolicy
{
    public TimeSpan InitialDelay { get; }
    public TimeSpan MaxDelay { get; }
    public TimeSpan AuthErrorDelay { get; }

    public ReconnectBackoffPolicy(
        TimeSpan? initialDelay = null,
        TimeSpan? maxDelay = null,
        TimeSpan? authErrorDelay = null)
    {
        InitialDelay = initialDelay ?? TimeSpan.FromSeconds(5);
        MaxDelay = maxDelay ?? TimeSpan.FromMinutes(5);
        AuthErrorDelay = authErrorDelay ?? TimeSpan.FromMinutes(5);
    }

    public TimeSpan GetDelay(int consecutiveFailures, bool isAuthError)
    {
        if (isAuthError)
        {
            return AuthErrorDelay;
        }

        var attempt = Math.Max(1, consecutiveFailures);
        var exponent = Math.Min(attempt - 1, 10);
        var multiplier = 1 << exponent;
        var scaledTicks = InitialDelay.Ticks * multiplier;

        if (scaledTicks <= 0 || scaledTicks > MaxDelay.Ticks)
        {
            return MaxDelay;
        }

        return TimeSpan.FromTicks(scaledTicks);
    }
}
