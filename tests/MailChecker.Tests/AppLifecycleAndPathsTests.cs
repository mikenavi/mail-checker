using System.Reflection;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using MailChecker.Tests.Fakes;
using Xunit;

namespace MailChecker.Tests;

public sealed class AppLifecycleAndPathsTests
{
    [Theory]
    [InlineData(null, false, false)]
    [InlineData(new string[0], false, false)]
    [InlineData(new[] { "--minimized" }, true, false)]
    [InlineData(new[] { "/MINIMIZED" }, true, false)]
    [InlineData(new[] { "--exit" }, false, true)]
    [InlineData(new[] { "/EXIT" }, false, true)]
    [InlineData(new[] { "--minimized", "--exit" }, true, true)]
    [InlineData(new[] { "--unknown", "value" }, false, false)]
    public void AppCommandLine_Parse_RecognizesMinimizedAndExitFlags(
        string[]? args,
        bool expectedMinimized,
        bool expectedExit)
    {
        var parsed = AppCommandLine.Parse(args);
        Assert.Equal(expectedMinimized, parsed.StartMinimized);
        Assert.Equal(expectedExit, parsed.RequestExit);
    }

    [Fact]
    public void SingleInstanceExitClient_WhenNoPrimaryHoldsLock_ReturnsSuccessWithoutSignaling()
    {
        var signalCalls = 0;

        var exitCode = SingleInstanceExitClient.RequestExit(
            tryAcquirePrimaryLock: _ => true,
            trySignalExit: () =>
            {
                signalCalls++;
                return true;
            });

        Assert.Equal(AppExitCodes.Success, exitCode);
        Assert.Equal(0, signalCalls);
    }

    [Fact]
    public void SingleInstanceExitClient_SignalsRunningInstanceAndWaitsUntilLockReleased()
    {
        var signaled = false;
        TimeSpan? finalWaitTimeout = null;

        var exitCode = SingleInstanceExitClient.RequestExit(
            tryAcquirePrimaryLock: timeout =>
            {
                if (!signaled)
                {
                    return false;
                }

                finalWaitTimeout = timeout;
                return true;
            },
            trySignalExit: () =>
            {
                signaled = true;
                return true;
            },
            exitWaitTimeout: TimeSpan.FromSeconds(7));

        Assert.Equal(AppExitCodes.Success, exitCode);
        Assert.True(signaled);
        Assert.Equal(TimeSpan.FromSeconds(7), finalWaitTimeout);
    }

    [Fact]
    public void SingleInstanceExitClient_RetriesSignalLookupDuringStartup_ThenSucceeds()
    {
        var signalAttempts = 0;
        var signaled = false;
        var elapsed = TimeSpan.Zero;

        var exitCode = SingleInstanceExitClient.RequestExit(
            tryAcquirePrimaryLock: timeout =>
            {
                if (!signaled)
                {
                    elapsed += timeout;
                    return false;
                }

                return true;
            },
            trySignalExit: () =>
            {
                signalAttempts++;
                if (signalAttempts < 3)
                {
                    return false;
                }

                signaled = true;
                return true;
            },
            signalLookupTimeout: TimeSpan.FromMilliseconds(300),
            signalPollInterval: TimeSpan.FromMilliseconds(50),
            exitWaitTimeout: TimeSpan.FromSeconds(5),
            getElapsed: () => elapsed);

        Assert.Equal(AppExitCodes.Success, exitCode);
        Assert.Equal(3, signalAttempts);
        Assert.True(signaled);
    }

    [Fact]
    public void SingleInstanceExitClient_WhenLegacyInstanceHasNoExitEvent_ReturnsExitSignalUnavailable()
    {
        var elapsed = TimeSpan.Zero;
        var signalAttempts = 0;

        var exitCode = SingleInstanceExitClient.RequestExit(
            tryAcquirePrimaryLock: timeout =>
            {
                elapsed += timeout;
                return false;
            },
            trySignalExit: () =>
            {
                signalAttempts++;
                return false;
            },
            signalLookupTimeout: TimeSpan.FromMilliseconds(150),
            signalPollInterval: TimeSpan.FromMilliseconds(50),
            exitWaitTimeout: TimeSpan.FromSeconds(5),
            getElapsed: () => elapsed);

        Assert.Equal(AppExitCodes.ExitSignalUnavailable, exitCode);
        Assert.True(signalAttempts >= 2);
    }

