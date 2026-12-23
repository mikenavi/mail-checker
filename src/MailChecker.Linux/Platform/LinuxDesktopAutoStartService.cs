using System.Text;
using MailChecker.Core.Localization;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;

namespace MailChecker.Linux.Platform;

/// <summary>
/// Manages per-user Linux autostart via Freedesktop XDG desktop entry
/// ($XDG_CONFIG_HOME/autostart/mailchecker.desktop).
/// </summary>
public sealed class LinuxDesktopAutoStartService : IAutoStartService
{
    private readonly string _executablePath;
    private readonly string _desktopFilePath;

    public string DesktopFilePath => _desktopFilePath;

    public LinuxDesktopAutoStartService(string? executablePath = null, string? desktopFilePath = null)
    {
        _executablePath = NormalizeExecutablePath(executablePath ?? Environment.ProcessPath);
        _desktopFilePath = string.IsNullOrWhiteSpace(desktopFilePath)
            ? XdgPaths.GetAutostartDesktopFilePath()
            : desktopFilePath.Trim();
    }

    public bool IsEnabled()
    {
        var content = TryReadExistingContent();
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_executablePath))
        {
            // Check whether entry is active without needing target exec comparison.
            return LinuxAutoStartEntry.Evaluate(content, "/usr/bin/mailchecker").IsEnabled;
        }

        return LinuxAutoStartEntry.Evaluate(content, _executablePath).IsEnabled;
    }

    public AutoStartSyncResult SyncIfEnabled()
    {
        var content = TryReadExistingContent();
        if (string.IsNullOrWhiteSpace(content))
        {
            return new AutoStartSyncResult(IsEnabled: false, Updated: false);
        }

        if (string.IsNullOrWhiteSpace(_executablePath))
        {
            var active = LinuxAutoStartEntry.Evaluate(content, "/usr/bin/mailchecker").IsEnabled;
            return new AutoStartSyncResult(IsEnabled: active, Updated: false);
        }

        var plan = LinuxAutoStartEntry.Evaluate(content, _executablePath);
        if (!plan.IsEnabled)
        {
            return new AutoStartSyncResult(IsEnabled: false, Updated: false);
        }

        if (plan.ShouldUpdate && !string.IsNullOrWhiteSpace(plan.TargetCommand))
        {
            var updatedContent = LinuxAutoStartEntry.UpdateExecLine(content, plan.TargetCommand);
            WriteAtomically(_desktopFilePath, updatedContent);
            return new AutoStartSyncResult(IsEnabled: true, Updated: true);
        }

        return new AutoStartSyncResult(IsEnabled: true, Updated: false);
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(_executablePath))
                {
                    throw new InvalidOperationException(AppStrings.ExecutablePathNotFound());
                }

                var content = LinuxAutoStartEntry.BuildDesktopFileContent(_executablePath);
                WriteAtomically(_desktopFilePath, content);
            }
            else if (File.Exists(_desktopFilePath))
            {
                File.Delete(_desktopFilePath);
            }
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(AppStrings.LinuxAutoStartFailed(ex.Message), ex);
        }
    }

    private string? TryReadExistingContent()
    {
        if (!File.Exists(_desktopFilePath))
        {
            return null;
        }

        return File.ReadAllText(_desktopFilePath, Encoding.UTF8);
    }

    private static void WriteAtomically(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore cleanup failure */ }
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
