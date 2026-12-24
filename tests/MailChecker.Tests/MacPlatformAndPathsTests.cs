using System.Text;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using MailChecker.Mac.Platform;
using Xunit;

namespace MailChecker.Tests;

public sealed class MacPlatformAndPathsTests
{
    private sealed class FakeKeychainBackend : IMacKeychainBackend
    {
        private readonly Dictionary<string, byte[]> _items = new(StringComparer.Ordinal);
        public bool IsAvailable { get; set; } = true;
        public string? LastService { get; private set; }
        public string? LastAccount { get; private set; }
        public string? LastLabel { get; private set; }
        public int TryGetCalls { get; private set; }
        public int HasItemCalls { get; private set; }

        public void Save(string service, string account, string label, byte[] secretUtf8)
        {
            LastService = service;
            LastAccount = account;
            LastLabel = label;
            _items[$"{service}|{account}"] = secretUtf8.ToArray();
        }

        public bool TryGet(string service, string account, out byte[]? secretUtf8)
        {
            TryGetCalls++;
            LastService = service;
            LastAccount = account;
            if (_items.TryGetValue($"{service}|{account}", out var stored))
            {
                secretUtf8 = stored.ToArray();
                return true;
            }

            secretUtf8 = null;
            return false;
        }

        public bool HasItem(string service, string account)
        {
            HasItemCalls++;
            LastService = service;
            LastAccount = account;
            return _items.ContainsKey($"{service}|{account}");
        }

        public void Delete(string service, string account)
        {
            LastService = service;
            LastAccount = account;
            _items.Remove($"{service}|{account}");
        }
    }

    [Fact]
    public void MacPaths_UsesCanonicalLibraryLocations_RespectsAbsoluteOverrides_AndIgnoresRelativeOverrides()
    {
        string? DefaultEnv(string key) => key == "HOME" ? "/Users/alice" : null;

        Assert.Equal(
            Path.Combine("/Users/alice", "Library", "Application Support", "MailChecker", "settings.json"),
            MacPaths.GetSettingsFilePath(DefaultEnv));
        Assert.Equal(
            Path.Combine("/Users/alice", "Library", "Logs", "MailChecker", "mailchecker.log"),
            MacPaths.GetLogFilePath(DefaultEnv));
        Assert.Equal(
            Path.Combine("/Users/alice", "Library", "Caches", "MailChecker"),
            MacPaths.GetCachesDirectory(DefaultEnv));
        Assert.Equal(
            Path.Combine("/Users/alice", "Library", "LaunchAgents", "org.mailchecker.app.plist"),
            MacPaths.GetLaunchAgentPlistPath(DefaultEnv));
        Assert.Equal(
            Path.Combine("/Users/alice", "Library", "Caches", "MailChecker", "run", "instance.lock"),
            MacPaths.GetLockFilePath(DefaultEnv));
        Assert.Equal(
            Path.Combine("/Users/alice", "Library", "Caches", "MailChecker", "run", "control.sock"),
            MacPaths.GetControlSocketPath(DefaultEnv));

        var overrideEnv = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["HOME"] = "/Users/alice",
            [MacPaths.DataDirEnvVar] = "/tmp/isolated/data",
            [MacPaths.LogDirEnvVar] = "/tmp/isolated/logs",
            [MacPaths.RuntimeDirEnvVar] = "/tmp/isolated/run",
            [MacPaths.LaunchAgentsDirEnvVar] = "/tmp/isolated/agents"
        };
        string? GetOverrideEnv(string key) => overrideEnv.TryGetValue(key, out var v) ? v : null;

        Assert.Equal(Path.Combine("/tmp/isolated/data", "settings.json"), MacPaths.GetSettingsFilePath(GetOverrideEnv));
        Assert.Equal(Path.Combine("/tmp/isolated/logs", "mailchecker.log"), MacPaths.GetLogFilePath(GetOverrideEnv));
        Assert.Equal(Path.Combine("/tmp/isolated/run", "control.sock"), MacPaths.GetControlSocketPath(GetOverrideEnv));
        Assert.Equal(Path.Combine("/tmp/isolated/agents", "org.mailchecker.app.plist"), MacPaths.GetLaunchAgentPlistPath(GetOverrideEnv));