    [Fact]
    public void SingleInstanceExitClient_WhenInstanceDoesNotExitBeforeTimeout_ReturnsExitTimedOut()
    {
        var signaled = false;

        var exitCode = SingleInstanceExitClient.RequestExit(
            tryAcquirePrimaryLock: _ => false,
            trySignalExit: () =>
            {
                signaled = true;
                return true;
            },
            exitWaitTimeout: TimeSpan.FromSeconds(2));

        Assert.True(signaled);
        Assert.Equal(AppExitCodes.ExitTimedOut, exitCode);
    }

    [Fact]
    public void AutoStartCommand_Build_QuotesExecutableAndAppendsMinimized()
    {
        var cmd = AutoStartCommand.Build(@" C:\Users\Test User\AppData\Local\Programs\MailChecker\MailChecker.exe ");
        Assert.Equal(
            "\"C:\\Users\\Test User\\AppData\\Local\\Programs\\MailChecker\\MailChecker.exe\" --minimized",
            cmd);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AutoStartCommand_Evaluate_DisabledEntryNeverBecomesEnabled(string? registryValue)
    {
        var plan = AutoStartCommand.Evaluate(
            registryValue,
            @"C:\Users\Test\AppData\Local\Programs\MailChecker\MailChecker.exe");

        Assert.False(plan.IsEnabled);
        Assert.False(plan.ShouldUpdate);
        Assert.Null(plan.TargetCommand);
    }

    [Fact]
    public void AutoStartCommand_Evaluate_RelocatedOrMalformedEnabledEntrySchedulesUpdate()
    {
        const string currentExe = @"C:\Users\Test\AppData\Local\Programs\MailChecker\MailChecker.exe";
        const string expected = "\"C:\\Users\\Test\\AppData\\Local\\Programs\\MailChecker\\MailChecker.exe\" --minimized";

        var moved = AutoStartCommand.Evaluate(
            "\"C:\\OldLocation\\MailChecker.exe\" --minimized",
            currentExe);
        Assert.True(moved.IsEnabled);
        Assert.True(moved.ShouldUpdate);
        Assert.Equal(expected, moved.TargetCommand);

        var missingMinimized = AutoStartCommand.Evaluate(
            $"\"{currentExe}\"",
            currentExe);
        Assert.True(missingMinimized.IsEnabled);
        Assert.True(missingMinimized.ShouldUpdate);
        Assert.Equal(expected, missingMinimized.TargetCommand);

        var alreadyCurrentDifferentCase = AutoStartCommand.Evaluate(
            "\"c:\\users\\test\\appdata\\local\\programs\\mailchecker\\mailchecker.exe\" --minimized",
            currentExe);
        Assert.True(alreadyCurrentDifferentCase.IsEnabled);
        Assert.False(alreadyCurrentDifferentCase.ShouldUpdate);
        Assert.Equal(expected, alreadyCurrentDifferentCase.TargetCommand);
    }

    [Fact]
    public void AutoStartSynchronizer_PrimaryUpdatesRelocatedEntry_AndLeavesDisabledEntryOff()
    {
        const string newExe = @"C:\Users\Test\AppData\Local\Programs\MailChecker\MailChecker.exe";
        var enabledOld = new InMemoryAutoStartService(
            executablePath: newExe,
            initialRegistryValue: "\"C:\\Users\\Test\\AppData\\Local\\MailChecker\\MailChecker.exe\" --minimized");

        var updatedResult = AutoStartSynchronizer.SyncOnStartup(enabledOld, isPrimaryInstance: true);
        Assert.True(updatedResult.IsEnabled);
        Assert.True(updatedResult.Updated);
        Assert.Equal($"\"{newExe}\" --minimized", enabledOld.RegistryValue);
        Assert.Equal(1, enabledOld.WriteCount);

        var secondSyncResult = AutoStartSynchronizer.SyncOnStartup(enabledOld, isPrimaryInstance: true);
        Assert.True(secondSyncResult.IsEnabled);
        Assert.False(secondSyncResult.Updated);
        Assert.Equal(1, enabledOld.WriteCount);

        var disabled = new InMemoryAutoStartService(executablePath: newExe, initialRegistryValue: null);
        var disabledResult = AutoStartSynchronizer.SyncOnStartup(disabled, isPrimaryInstance: true);
        Assert.False(disabledResult.IsEnabled);
        Assert.False(disabledResult.Updated);
        Assert.Null(disabled.RegistryValue);
        Assert.Equal(0, disabled.WriteCount);
    }

    [Fact]
    public void AutoStartSynchronizer_SecondaryInstanceNeverHijacksRegistryEntry()
    {
        const string installedEntry = "\"C:\\Users\\Test\\AppData\\Local\\Programs\\MailChecker\\MailChecker.exe\" --minimized";
        var secondaryService = new InMemoryAutoStartService(
            executablePath: @"D:\Downloads\MailChecker.exe",
            initialRegistryValue: installedEntry);

        var result = AutoStartSynchronizer.SyncOnStartup(secondaryService, isPrimaryInstance: false);

        Assert.False(result.IsEnabled);
        Assert.False(result.Updated);
        Assert.Equal(0, secondaryService.ReadCount);
        Assert.Equal(0, secondaryService.WriteCount);
        Assert.Equal(installedEntry, secondaryService.RegistryValue);
    }

    [Fact]
    public void AppPaths_SeparatesProgramAndDataDirectories_AndPreservesCredentialTargetNames()
    {
        var fakeLocalAppData = Path.Combine(Path.GetTempPath(), "MailCheckerPathTest", "LocalAppData");

        var programDir = AppPaths.GetProgramDirectory(fakeLocalAppData);
        var installedExe = AppPaths.GetInstalledExecutablePath(fakeLocalAppData);
        var dataDir = AppPaths.GetDataDirectory(fakeLocalAppData);
        var settingsFile = AppPaths.GetSettingsFilePath(fakeLocalAppData);
        var logFile = AppPaths.GetLogFilePath(fakeLocalAppData);
        var webViewDir = AppPaths.GetWebViewUserDataDirectory(fakeLocalAppData);

        Assert.Equal(Path.Combine(fakeLocalAppData, "Programs", "MailChecker"), programDir);
        Assert.Equal(Path.Combine(fakeLocalAppData, "Programs", "MailChecker", "MailChecker.exe"), installedExe);
        Assert.Equal(Path.Combine(fakeLocalAppData, "MailChecker"), dataDir);
        Assert.Equal(Path.Combine(fakeLocalAppData, "MailChecker", "settings.json"), settingsFile);
        Assert.Equal(Path.Combine(fakeLocalAppData, "MailChecker", "logs", "mailchecker.log"), logFile);
        Assert.Equal(Path.Combine(fakeLocalAppData, "MailChecker", "WebView2"), webViewDir);

        Assert.NotEqual(programDir, dataDir);
        Assert.StartsWith(dataDir, settingsFile, StringComparison.Ordinal);
        Assert.StartsWith(dataDir, logFile, StringComparison.Ordinal);
        Assert.StartsWith(dataDir, webViewDir, StringComparison.Ordinal);
        Assert.Equal("MailChecker:mailbox:gmail-work", CredentialKeyBuilder.BuildTargetName("gmail-work"));
    }

    [Fact]
    public void AssemblyVersion_IsExplicitly1_1_0()
    {
        var assembly = typeof(AppPaths).Assembly;
        Assert.Equal(new Version(1, 1, 0, 0), assembly.GetName().Version);

        var fileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        Assert.Equal("1.1.0.0", fileVersion);

        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert.Equal("1.1.0", infoVersion);
    }
}
