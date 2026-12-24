using System.Diagnostics;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Mac.Native;

namespace MailChecker.Mac.Platform;

/// <summary>
/// Opens strictly validated http:// and https:// webmail URLs in the default macOS browser
/// via NSWorkspace.openURL (falling back to /usr/bin/open with ArgumentList, never invoking a shell).
/// </summary>
public sealed class MacWebLauncher : IWebLauncher
{
    private readonly Func<string, bool> _nativeUrlOpener;
    private readonly Func<string, string[], bool> _commandStarter;

    public MacWebLauncher()
        : this(OpenViaNativeWorkspace, StartDetachedProcess)
    {
    }

    internal MacWebLauncher(
        Func<string, bool> nativeUrlOpener,
        Func<string, string[], bool>? commandStarter = null)
    {
        _nativeUrlOpener = nativeUrlOpener ?? throw new ArgumentNullException(nameof(nativeUrlOpener));
        _commandStarter = commandStarter ?? StartDetachedProcess;
    }

    public bool TryOpen(string? url, out string? errorMessage)
    {
        if (!WebUrlValidator.TryValidate(url, out var uri, out errorMessage) || uri is null)
        {
            return false;
        }

        try
        {
            if (_nativeUrlOpener(uri.AbsoluteUri) ||
                _commandStarter("/usr/bin/open", [uri.AbsoluteUri]))
            {
                errorMessage = null;
                return true;
            }

            errorMessage = AppStrings.BrowserOpenFailed("NSWorkspace / open failed");
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = AppStrings.BrowserOpenFailed(ex.Message);
            return false;
        }
    }

    private static bool OpenViaNativeWorkspace(string absoluteUrl)
    {
        if (!OperatingSystem.IsMacOS() || !MacNative.IsLibraryAvailable())
        {
            return false;
        }

        return MacNative.mc_mac_open_url(absoluteUrl) != 0;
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