        // Relative overrides must be ignored.
        var relativeEnv = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["HOME"] = "/Users/bob",
            [MacPaths.DataDirEnvVar] = "relative/data",
            [MacPaths.LogDirEnvVar] = "./logs",
            [MacPaths.RuntimeDirEnvVar] = "rel/run",
            [MacPaths.LaunchAgentsDirEnvVar] = "../agents"
        };
        string? GetRelativeEnv(string key) => relativeEnv.TryGetValue(key, out var v) ? v : null;

        Assert.Equal(
            Path.Combine("/Users/bob", "Library", "Application Support", "MailChecker", "settings.json"),
            MacPaths.GetSettingsFilePath(GetRelativeEnv));
        Assert.Equal(
            Path.Combine("/Users/bob", "Library", "Logs", "MailChecker", "mailchecker.log"),
            MacPaths.GetLogFilePath(GetRelativeEnv));
        Assert.Equal(
            Path.Combine("/Users/bob", "Library", "LaunchAgents", "org.mailchecker.app.plist"),
            MacPaths.GetLaunchAgentPlistPath(GetRelativeEnv));
    }

    [Fact]
    public void MacPaths_WhenSocketPathExceedsMacOsLimit_FallsBackToShortTempRuntimeDir()
    {
        var veryLongRuntime = "/" + new string('a', 110);
        string? GetEnv(string key) => key switch
        {
            "HOME" => "/Users/alice",
            MacPaths.RuntimeDirEnvVar => veryLongRuntime,
            _ => null
        };

        var socketPath = MacPaths.GetControlSocketPath(GetEnv, tempDirectory: "/tmp", userDiscriminator: "501");

        Assert.Equal(Path.Combine("/tmp", "mailchecker-501", "control.sock"), socketPath);
        Assert.True(Encoding.UTF8.GetByteCount(socketPath) <= MacPaths.MaxUnixSocketPathUtf8Bytes);
    }

    [Fact]
    public void MacLaunchAgentEntry_EscapesXmlAndNeverEnablesDisabledOrMalformedEntries()
    {
        const string specialExe = "/Applications/Mail & Checker <Test>.app/Contents/MacOS/MailChecker";
        var plist = MacLaunchAgentEntry.BuildPlistContent(specialExe);

        Assert.Contains("org.mailchecker.app", plist, StringComparison.Ordinal);
        Assert.Contains("&amp;", plist, StringComparison.Ordinal);
        Assert.Contains("&lt;Test&gt;", plist, StringComparison.Ordinal);
        Assert.Contains("--minimized", plist, StringComparison.Ordinal);
        Assert.Contains("AssociatedBundleIdentifiers", plist, StringComparison.Ordinal);

        var currentPlan = MacLaunchAgentEntry.Evaluate(plist, specialExe);
        Assert.True(currentPlan.IsEnabled);
        Assert.False(currentPlan.ShouldUpdate);

        Assert.False(MacLaunchAgentEntry.Evaluate(null, specialExe).IsEnabled);
        Assert.False(MacLaunchAgentEntry.Evaluate("", specialExe).IsEnabled);
        Assert.False(MacLaunchAgentEntry.Evaluate("<not valid xml", specialExe).IsEnabled);

        var disabledPlist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>org.mailchecker.app</string>
                <key>ProgramArguments</key>
                <array>
                    <string>/Applications/Mail Checker.app/Contents/MacOS/MailChecker</string>
                    <string>--minimized</string>
                </array>
                <key>Disabled</key>
                <true/>
            </dict>
            </plist>
            """;
        Assert.False(MacLaunchAgentEntry.Evaluate(disabledPlist, "/Applications/Mail Checker.app/Contents/MacOS/MailChecker").IsEnabled);

        var runAtLoadFalsePlist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>org.mailchecker.app</string>
                <key>ProgramArguments</key>
                <array>
                    <string>/Applications/Mail Checker.app/Contents/MacOS/MailChecker</string>
                    <string>--minimized</string>
                </array>
                <key>RunAtLoad</key>
                <false/>
            </dict>
            </plist>
            """;
        Assert.False(MacLaunchAgentEntry.Evaluate(runAtLoadFalsePlist, "/Applications/Mail Checker.app/Contents/MacOS/MailChecker").IsEnabled);

        var relocated = MacLaunchAgentEntry.Evaluate(plist, "/Applications/Mail Checker.app/Contents/MacOS/MailChecker");
        Assert.True(relocated.IsEnabled);
        Assert.True(relocated.ShouldUpdate);
        Assert.Equal("/Applications/Mail Checker.app/Contents/MacOS/MailChecker", relocated.TargetCommand);

        var updatedPlist = MacLaunchAgentEntry.UpdateProgramArguments(plist, relocated.TargetCommand!);
        var afterUpdate = MacLaunchAgentEntry.Evaluate(updatedPlist, "/Applications/Mail Checker.app/Contents/MacOS/MailChecker");
        Assert.True(afterUpdate.IsEnabled);
        Assert.False(afterUpdate.ShouldUpdate);
    }

    [Fact]
    public void MacLaunchAgentAutoStartService_CreatesUpdatesAndDeletesPlist_OnlyForPrimaryInstance()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "mc_mac_autostart_" + Guid.NewGuid().ToString("N")[..8]);
        var plistPath = Path.Combine(tempDir, "LaunchAgents", MacPaths.LaunchAgentFileName);
        var exeV1 = Path.Combine(tempDir, "Downloads", "Mail Checker.app", "Contents", "MacOS", "MailChecker");
        var exeV2 = Path.Combine(tempDir, "Applications", "Mail Checker.app", "Contents", "MacOS", "MailChecker");
        var exeSecondary = Path.Combine(tempDir, "Other", "Mail Checker.app", "Contents", "MacOS", "MailChecker");

        try
        {
            var initial = new MacLaunchAgentAutoStartService(exeV1, plistPath);
            Assert.False(initial.IsEnabled());

            // Disabled autostart must never turn on automatically.
            var disabledSync = AutoStartSynchronizer.SyncOnStartup(initial, isPrimaryInstance: true);
            Assert.False(disabledSync.IsEnabled);
            Assert.False(disabledSync.Updated);
            Assert.False(File.Exists(plistPath));

            // Enabling writes valid plist.
            initial.SetEnabled(true);
            Assert.True(File.Exists(plistPath));
            Assert.True(initial.IsEnabled());

            // Secondary instance from another location must not hijack the LaunchAgent plist.
            var secondary = new MacLaunchAgentAutoStartService(exeSecondary, plistPath);
            var secondarySync = AutoStartSynchronizer.SyncOnStartup(secondary, isPrimaryInstance: false);
            Assert.False(secondarySync.Updated);
            Assert.Contains(Path.GetFullPath(exeV1), File.ReadAllText(plistPath), StringComparison.Ordinal);

            // Relocated primary instance updates the plist cleanly.
            var relocatedPrimary = new MacLaunchAgentAutoStartService(exeV2, plistPath);
            var primarySync = AutoStartSynchronizer.SyncOnStartup(relocatedPrimary, isPrimaryInstance: true);
            Assert.True(primarySync.IsEnabled);
            Assert.True(primarySync.Updated);
            Assert.Contains(Path.GetFullPath(exeV2), File.ReadAllText(plistPath), StringComparison.Ordinal);

            // Disabling removes the plist.
            relocatedPrimary.SetEnabled(false);
            Assert.False(File.Exists(plistPath));
            Assert.False(relocatedPrimary.IsEnabled());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void MacKeychainCredentialStore_UsesStrictKeychainApi_ProbesWithoutReadingData_AndNeverFallsBackToPlaintext()
    {
        var backend = new FakeKeychainBackend { IsAvailable = true };
        var store = new MacKeychainCredentialStore(backend);

        store.SavePassword("gmail-work", "alice@example.test", "mac-app-pass-4321");

        Assert.Equal(MacKeychainCredentialStore.ServiceName, backend.LastService);
        Assert.Equal("MailChecker:mailbox:gmail-work", backend.LastAccount);

        // HasPassword uses metadata-only HasItem probe (avoiding secret decryption prompts).
        Assert.True(store.HasPassword("gmail-work"));
        Assert.Equal(1, backend.HasItemCalls);
        Assert.Equal(0, backend.TryGetCalls);

        Assert.True(store.TryGetPassword("gmail-work", out var readBack));
        Assert.Equal("mac-app-pass-4321", readBack);
        Assert.Equal(1, backend.TryGetCalls);

        // Updating overwrites existing secret cleanly.
        store.SavePassword("gmail-work", "alice@example.test", "updated-secret-9999");
        Assert.True(store.TryGetPassword("gmail-work", out var updatedReadBack));
        Assert.Equal("updated-secret-9999", updatedReadBack);

        store.DeletePassword("gmail-work");
        Assert.False(store.HasPassword("gmail-work"));
        Assert.False(store.TryGetPassword("gmail-work", out _));

        Assert.Throws<ArgumentException>(() => store.SavePassword("gmail-work", "alice@example.test", ""));

        // When Keychain is unavailable, operations fail loudly without leaking the password or falling back to disk.
        backend.IsAvailable = false;
        Assert.False(store.HasPassword("gmail-work"));
        var ex = Assert.Throws<SecretStoreException>(() =>
            store.SavePassword("gmail-work", "alice@example.test", "never-leak-this-secret-555"));
        Assert.DoesNotContain("never-leak-this-secret-555", ex.Message, StringComparison.Ordinal);
        Assert.Throws<SecretStoreException>(() => store.TryGetPassword("gmail-work", out _));
        Assert.Throws<SecretStoreException>(() => store.DeletePassword("gmail-work"));
    }

    [Fact]
    public void MacWebLauncher_AllowsOnlyHttpHttps_AndFallsBackToUsrBinOpen()
    {
        var nativeCalls = new List<string>();
        var processCalls = new List<(string Exe, string[] Args)>();
        var launcher = new MacWebLauncher(
            nativeUrlOpener: url =>
            {
                nativeCalls.Add(url);
                return false;
            },
            commandStarter: (exe, args) =>
            {
                processCalls.Add((exe, args));
                return true;
            });

        Assert.False(launcher.TryOpen("file:///etc/passwd", out var err1));
        Assert.NotNull(err1);
        Assert.False(launcher.TryOpen("javascript:alert(1)", out _));
        Assert.False(launcher.TryOpen("mailto:alice@example.test", out _));
        Assert.Empty(nativeCalls);
        Assert.Empty(processCalls);

        Assert.True(launcher.TryOpen("https://mail.google.com/mail/?authuser=alice%40example.test", out var okErr));
        Assert.Null(okErr);
        Assert.Single(nativeCalls);
        Assert.Single(processCalls);
        Assert.Equal("/usr/bin/open", processCalls[0].Exe);
        Assert.Equal(new[] { "https://mail.google.com/mail/?authuser=alice%40example.test" }, processCalls[0].Args);
    }

    [Fact]
    public void MacSoundNotifier_UsesExistingCustomFileOrDefaultSystemSound_AndNeverThrows()
    {
        var played = new List<string?>();
        var notifier = new MacSoundNotifier(
            nativePlayer: path =>
            {
                played.Add(path);
                return true;
            },
            fileExists: path => path == "/Users/alice/Sounds/mail.aiff");

        notifier.PlayNewMailSound("/Users/alice/Sounds/mail.aiff");
        notifier.PlayNewMailSound("/Users/alice/Sounds/missing.aiff");
        notifier.PlayNewMailSound(null);

        Assert.Equal(new string?[] { "/Users/alice/Sounds/mail.aiff", null, null }, played);

        var throwingNotifier = new MacSoundNotifier(
            nativePlayer: _ => throw new InvalidOperationException("audio failure"),
            fileExists: _ => false);
        var exception = Record.Exception(() => throwingNotifier.PlayNewMailSound(null));
        Assert.Null(exception);
    }

    [Fact]
    public void MacLocalizationStrings_AreProvidedInBothEnglishAndRussian()
    {
        Assert.Contains("Keychain", AppStrings.KeychainUnavailable(AppLanguages.English), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Связк", AppStrings.KeychainUnavailable(AppLanguages.Russian), StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(AppStrings.MacMenuSettings(AppLanguages.English), AppStrings.MacMenuSettings(AppLanguages.Russian));
        Assert.NotEqual(AppStrings.MacMenuEdit(AppLanguages.English), AppStrings.MacMenuEdit(AppLanguages.Russian));
        Assert.NotEqual(AppStrings.MacNotificationPermissionDenied(AppLanguages.English), AppStrings.MacNotificationPermissionDenied(AppLanguages.Russian));
        Assert.NotEqual(AppStrings.MacAutoStartFailed(null, AppLanguages.English), AppStrings.MacAutoStartFailed(null, AppLanguages.Russian));
    }

    [Fact]
    public void JsonSettingsStore_AndRedactingFileLogger_CreateOwnerOnlyPermissionsOnMacOs()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerMacPerms_" + Guid.NewGuid().ToString("N"));
        var configDir = Path.Combine(tempDir, "AppSupport");
        var settingsFile = Path.Combine(configDir, "settings.json");
        var logsDir = Path.Combine(tempDir, "Logs");
        var logFile = Path.Combine(logsDir, "mailchecker.log");

        try
        {
            var store = new JsonSettingsStore(settingsFile);
            store.Save(new MailChecker.Core.Models.AppSettings());

            var logger = new RedactingFileLogger(logFile);
            logger.Info("macos permissions check");

            const UnixFileMode expectedFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            const UnixFileMode expectedDirMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

            Assert.Equal(expectedDirMode, File.GetUnixFileMode(configDir));
            Assert.Equal(expectedFileMode, File.GetUnixFileMode(settingsFile));
            Assert.Equal(expectedDirMode, File.GetUnixFileMode(logsDir));
            Assert.Equal(expectedFileMode, File.GetUnixFileMode(logFile));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
