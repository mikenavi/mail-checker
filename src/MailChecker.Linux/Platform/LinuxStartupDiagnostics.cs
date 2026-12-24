using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using MailChecker.Core.Localization;
using MailChecker.Linux.Native;

namespace MailChecker.Linux.Platform;

public enum LinuxDistroFamily
{
    Unknown = 0,
    DebianUbuntu = 1,
    FedoraRhel = 2,
    OpenSuse = 3,
    Arch = 4
}

public sealed record LinuxDependencyCheckResult(
    IReadOnlyList<string> MissingCoreLibraries,
    IReadOnlyList<string> MissingOptionalLibraries)
{
    public bool HasMissingCoreLibraries => MissingCoreLibraries.Count > 0;
    public bool HasMissingWebKit => MissingOptionalLibraries.Any(l => l.Contains("webkit2gtk", StringComparison.OrdinalIgnoreCase));
    public bool HasMissingLibSecret => MissingOptionalLibraries.Any(l => l.Contains("libsecret", StringComparison.OrdinalIgnoreCase));
    public bool HasAnyMissing => MissingCoreLibraries.Count > 0 || MissingOptionalLibraries.Count > 0;
}

/// <summary>
/// Probes Linux desktop runtime libraries and formats actionable EN/RU startup diagnostics,
/// including best-effort desktop alert presentation (zenity / kdialog / notify-send / xmessage)
/// so desktop-launcher users never experience a silent failure when system libraries are missing.
/// </summary>
public static class LinuxStartupDiagnostics
{
    private const int HelperFastFailWindowMs = 250;

    private static readonly string[] CoreLibraries =
    [
        GtkNative.LibGtk3,
        GtkNative.LibGdk3,
        GtkNative.LibGdkPixbuf,
        GLibNative.LibGLib,
        GLibNative.LibGObject,
        GLibNative.LibGio
    ];

    public static LinuxDependencyCheckResult CheckDependencies(Func<string, bool>? canLoadLibrary = null)
    {
        var probe = canLoadLibrary ?? TryLoadSharedLibrary;
        var missingCore = new List<string>();
        var missingOptional = new List<string>();

        foreach (var lib in CoreLibraries)
        {
            if (!probe(lib))
            {
                missingCore.Add(lib);
            }
        }

        var hasWebKit41 = probe("libwebkit2gtk-4.1.so.0") && probe("libjavascriptcoregtk-4.1.so.0");
        var hasWebKit40 = !hasWebKit41 && probe("libwebkit2gtk-4.0.so.37") && probe("libjavascriptcoregtk-4.0.so.18");
        if (!hasWebKit41 && !hasWebKit40)
        {
            missingOptional.Add("libwebkit2gtk-4.1.so.0 / libwebkit2gtk-4.0.so.37");
        }

        if (!probe(LibSecretNative.LibSecret))
        {
            missingOptional.Add(LibSecretNative.LibSecret);
        }

        return new LinuxDependencyCheckResult(missingCore, missingOptional);
    }

    public static LinuxDistroFamily DetectDistroFamily(string? osReleaseContent = null)
    {
        var content = osReleaseContent;
        if (content is null)
        {
            try
            {
                if (File.Exists("/etc/os-release"))
                {
                    content = File.ReadAllText("/etc/os-release");
                }
            }
            catch
            {
                content = null;
            }
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            return LinuxDistroFamily.Unknown;
        }

        var tokens = new List<string>();
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("ID=", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("ID_LIKE=", StringComparison.OrdinalIgnoreCase))
            {
                var eq = line.IndexOf('=');
                if (eq < 0 || eq + 1 >= line.Length)
                {
                    continue;
                }

                var value = line[(eq + 1)..].Trim().Trim('"', '\'');
                foreach (var token in value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                {
                    tokens.Add(token.ToLowerInvariant());
                }
            }
        }

        foreach (var token in tokens)
        {
            switch (token)
            {
                case "debian":
                case "ubuntu":
                case "linuxmint":
                case "pop":
                case "elementary":
                case "zorin":
                case "kali":
                case "raspbian":
                case "mx":
                    return LinuxDistroFamily.DebianUbuntu;
                case "fedora":
                case "rhel":
                case "centos":
                case "rocky":
                case "almalinux":
                case "nobara":
                case "bazzite":
                case "ol":
                    return LinuxDistroFamily.FedoraRhel;
                case "opensuse":
                case "opensuse-tumbleweed":
                case "opensuse-leap":
                case "sles":
                case "suse":
                    return LinuxDistroFamily.OpenSuse;
                case "arch":
                case "manjaro":
                case "endeavouros":
                case "cachyos":
                case "garuda":
                case "artix":
                    return LinuxDistroFamily.Arch;
            }
        }

        return LinuxDistroFamily.Unknown;
    }

