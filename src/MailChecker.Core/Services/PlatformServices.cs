namespace MailChecker.Core.Services;

/// <summary>
/// План синхронизации записи автозапуска HKCU\...\Run\MailChecker.
/// </summary>
public readonly record struct AutoStartSyncPlan(
    bool IsEnabled,
    bool ShouldUpdate,
    string? TargetCommand);

/// <summary>
/// Результат синхронизации автозапуска при старте основного экземпляра.
/// </summary>
public readonly record struct AutoStartSyncResult(
    bool IsEnabled,
    bool Updated);

/// <summary>
/// Формирование и проверка команды автозапуска Windows с аргументом --minimized.
/// </summary>
public static class AutoStartCommand
{
    public const string MinimizedArgument = "--minimized";

    public static string Build(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));
        }

        var normalizedPath = executablePath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));
        }

        return $"\"{normalizedPath}\" {MinimizedArgument}";
    }

    /// <summary>
    /// Оценивает текущее значение в HKCU Run.
    /// Если запись отсутствует или пуста, автозапуск считается выключенным и не включается.
    /// Если запись уже включена, но указывает на другой путь или формат, она подлежит обновлению на актуальный EXE с --minimized.
    /// </summary>
    public static AutoStartSyncPlan Evaluate(string? currentRegistryValue, string currentExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(currentRegistryValue))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        var expectedCommand = Build(currentExecutablePath);
        var matches = string.Equals(
            currentRegistryValue.Trim(),
            expectedCommand,
            StringComparison.OrdinalIgnoreCase);

        return new AutoStartSyncPlan(
            IsEnabled: true,
            ShouldUpdate: !matches,
            TargetCommand: expectedCommand);
    }
}

/// <summary>
/// Гарантирует, что синхронизацию автозапуска выполняет только основной экземпляр приложения,
/// исключая перехват записи вторым экземпляром.
/// </summary>
public static class AutoStartSynchronizer
{
    public static AutoStartSyncResult SyncOnStartup(IAutoStartService autoStartService, bool isPrimaryInstance)
    {
        ArgumentNullException.ThrowIfNull(autoStartService);

        if (!isPrimaryInstance)
        {
            return new AutoStartSyncResult(IsEnabled: false, Updated: false);
        }

        return autoStartService.SyncIfEnabled();
    }
}

/// <summary>
/// Абстракция настройки автозапуска с Windows.
/// </summary>
public interface IAutoStartService
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
    AutoStartSyncResult SyncIfEnabled();
}

/// <summary>
/// Абстракция открытия веб-почты в браузере по умолчанию.
/// </summary>
public interface IWebLauncher
{
    bool TryOpen(string? url, out string? errorMessage);
}

/// <summary>
/// Абстракция звукового оповещения.
/// </summary>
public interface ISoundNotifier
{
    void PlayNewMailSound(string? customSoundPath = null);
}

/// <summary>
/// Результат явной отправки тестового системного уведомления со звуком.
/// </summary>
public sealed record TestNotificationResult(bool Success, string? ErrorMessage = null);
