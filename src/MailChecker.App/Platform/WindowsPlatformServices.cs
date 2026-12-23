using System.Diagnostics;
using System.Media;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using Microsoft.Win32;

namespace MailChecker.App.Platform;

/// <summary>
/// Управляет автозапуском текущего пользователя через HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public sealed class WindowsRegistryAutoStartService : IAutoStartService
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "MailChecker";

    private readonly string _executablePath;

    public WindowsRegistryAutoStartService(string? executablePath = null)
    {
        _executablePath = NormalizeExecutablePath(
            executablePath ?? Environment.ProcessPath ?? Application.ExecutablePath);
    }

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        var currentValue = key?.GetValue(ValueName) as string;
        return !string.IsNullOrWhiteSpace(currentValue);
    }

    public AutoStartSyncResult SyncIfEnabled()
    {
        string? currentValue;
        using (var readKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false))
        {
            currentValue = readKey?.GetValue(ValueName) as string;
        }

        if (string.IsNullOrWhiteSpace(_executablePath))
        {
            return new AutoStartSyncResult(
                IsEnabled: !string.IsNullOrWhiteSpace(currentValue),
                Updated: false);
        }

        var plan = AutoStartCommand.Evaluate(currentValue, _executablePath);
        if (!plan.IsEnabled)
        {
            return new AutoStartSyncResult(IsEnabled: false, Updated: false);
        }

        if (plan.ShouldUpdate && !string.IsNullOrWhiteSpace(plan.TargetCommand))
        {
            using var writeKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

            if (writeKey is null)
            {
                throw new InvalidOperationException(AppStrings.RegistryAutoStartOpenFailed());
            }

            writeKey.SetValue(ValueName, plan.TargetCommand, RegistryValueKind.String);
            return new AutoStartSyncResult(IsEnabled: true, Updated: true);
        }

        return new AutoStartSyncResult(IsEnabled: true, Updated: false);
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

        if (key is null)
        {
            throw new InvalidOperationException(AppStrings.RegistryAutoStartOpenFailed());
        }

        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(_executablePath))
            {
                throw new InvalidOperationException(AppStrings.ExecutablePathNotFound());
            }

            key.SetValue(ValueName, AutoStartCommand.Build(_executablePath), RegistryValueKind.String);
        }
        else
        {
            if (key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
    }

    private static string NormalizeExecutablePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var trimmed = rawPath.Trim().Trim('"');
        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch
        {
            return trimmed;
        }
    }
}

/// <summary>
/// Открывает проверенные http/https ссылки веб-почты в браузере по умолчанию.
/// </summary>
public sealed class WindowsWebLauncher : IWebLauncher
{
    public bool TryOpen(string? url, out string? errorMessage)
    {
        if (!WebUrlValidator.TryValidate(url, out var uri, out errorMessage) || uri is null)
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });

            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = AppStrings.BrowserOpenFailed(ex.Message);
            return false;
        }
    }
}

/// <summary>
/// Воспроизводит системный или пользовательский WAV-звук при поступлении новых писем.
/// </summary>
public sealed class WindowsSoundNotifier : ISoundNotifier
{
    private int _customPlaybackInFlight;

    public void PlayNewMailSound(string? customSoundPath = null)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(customSoundPath) && File.Exists(customSoundPath))
            {
                if (Interlocked.CompareExchange(ref _customPlaybackInFlight, 1, 0) != 0)
                {
                    return;
                }

                var path = customSoundPath;
                _ = Task.Run(() =>
                {
                    try
                    {
                        using var player = new SoundPlayer(path);
                        player.Load();
                        player.PlaySync();
                    }
                    catch
                    {
                        try
                        {
                            SystemSounds.Asterisk.Play();
                        }
                        catch
                        {
                            // Ошибка аудиоподсистемы не должна прерывать уведомления.
                        }
                    }
                    finally
                    {
                        Volatile.Write(ref _customPlaybackInFlight, 0);
                    }
                });
                return;
            }

            SystemSounds.Asterisk.Play();
        }
        catch
        {
            // Ошибка аудиоподсистемы не должна прерывать уведомления.
        }
    }
}