    public static string BuildInstallCommandHint(
        LinuxDistroFamily family,
        LinuxDependencyCheckResult checkResult)
    {
        var needGtk = checkResult.HasMissingCoreLibraries;
        var needWebKit = checkResult.HasMissingWebKit;
        var needSecret = checkResult.HasMissingLibSecret;
        if (!needGtk && !needWebKit && !needSecret)
        {
            needGtk = true;
        }

        string FormatDebian(bool t64)
        {
            var pkgs = new List<string>();
            if (needGtk) pkgs.Add(t64 ? "libgtk-3-0t64" : "libgtk-3-0");
            if (needWebKit) pkgs.Add("libwebkit2gtk-4.1-0");
            if (needSecret) pkgs.Add("libsecret-1-0");
            pkgs.Add("xdg-utils");
            return $"sudo apt install {string.Join(' ', pkgs)}";
        }

        string FormatFedora()
        {
            var pkgs = new List<string>();
            if (needGtk) pkgs.Add("gtk3");
            if (needWebKit) pkgs.Add("webkit2gtk4.1");
            if (needSecret) pkgs.Add("libsecret");
            pkgs.Add("xdg-utils");
            return $"sudo dnf install {string.Join(' ', pkgs)}";
        }

        string FormatOpenSuse()
        {
            var pkgs = new List<string>();
            if (needGtk) pkgs.Add("libgtk-3-0");
            if (needWebKit) pkgs.Add("libwebkit2gtk-4_1-0");
            if (needSecret) pkgs.Add("libsecret-1-0");
            pkgs.Add("xdg-utils");
            return $"sudo zypper install {string.Join(' ', pkgs)}";
        }

        string FormatArch()
        {
            var pkgs = new List<string>();
            if (needGtk) pkgs.Add("gtk3");
            if (needWebKit) pkgs.Add("webkit2gtk-4.1");
            if (needSecret) pkgs.Add("libsecret");
            pkgs.Add("xdg-utils");
            return $"sudo pacman -S {string.Join(' ', pkgs)}";
        }

        return family switch
        {
            LinuxDistroFamily.DebianUbuntu =>
                $"  Debian 13 / Ubuntu 24.04+: {FormatDebian(t64: true)}\n" +
                $"  Debian 12 / Ubuntu 22.04:  {FormatDebian(t64: false)}",
            LinuxDistroFamily.FedoraRhel => $"  {FormatFedora()}",
            LinuxDistroFamily.OpenSuse => $"  {FormatOpenSuse()}",
            LinuxDistroFamily.Arch => $"  {FormatArch()}",
            _ =>
                $"  Debian / Ubuntu (24.04+): {FormatDebian(t64: true)}\n" +
                $"  Debian / Ubuntu (22.04):  {FormatDebian(t64: false)}\n" +
                $"  Fedora / RHEL:            {FormatFedora()}\n" +
                $"  openSUSE:                 {FormatOpenSuse()}\n" +
                $"  Arch Linux:               {FormatArch()}"
        };
    }

    public static (string Title, string Body) FormatMissingLibrariesDiagnostic(
        LinuxDependencyCheckResult checkResult,
        LinuxDistroFamily distroFamily,
        string? language = null)
    {
        var allMissing = checkResult.MissingCoreLibraries
            .Concat(checkResult.MissingOptionalLibraries)
            .Distinct(StringComparer.Ordinal)
            .Select(lib => $"  - {lib}");

        var missingList = string.Join('\n', allMissing);
        var installHint = BuildInstallCommandHint(distroFamily, checkResult);

        return (
            AppStrings.LinuxStartupMissingLibsTitle(language),
            AppStrings.LinuxStartupMissingLibsBody(missingList, installHint, language));
    }

    public static string ResolvePreferredLanguage(
        string? settingsFilePath = null,
        Func<string, string?>? getEnv = null)
    {
        if (!string.IsNullOrWhiteSpace(settingsFilePath))
        {
            try
            {
                if (File.Exists(settingsFilePath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(settingsFilePath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("language", out var langProp) &&
                        langProp.ValueKind == JsonValueKind.String)
                    {
                        var lang = langProp.GetString();
                        if (!string.IsNullOrWhiteSpace(lang))
                        {
                            return AppLanguages.Normalize(lang);
                        }
                    }
                }
            }
            catch
            {
                // Ignore unreadable or corrupt settings during startup error reporting.
            }
        }

        var env = getEnv ?? Environment.GetEnvironmentVariable;
        foreach (var key in new[] { "LC_ALL", "LC_MESSAGES", "LANG" })
        {
            var value = env(key);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return AppLanguages.Normalize(value);
            }
        }

        return AppLanguages.Default;
    }

    public static bool HasGraphicalDisplay(Func<string, string?>? getEnv = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        return !string.IsNullOrWhiteSpace(env("DISPLAY")) ||
               !string.IsNullOrWhiteSpace(env("WAYLAND_DISPLAY"));
    }

    /// <summary>
    /// Best-effort desktop error dialog/notification when GTK itself cannot start.
    /// Never invokes a shell, never runs on headless sessions without DISPLAY/WAYLAND_DISPLAY,
    /// and never throws.
    /// </summary>
    public static bool TryShowDesktopError(
        string title,
        string message,
        Func<string, string?>? getEnv = null,
        Func<string, string[], bool>? commandLauncher = null)
    {
        if (!HasGraphicalDisplay(getEnv))
        {
            return false;
        }

        var launch = commandLauncher ?? StartDesktopHelper;
        var candidates = new (string Executable, string[] Arguments)[]
        {
            ("zenity", ["--error", "--no-markup", "--width=520", "--title", title, "--text", message]),
            ("kdialog", ["--error", message, "--title", title]),
            ("notify-send", ["--app-name=Mail Checker", "--urgency=critical", title, message]),
            ("xmessage", ["-center", $"{title}\n\n{message}"])
        };

        foreach (var (exe, args) in candidates)
        {
            try
            {
                if (launch(exe, args))
                {
                    return true;
                }
            }
            catch
            {
                // Continue through fallback chain.
            }
        }

        return false;
    }

    private static bool TryLoadSharedLibrary(string soname)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        if (!NativeLibrary.TryLoad(soname, out var handle))
        {
            return false;
        }

        NativeLibrary.Free(handle);
        return true;
    }

    private static bool StartDesktopHelper(string executable, string[] arguments)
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
        if (process is null)
        {
            return false;
        }

        // Wait briefly to catch immediate launch failures (e.g., missing GTK for zenity -> exit 127)
        // while allowing a live GUI dialog to stay open after Mail Checker exits.
        if (process.WaitForExit(HelperFastFailWindowMs))
        {
            return process.ExitCode == 0;
        }

        return true;
    }
}
