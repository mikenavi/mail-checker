using System.Diagnostics;

namespace MailChecker.Core.Services;

/// <summary>
/// Коды возврата процесса MailChecker.exe, включая режим --exit.
/// </summary>
public static class AppExitCodes
{
    /// <summary>
    /// Штатное завершение приложения, либо работающий экземпляр успешно завершён по --exit,
    /// либо работающий экземпляр не найден (приложение уже остановлено).
    /// </summary>
    public const int Success = 0;

    /// <summary>
    /// Сигнал --exit отправлен работающему экземпляру, но процесс не завершился за отведённое время.
    /// </summary>
    public const int ExitTimedOut = 1;

    /// <summary>
    /// Обнаружен работающий экземпляр (мьютекс занят), но событие завершения недоступно
    /// (например, запущена более старая версия без поддержки --exit).
    /// </summary>
    public const int ExitSignalUnavailable = 2;
}

/// <summary>
/// Разобранные параметры запуска MailChecker.exe.
/// </summary>
public readonly record struct AppLaunchOptions(bool StartMinimized, bool RequestExit);

/// <summary>
/// Разбор аргументов командной строки MailChecker.exe.
/// </summary>
public static class AppCommandLine
{
    public static AppLaunchOptions Parse(string[]? args)
    {
        if (args is null || args.Length == 0)
        {
            return default;
        }

        var startMinimized = false;
        var requestExit = false;

        foreach (var arg in args)
        {
            if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "/minimized", StringComparison.OrdinalIgnoreCase))
            {
                startMinimized = true;
            }
            else if (string.Equals(arg, "--exit", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, "/exit", StringComparison.OrdinalIgnoreCase))
            {
                requestExit = true;
            }
        }

        return new AppLaunchOptions(startMinimized, requestExit);
    }
}

/// <summary>
/// Координация штатного завершения работающего экземпляра через существующие мьютекс и событие.
/// </summary>
public static class SingleInstanceExitClient
{
    public static readonly TimeSpan DefaultSignalLookupTimeout = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan DefaultSignalPollInterval = TimeSpan.FromMilliseconds(50);
    public static readonly TimeSpan DefaultExitWaitTimeout = TimeSpan.FromSeconds(10);

    public static int RequestExit(
        Func<TimeSpan, bool> tryAcquirePrimaryLock,
        Func<bool> trySignalExit,
        TimeSpan? signalLookupTimeout = null,
        TimeSpan? signalPollInterval = null,
        TimeSpan? exitWaitTimeout = null,
        Func<TimeSpan>? getElapsed = null)
    {
        ArgumentNullException.ThrowIfNull(tryAcquirePrimaryLock);
        ArgumentNullException.ThrowIfNull(trySignalExit);

        var lookupTimeout = ClampNonNegative(signalLookupTimeout ?? DefaultSignalLookupTimeout);
        var pollInterval = ClampNonNegative(signalPollInterval ?? DefaultSignalPollInterval);
        if (pollInterval == TimeSpan.Zero)
        {
            pollInterval = TimeSpan.FromMilliseconds(10);
        }

        var waitTimeout = ClampNonNegative(exitWaitTimeout ?? DefaultExitWaitTimeout);

        // Если основной экземпляр уже освободил мьютекс, ничего сигнализировать не нужно.
        if (tryAcquirePrimaryLock(TimeSpan.Zero))
        {
            return AppExitCodes.Success;
        }

        var stopwatch = getElapsed is null ? Stopwatch.StartNew() : null;
        Func<TimeSpan> elapsedProvider = getElapsed ?? (() => stopwatch!.Elapsed);

        var signaled = false;
        while (true)
        {
            if (trySignalExit())
            {
                signaled = true;
                break;
            }

            var elapsed = elapsedProvider();
            if (elapsed >= lookupTimeout)
            {
                break;
            }

            var remaining = lookupTimeout - elapsed;
            var step = remaining < pollInterval ? remaining : pollInterval;
            if (tryAcquirePrimaryLock(step))
            {
                return AppExitCodes.Success;
            }
        }

        if (!signaled)
        {
            // Последняя проверка на случай, если процесс завершился ровно в конце ожидания события.
            return tryAcquirePrimaryLock(TimeSpan.Zero)
                ? AppExitCodes.Success
                : AppExitCodes.ExitSignalUnavailable;
        }

        return tryAcquirePrimaryLock(waitTimeout)
            ? AppExitCodes.Success
            : AppExitCodes.ExitTimedOut;
    }

    private static TimeSpan ClampNonNegative(TimeSpan value) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value;
}
