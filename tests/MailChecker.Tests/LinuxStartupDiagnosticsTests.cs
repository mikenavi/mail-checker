using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Linux.Native;
using MailChecker.Linux.Platform;
using Xunit;

namespace MailChecker.Tests;

public sealed class LinuxStartupDiagnosticsTests
{
    private sealed class MissingLibrarySecretBackend : ISecretServiceBackend
    {
        public bool IsAvailable => false;
        public bool IsLibraryMissing => true;
        public void Store(IReadOnlyDictionary<string, string> attributes, string label, string password) => throw new NotSupportedException();
        public bool TryLookup(IReadOnlyDictionary<string, string> attributes, out string? password) => throw new NotSupportedException();
        public void Clear(IReadOnlyDictionary<string, string> attributes) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public void CheckDependencies_ClassifiesCoreAndOptionalLibraries_IncludingWebKit40Fallback()
    {
        var allPresent = LinuxStartupDiagnostics.CheckDependencies(_ => true);
        Assert.False(allPresent.HasMissingCoreLibraries);
        Assert.False(allPresent.HasAnyMissing);

        // WebKit 4.0 fallback satisfies WebKit requirement when 4.1 is absent.
        var webKit40Only = LinuxStartupDiagnostics.CheckDependencies(lib =>
            lib is not ("libwebkit2gtk-4.1.so.0" or "libjavascriptcoregtk-4.1.so.0"));
        Assert.False(webKit40Only.HasMissingCoreLibraries);
        Assert.False(webKit40Only.HasMissingWebKit);
        Assert.False(webKit40Only.HasAnyMissing);

        // Missing GTK 3, both WebKit versions, and libsecret are reported accurately.
        var missingMultiple = LinuxStartupDiagnostics.CheckDependencies(lib =>
            lib is GLibNative.LibGLib or GLibNative.LibGObject or GLibNative.LibGio or GtkNative.LibGdk3 or GtkNative.LibGdkPixbuf);
        Assert.True(missingMultiple.HasMissingCoreLibraries);
        Assert.Contains(GtkNative.LibGtk3, missingMultiple.MissingCoreLibraries);
        Assert.True(missingMultiple.HasMissingWebKit);
        Assert.True(missingMultiple.HasMissingLibSecret);
        Assert.Contains(LibSecretNative.LibSecret, missingMultiple.MissingOptionalLibraries);
    }

    [Theory]
    [InlineData("ID=ubuntu\nID_LIKE=debian\n", LinuxDistroFamily.DebianUbuntu)]
    [InlineData("ID=linuxmint\nID_LIKE=\"ubuntu debian\"\n", LinuxDistroFamily.DebianUbuntu)]
    [InlineData("ID=fedora\n", LinuxDistroFamily.FedoraRhel)]
    [InlineData("ID=\"almalinux\"\nID_LIKE=\"rhel centos fedora\"\n", LinuxDistroFamily.FedoraRhel)]
    [InlineData("ID=\"opensuse-tumbleweed\"\nID_LIKE=\"opensuse suse\"\n", LinuxDistroFamily.OpenSuse)]
    [InlineData("ID=arch\n", LinuxDistroFamily.Arch)]
    [InlineData("ID=manjaro\nID_LIKE=arch\n", LinuxDistroFamily.Arch)]
    [InlineData("ID=customlinux\n", LinuxDistroFamily.Unknown)]
    [InlineData("", LinuxDistroFamily.Unknown)]
    public void DetectDistroFamily_ParsesOsReleaseCorrectly(string osRelease, LinuxDistroFamily expected)
    {
        Assert.Equal(expected, LinuxStartupDiagnostics.DetectDistroFamily(osRelease));
    }

