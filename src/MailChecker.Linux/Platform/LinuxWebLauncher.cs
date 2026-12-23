using System.Diagnostics;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Core.Services;

namespace MailChecker.Linux.Platform;

/// <summary>
/// Opens validated http:// and https:// webmail URLs in the user's default Linux browser
/// via xdg-open (with gio open fallback) without invoking a shell.
/// </summary>
public sealed class LinuxWebLauncher : IWebLauncher
{
    private readonly Func<string, string[], bool> _commandStarter;

    public LinuxWebLauncher()
        : this(StartDetachedProcess)
    {
    }

    internal LinuxWebLauncher(Func<string, string[], bool> commandStarter)
    {
        _commandStarter = commandStarter ?? throw new ArgumentNullException(nameof(commandStarter));
    }

    public bool TryOpen(string? url, out string? errorMessage)
    {
        if (!WebUrlValidator.TryValidate(url, out var uri, out errorMessage) || uri is null)
        {
            return false;
        }

        try
        {
            if (_commandStarter("xdg-open", [uri.AbsoluteUri]) ||
                _commandStarter("gio", ["open", uri.AbsoluteUri]))
            {
                errorMessage = null;
                return true;
            }

            errorMessage = AppStrings.BrowserOpenFailed("xdg-open / gio not found");
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = AppStrings.BrowserOpenFailed(ex.Message);
            return false;
        }
    }

    private static bool StartDetachedProcess(string executable, string[] arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardInput = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                CreateNoWindow = true
            };

            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi);
            return process is not null;
        }
        catch
        {
            return false;
        }
    }
}
