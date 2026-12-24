using System.Text;
using MailChecker.Core.Localization;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;

namespace MailChecker.Mac.Platform;

/// <summary>
/// Manages per-user macOS login autostart via a LaunchAgent plist
/// (~/Library/LaunchAgents/org.mailchecker.app.plist).
/// Only the primary instance synchronizes an already enabled entry on startup;
/// a disabled or missing entry is never enabled automatically.
/// </summary>
public sealed class MacLaunchAgentAutoStartService : IAutoStartService
{
    private readonly string _executablePath;
    private readonly string _plistPath;

    public string PlistPath => _plistPath;

    public MacLaunchAgentAutoStartService(string? executablePath = null, string? plistPath = null)
    {
        _executablePath = NormalizeExecutablePath(executablePath ?? Environment.ProcessPath);
        _plistPath = string.IsNullOrWhiteSpace(plistPath)
            ? MacPaths.GetLaunchAgentPlistPath()
            : plistPath.Trim();
    }

    public bool IsEnabled()
    {
        var content = TryReadExistingContent();
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        var probePath = string.IsNullOrWhiteSpace(_executablePath)
            ? "/Applications/Mail Checker.app/Contents/MacOS/MailChecker"
            : _executablePath;
        return MacLaunchAgentEntry.Evaluate(content, probePath).IsEnabled;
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
            var active = MacLaunchAgentEntry
                .Evaluate(content, "/Applications/Mail Checker.app/Contents/MacOS/MailChecker")
                .IsEnabled;
            return new AutoStartSyncResult(IsEnabled: active, Updated: false);
        }

        var plan = MacLaunchAgentEntry.Evaluate(content, _executablePath);
        if (!plan.IsEnabled)
        {
            return new AutoStartSyncResult(IsEnabled: false, Updated: false);
        }

        if (plan.ShouldUpdate && !string.IsNullOrWhiteSpace(plan.TargetCommand))
        {
            var updated = MacLaunchAgentEntry.UpdateProgramArguments(content, plan.TargetCommand);
            WriteAtomically(_plistPath, updated);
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

                var content = MacLaunchAgentEntry.BuildPlistContent(_executablePath);
                WriteAtomically(_plistPath, content);
            }
            else if (File.Exists(_plistPath))
            {
                File.Delete(_plistPath);
            }
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(AppStrings.MacAutoStartFailed(ex.Message), ex);
        }
    }

    private string? TryReadExistingContent()
    {
        if (!File.Exists(_plistPath))
        {
            return null;
        }

        return File.ReadAllText(_plistPath, Encoding.UTF8);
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
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
            using (var stream = new FileStream(tempPath, options))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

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
