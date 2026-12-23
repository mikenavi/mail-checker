using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using MailChecker.Linux.Platform;
using Xunit;

namespace MailChecker.Tests;

public sealed class LinuxPlatformAndXdgTests
{
    private sealed class FakeSecretBackend : ISecretServiceBackend
    {
        private readonly Dictionary<string, string> _items = new(StringComparer.Ordinal);
        public bool IsAvailable { get; set; } = true;
        public IReadOnlyDictionary<string, string>? LastAttributes { get; private set; }
        public string? LastLabel { get; private set; }

        public void Store(IReadOnlyDictionary<string, string> attributes, string label, string password)
        {
            LastAttributes = attributes;
            LastLabel = label;
            _items[BuildKey(attributes)] = password;
        }

        public bool TryLookup(IReadOnlyDictionary<string, string> attributes, out string? password)
        {
            LastAttributes = attributes;
            return _items.TryGetValue(BuildKey(attributes), out password);
        }

        public void Clear(IReadOnlyDictionary<string, string> attributes)
        {
            LastAttributes = attributes;
            _items.Remove(BuildKey(attributes));
        }

        public void Dispose() { }

        private static string BuildKey(IReadOnlyDictionary<string, string> attrs) =>
            string.Join("|", attrs.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
    }

    [Fact]
    public void XdgPaths_RespectsExplicitAbsoluteXdgEnvVars_AndIgnoresRelativeOverrides()
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["HOME"] = "/home/alice",
            ["XDG_CONFIG_HOME"] = "/custom/config",
            ["XDG_STATE_HOME"] = "/custom/state",
            ["XDG_DATA_HOME"] = "/custom/data",
            ["XDG_CACHE_HOME"] = "/custom/cache",
            ["XDG_RUNTIME_DIR"] = "/run/user/1000"
        };

        string? GetEnv(string key) => env.TryGetValue(key, out var v) ? v : null;

        Assert.Equal(Path.Combine("/custom/config", "mailchecker", "settings.json"), XdgPaths.GetSettingsFilePath(GetEnv));
        Assert.Equal(Path.Combine("/custom/state", "mailchecker", "logs", "mailchecker.log"), XdgPaths.GetLogFilePath(GetEnv));
        Assert.Equal(Path.Combine("/custom/data", "mailchecker"), XdgPaths.GetDataDirectory(GetEnv));
        Assert.Equal(Path.Combine("/custom/cache", "mailchecker"), XdgPaths.GetCacheDirectory(GetEnv));
        Assert.Equal(Path.Combine("/custom/config", "autostart", "mailchecker.desktop"), XdgPaths.GetAutostartDesktopFilePath(GetEnv));
        Assert.Equal(Path.Combine("/run/user/1000", "mailchecker", "instance.lock"), XdgPaths.GetLockFilePath(GetEnv));
        Assert.Equal(Path.Combine("/run/user/1000", "mailchecker", "control.sock"), XdgPaths.GetControlSocketPath(GetEnv));