    [Fact]
    public void FormatMissingLibrariesDiagnostic_BuildsLocalizedActionableCommandsPerDistro()
    {
        var missing = new LinuxDependencyCheckResult(
            MissingCoreLibraries: [GtkNative.LibGtk3],
            MissingOptionalLibraries: ["libwebkit2gtk-4.1.so.0 / libwebkit2gtk-4.0.so.37", LibSecretNative.LibSecret]);

        var (enTitle, enBody) = LinuxStartupDiagnostics.FormatMissingLibrariesDiagnostic(
            missing, LinuxDistroFamily.FedoraRhel, AppLanguages.English);
        Assert.Contains("missing system libraries", enTitle, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("libgtk-3.so.0", enBody, StringComparison.Ordinal);
        Assert.Contains("sudo dnf install gtk3 webkit2gtk4.1 libsecret xdg-utils", enBody, StringComparison.Ordinal);
        Assert.Contains(".rpm", enBody, StringComparison.Ordinal);

        var (ruTitle, ruBody) = LinuxStartupDiagnostics.FormatMissingLibrariesDiagnostic(
            missing, LinuxDistroFamily.DebianUbuntu, AppLanguages.Russian);
        Assert.Contains("системные библиотеки", ruTitle, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sudo apt install libgtk-3-0t64 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils", ruBody, StringComparison.Ordinal);
        Assert.Contains(".deb", ruBody, StringComparison.Ordinal);

        var suseHint = LinuxStartupDiagnostics.BuildInstallCommandHint(LinuxDistroFamily.OpenSuse, missing);
        Assert.Contains("sudo zypper install libgtk-3-0 libwebkit2gtk-4_1-0 libsecret-1-0 xdg-utils", suseHint, StringComparison.Ordinal);

        var archHint = LinuxStartupDiagnostics.BuildInstallCommandHint(LinuxDistroFamily.Arch, missing);
        Assert.Contains("sudo pacman -S gtk3 webkit2gtk-4.1 libsecret xdg-utils", archHint, StringComparison.Ordinal);

        var unknownHint = LinuxStartupDiagnostics.BuildInstallCommandHint(LinuxDistroFamily.Unknown, missing);
        Assert.Contains("sudo apt install", unknownHint, StringComparison.Ordinal);
        Assert.Contains("sudo dnf install", unknownHint, StringComparison.Ordinal);
        Assert.Contains("sudo zypper install", unknownHint, StringComparison.Ordinal);
        Assert.Contains("sudo pacman -S", unknownHint, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvePreferredLanguage_UsesSettingsFileBeforeLocaleEnvironment()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mc_diag_settings_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, """{"language":"ru"}""");
            Assert.Equal(
                AppLanguages.Russian,
                LinuxStartupDiagnostics.ResolvePreferredLanguage(tempFile, _ => "en_US.UTF-8"));

            File.WriteAllText(tempFile, "{invalid json");
            Assert.Equal(
                AppLanguages.Russian,
                LinuxStartupDiagnostics.ResolvePreferredLanguage(tempFile, k => k == "LANG" ? "ru_RU.UTF-8" : null));

            Assert.Equal(
                AppLanguages.English,
                LinuxStartupDiagnostics.ResolvePreferredLanguage(null, k => k == "LANG" ? "C.UTF-8" : null));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void TryShowDesktopError_SkipsHeadlessSessions_AndFallsBackAcrossDesktopHelpers()
    {
        var invoked = new List<(string Exe, string[] Args)>();

        // Headless session (no DISPLAY / WAYLAND_DISPLAY): must never launch GUI helpers.
        var shownHeadless = LinuxStartupDiagnostics.TryShowDesktopError(
            "Title",
            "Body",
            getEnv: _ => null,
            commandLauncher: (exe, args) =>
            {
                invoked.Add((exe, args));
                return true;
            });
        Assert.False(shownHeadless);
        Assert.Empty(invoked);

        // Wayland session where zenity fails -> falls through cleanly to kdialog.
        var shownKdialog = LinuxStartupDiagnostics.TryShowDesktopError(
            "Missing libs",
            "Install gtk3",
            getEnv: k => k == "WAYLAND_DISPLAY" ? "wayland-0" : null,
            commandLauncher: (exe, args) =>
            {
                invoked.Add((exe, args));
                return exe == "kdialog";
            });
        Assert.True(shownKdialog);
        Assert.Equal(new[] { "zenity", "kdialog" }, invoked.Select(x => x.Exe).ToArray());

        // X11 session where zenity and kdialog fail -> falls through to notify-send.
        invoked.Clear();
        var shownNotify = LinuxStartupDiagnostics.TryShowDesktopError(
            "Missing libs",
            "Install gtk3",
            getEnv: k => k == "DISPLAY" ? ":0" : null,
            commandLauncher: (exe, args) =>
            {
                invoked.Add((exe, args));
                return exe == "notify-send";
            });
        Assert.True(shownNotify);
        Assert.Equal(new[] { "zenity", "kdialog", "notify-send" }, invoked.Select(x => x.Exe).ToArray());

        // When all dialog/notification helpers fail -> tries xmessage last.
        invoked.Clear();
        var shownXmessage = LinuxStartupDiagnostics.TryShowDesktopError(
            "Missing libs",
            "Install gtk3",
            getEnv: k => k == "DISPLAY" ? ":0" : null,
            commandLauncher: (exe, args) =>
            {
                invoked.Add((exe, args));
                return exe == "xmessage";
            });
        Assert.True(shownXmessage);
        Assert.Equal(new[] { "zenity", "kdialog", "notify-send", "xmessage" }, invoked.Select(x => x.Exe).ToArray());
    }

    [Fact]
    public void LinuxSecretServiceCredentialStore_WhenLibSecretLibraryMissing_ReportsPackageGuidanceWithoutLeakingSecret()
    {
        using var store = new LinuxSecretServiceCredentialStore(new MissingLibrarySecretBackend());
        var previousLanguage = AppStrings.CurrentLanguage;
        try
        {
            AppStrings.CurrentLanguage = AppLanguages.English;
            var enEx = Assert.Throws<SecretStoreException>(() =>
                store.SavePassword("mb-1", "alice@example.test", "secret-never-logged-9876"));
            Assert.Contains("libsecret-1.so.0", enEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-never-logged-9876", enEx.Message, StringComparison.Ordinal);

            AppStrings.CurrentLanguage = AppLanguages.Russian;
            var ruEx = Assert.Throws<SecretStoreException>(() => store.TryGetPassword("mb-1", out _));
            Assert.Contains("libsecret-1.so.0", ruEx.Message, StringComparison.Ordinal);
            Assert.Contains("libsecret", ruEx.Message, StringComparison.Ordinal);
        }
        finally
        {
            AppStrings.CurrentLanguage = previousLanguage;
        }
    }
}