        // Relative XDG_* paths must be ignored per XDG Base Directory Specification.
        var relativeEnv = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["HOME"] = "/home/bob",
            ["XDG_CONFIG_HOME"] = "relative/config",
            ["XDG_STATE_HOME"] = "./state",
            ["XDG_RUNTIME_DIR"] = "rel/run"
        };
        string? GetRelativeEnv(string key) => relativeEnv.TryGetValue(key, out var v) ? v : null;

        Assert.Equal(Path.Combine("/home/bob", ".config", "mailchecker", "settings.json"), XdgPaths.GetSettingsFilePath(GetRelativeEnv));
        Assert.Equal(Path.Combine("/home/bob", ".local", "state", "mailchecker", "logs", "mailchecker.log"), XdgPaths.GetLogFilePath(GetRelativeEnv));
        Assert.Equal(Path.Combine("/home/bob", ".config", "autostart", "mailchecker.desktop"), XdgPaths.GetAutostartDesktopFilePath(GetRelativeEnv));
        Assert.Equal(Path.Combine("/home/bob", ".local", "state", "mailchecker", "run", "control.sock"), XdgPaths.GetControlSocketPath(GetRelativeEnv));
    }

    [Fact]
    public void XdgPaths_WhenSocketPathExceedsUnixLimit_FallsBackToShortTempRuntimeDir()
    {
        var veryLongRuntime = "/" + new string('a', 110);
        string? GetEnv(string key) => key switch
        {
            "HOME" => "/home/alice",
            "XDG_RUNTIME_DIR" => veryLongRuntime,
            _ => null
        };

        var socketPath = XdgPaths.GetControlSocketPath(GetEnv, tempDirectory: "/tmp", userDiscriminator: "1000");

        Assert.Equal(Path.Combine("/tmp", "mailchecker-1000", "control.sock"), socketPath);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(socketPath) <= XdgPaths.MaxUnixSocketPathUtf8Bytes);
    }

    [Fact]
    public void LinuxAutoStartEntry_EscapesSpecialChars_AndNeverEnablesHiddenOrMissingEntry()
    {
        var exec = LinuxAutoStartEntry.BuildExecValue("/home/my user/$dir/100%/mailchecker");
        Assert.Equal("\"/home/my user/\\$dir/100%%/mailchecker\" --minimized", exec);

        Assert.False(LinuxAutoStartEntry.Evaluate(null, "/usr/local/bin/mailchecker").IsEnabled);
        Assert.False(LinuxAutoStartEntry.Evaluate("", "/usr/local/bin/mailchecker").IsEnabled);

        var hiddenContent = """
            [Desktop Entry]
            Type=Application
            Name=Mail Checker
            Exec="/usr/local/bin/mailchecker" --minimized
            Hidden=true
            """;
        var hiddenPlan = LinuxAutoStartEntry.Evaluate(hiddenContent, "/usr/local/bin/mailchecker");
        Assert.False(hiddenPlan.IsEnabled);
        Assert.False(hiddenPlan.ShouldUpdate);

        var gnomeDisabled = """
            [Desktop Entry]
            Type=Application
            Name=Mail Checker
            Exec="/usr/local/bin/mailchecker" --minimized
            X-GNOME-Autostart-enabled=false
            """;
        Assert.False(LinuxAutoStartEntry.Evaluate(gnomeDisabled, "/usr/local/bin/mailchecker").IsEnabled);

        var relocatedContent = LinuxAutoStartEntry.BuildDesktopFileContent("/old/path/mailchecker");
        var movedPlan = LinuxAutoStartEntry.Evaluate(relocatedContent, "/new/path/mailchecker");
        Assert.True(movedPlan.IsEnabled);
        Assert.True(movedPlan.ShouldUpdate);
        Assert.Equal("\"/new/path/mailchecker\" --minimized", movedPlan.TargetCommand);

        var updatedDesktop = LinuxAutoStartEntry.UpdateExecLine(relocatedContent, movedPlan.TargetCommand!);
        var afterUpdate = LinuxAutoStartEntry.Evaluate(updatedDesktop, "/new/path/mailchecker");
        Assert.True(afterUpdate.IsEnabled);
        Assert.False(afterUpdate.ShouldUpdate);
    }

    [Fact]
    public void LinuxDesktopAutoStartService_CreatesUpdatesAndDeletesDesktopFile_OnlyForPrimaryInstance()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "mc_autostart_" + Guid.NewGuid().ToString("N")[..8]);
        var desktopFile = Path.Combine(tempDir, "autostart", "mailchecker.desktop");
        var exeV1 = Path.Combine(tempDir, "v1", "mailchecker");
        var exeV2 = Path.Combine(tempDir, "v2", "mailchecker");
        var exeSecondary = Path.Combine(tempDir, "downloaded", "mailchecker");

        try
        {
            var initialService = new LinuxDesktopAutoStartService(exeV1, desktopFile);
            Assert.False(initialService.IsEnabled());

            // Disabled autostart stays off on startup sync.
            var disabledSync = AutoStartSynchronizer.SyncOnStartup(initialService, isPrimaryInstance: true);
            Assert.False(disabledSync.IsEnabled);
            Assert.False(disabledSync.Updated);
            Assert.False(File.Exists(desktopFile));

            // Enable writes desktop file.
            initialService.SetEnabled(true);
            Assert.True(File.Exists(desktopFile));
            Assert.True(initialService.IsEnabled());

            // Secondary instance from a different path must never hijack the desktop entry.
            var secondaryService = new LinuxDesktopAutoStartService(exeSecondary, desktopFile);
            var secondarySync = AutoStartSynchronizer.SyncOnStartup(secondaryService, isPrimaryInstance: false);
            Assert.False(secondarySync.Updated);
            Assert.Contains(LinuxAutoStartEntry.BuildExecValue(exeV1), File.ReadAllText(desktopFile), StringComparison.Ordinal);

            // Primary instance at relocated path updates Exec= cleanly.
            var relocatedPrimary = new LinuxDesktopAutoStartService(exeV2, desktopFile);
            var primarySync = AutoStartSynchronizer.SyncOnStartup(relocatedPrimary, isPrimaryInstance: true);
            Assert.True(primarySync.IsEnabled);
            Assert.True(primarySync.Updated);
            Assert.Contains(LinuxAutoStartEntry.BuildExecValue(exeV2), File.ReadAllText(desktopFile), StringComparison.Ordinal);

            // Disabling deletes the desktop file.
            relocatedPrimary.SetEnabled(false);
            Assert.False(File.Exists(desktopFile));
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
    public void LinuxSecretServiceCredentialStore_UsesStrictSecretServiceWithoutPlaintextFallback()
    {
        var backend = new FakeSecretBackend { IsAvailable = true };
        using var store = new LinuxSecretServiceCredentialStore(backend);

        store.SavePassword("gmail-work", "alice@example.test", "app-pass-9876");

        Assert.NotNull(backend.LastAttributes);
        Assert.Equal(LinuxSecretServiceCredentialStore.ServiceAttributeValue, backend.LastAttributes![LinuxSecretServiceCredentialStore.ServiceAttributeName]);
        Assert.Equal("MailChecker:mailbox:gmail-work", backend.LastAttributes[LinuxSecretServiceCredentialStore.TargetAttributeName]);

        Assert.True(store.HasPassword("gmail-work"));
        Assert.True(store.TryGetPassword("gmail-work", out var readBack));
        Assert.Equal("app-pass-9876", readBack);

        store.DeletePassword("gmail-work");
        Assert.False(store.HasPassword("gmail-work"));
        Assert.False(store.TryGetPassword("gmail-work", out _));

        Assert.Throws<ArgumentException>(() => store.SavePassword("gmail-work", "alice@example.test", ""));

        // When Secret Service is unavailable, every mutating/read operation fails loudly with SecretStoreException (no plaintext fallback).
        backend.IsAvailable = false;
        Assert.False(store.HasPassword("gmail-work"));
        var saveEx = Assert.Throws<SecretStoreException>(() => store.SavePassword("gmail-work", "alice@example.test", "fake-password-78432"));
        Assert.DoesNotContain("fake-password-78432", saveEx.Message, StringComparison.Ordinal);
        Assert.Throws<SecretStoreException>(() => store.TryGetPassword("gmail-work", out _));
        Assert.Throws<SecretStoreException>(() => store.DeletePassword("gmail-work"));
    }

    [Fact]
    public void LinuxWebLauncher_ValidatesHttpHttpsOnly_AndFallsBackFromXdgOpenToGio()
    {
        var invoked = new List<(string Exe, string[] Args)>();
        var launcher = new LinuxWebLauncher((exe, args) =>
        {
            invoked.Add((exe, args));
            return exe == "gio";
        });

        Assert.False(launcher.TryOpen("file:///etc/passwd", out var err1));
        Assert.NotNull(err1);
        Assert.False(launcher.TryOpen("javascript:alert(1)", out _));
        Assert.Empty(invoked);

        Assert.True(launcher.TryOpen("https://mail.google.com/mail/?authuser=alice%40example.test", out var okErr));
        Assert.Null(okErr);
        Assert.Equal(2, invoked.Count);
        Assert.Equal("xdg-open", invoked[0].Exe);
        Assert.Equal("gio", invoked[1].Exe);
        Assert.Equal(new[] { "open", "https://mail.google.com/mail/?authuser=alice%40example.test" }, invoked[1].Args);
    }

    [Fact]
    public async Task UnixSingleInstanceController_HandlesActivateExitAndRejectsUnknownCommands()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "mc_ipc_" + Guid.NewGuid().ToString("N")[..8]);
        var lockPath = Path.Combine(tempDir, "instance.lock");
        var sockPath = Path.Combine(tempDir, "control.sock");

        try
        {
            // No instance running -> --exit succeeds immediately.
            Assert.Equal(
                AppExitCodes.Success,
                UnixSingleInstanceController.RequestRunningInstanceExit(lockPath, sockPath));

            var activatedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var exitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var acquired = UnixSingleInstanceController.TryAcquirePrimary(
                lockPath,
                sockPath,
                onActivate: () => activatedTcs.TrySetResult(true),
                onExit: () => exitTcs.TrySetResult(true),
                out var primary);

            Assert.True(acquired);
            Assert.NotNull(primary);

            using (primary!)
            {
                // Second instance cannot acquire primary lock.
                Assert.False(UnixSingleInstanceController.TryAcquirePrimary(
                    lockPath,
                    sockPath,
                    onActivate: () => { },
                    onExit: () => { },
                    out var secondary));
                Assert.Null(secondary);

                // Unknown and oversized commands are rejected.
                Assert.False(UnixSingleInstanceController.TrySendCommand(sockPath, "DUMP_SECRETS", TimeSpan.FromSeconds(2)));
                Assert.False(UnixSingleInstanceController.TrySendCommand(sockPath, new string('X', 200), TimeSpan.FromSeconds(2)));
                Assert.False(activatedTcs.Task.IsCompleted);
                Assert.False(exitTcs.Task.IsCompleted);

                // Secondary ACTIVATE wakes primary.
                Assert.True(UnixSingleInstanceController.TrySignalActivate(sockPath, TimeSpan.FromSeconds(2)));
                Assert.True(await activatedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3)));

                // --exit signals EXIT and waits until primary releases lock.
                var exitCodeTask = Task.Run(() =>
                    UnixSingleInstanceController.RequestRunningInstanceExit(
                        lockPath,
                        sockPath,
                        signalLookupTimeout: TimeSpan.FromSeconds(1),
                        exitWaitTimeout: TimeSpan.FromSeconds(5)));

                Assert.True(await exitTcs.Task.WaitAsync(TimeSpan.FromSeconds(3)));
                primary.Dispose();

                var exitCode = await exitCodeTask.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(AppExitCodes.Success, exitCode);
            }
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
    public void UnixSingleInstanceController_WhenLockHeldWithoutSocket_ReturnsExitSignalUnavailable()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "mc_nosock_" + Guid.NewGuid().ToString("N")[..8]);
        var lockPath = Path.Combine(tempDir, "instance.lock");
        var sockPath = Path.Combine(tempDir, "control.sock");

        try
        {
            Directory.CreateDirectory(tempDir);
            using var heldLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            var exitCode = UnixSingleInstanceController.RequestRunningInstanceExit(
                lockPath,
                sockPath,
                signalLookupTimeout: TimeSpan.FromMilliseconds(150),
                signalPollInterval: TimeSpan.FromMilliseconds(30),
                exitWaitTimeout: TimeSpan.FromMilliseconds(200));

            Assert.Equal(AppExitCodes.ExitSignalUnavailable, exitCode);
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
    public void LinuxSoundNotifier_FallsBackWhenHelperExitsNonZero_AndUsesBeepWhenAllHelpersFail()
    {
        var attempts = new List<(string Exe, string[] Args)>();
        var beepCount = 0;

        var notifier = new LinuxSoundNotifier(
            commandRunner: (exe, args) =>
            {
                attempts.Add((exe, args));
                return false;
            },
            fileExists: path => path is "/tmp/custom.wav" or "/usr/share/sounds/freedesktop/stereo/message.oga",
            beepFallback: () => beepCount++,
            systemSoundCandidates: ["/usr/share/sounds/freedesktop/stereo/message.oga"],
            runSynchronously: true);

        notifier.PlayNewMailSound("/tmp/custom.wav");

        // Custom wav tries pw-play -> paplay -> canberra-gtk-play -f -> aplay, then event sound, then system file, then beep.
        Assert.Equal(
            new[] { "pw-play", "paplay", "canberra-gtk-play", "aplay", "canberra-gtk-play", "pw-play", "paplay", "canberra-gtk-play" },
            attempts.Select(a => a.Exe).ToArray());
        Assert.Equal(1, beepCount);

        // Stops immediately once a fallback helper succeeds (exit code 0 -> returns true) without beeping.
        attempts.Clear();
        beepCount = 0;
        var succeedingNotifier = new LinuxSoundNotifier(
            commandRunner: (exe, args) =>
            {
                attempts.Add((exe, args));
                return exe == "paplay";
            },
            fileExists: path => path == "/usr/share/sounds/freedesktop/stereo/message.oga",
            beepFallback: () => beepCount++,
            systemSoundCandidates: ["/usr/share/sounds/freedesktop/stereo/message.oga"],
            runSynchronously: true);

        succeedingNotifier.PlayNewMailSound(null);

        Assert.Equal(new[] { "canberra-gtk-play", "pw-play", "paplay" }, attempts.Select(a => a.Exe).ToArray());
        Assert.Equal(0, beepCount);
    }
}
