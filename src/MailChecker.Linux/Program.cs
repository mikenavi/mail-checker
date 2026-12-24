using System.Runtime.InteropServices;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using MailChecker.Linux.Native;
using MailChecker.Linux.Platform;

namespace MailChecker.Linux;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("MailChecker.Linux can only run on Linux.");
            return 1;
        }

        var launchOptions = AppCommandLine.Parse(args);
        var lockFilePath = XdgPaths.GetLockFilePath();
        var controlSocketPath = XdgPaths.GetControlSocketPath();

        if (launchOptions.RequestExit)
        {
            return UnixSingleInstanceController.RequestRunningInstanceExit(lockFilePath, controlSocketPath);
        }

        var logger = new RedactingFileLogger(XdgPaths.GetLogFilePath());

        LinuxApplicationController? controller = null;
        var pendingActivate = 0;
        var pendingExit = 0;

        if (!UnixSingleInstanceController.TryAcquirePrimary(
            lockFilePath,
            controlSocketPath,
            onActivate: () =>
            {
                if (controller is not null)
                {
                    controller.RequestActivateFromIpc();
                }
                else
                {
                    Interlocked.Exchange(ref pendingActivate, 1);
                }
            },
            onExit: () =>
            {
                if (controller is not null)
                {
                    controller.RequestExitFromSignal("--exit");
                }
                else
                {
                    Interlocked.Exchange(ref pendingExit, 1);
                }
            },
            out var singleInstance,
            logger))
        {
            _ = UnixSingleInstanceController.TrySignalActivate(controlSocketPath);
            return AppExitCodes.Success;
        }

        using (singleInstance!)
        {
            var settingsPath = XdgPaths.GetSettingsFilePath();
            var startupLanguage = LinuxStartupDiagnostics.ResolvePreferredLanguage(settingsPath);
            var depCheck = LinuxStartupDiagnostics.CheckDependencies();
            if (depCheck.HasMissingCoreLibraries)
            {
                var distro = LinuxStartupDiagnostics.DetectDistroFamily();
                var (title, body) = LinuxStartupDiagnostics.FormatMissingLibrariesDiagnostic(depCheck, distro, startupLanguage);
                logger.Error($"Startup blocked due to missing Linux desktop libraries: {string.Join(", ", depCheck.MissingCoreLibraries)}");
                Console.Error.WriteLine($"{title}\n\n{body}");
                LinuxStartupDiagnostics.TryShowDesktopError(title, body);
                return 1;
            }

            try
            {
                if (GtkNative.gtk_init_check(IntPtr.Zero, IntPtr.Zero) == 0)
                {
                    var title = AppStrings.LinuxStartupNoDisplayTitle(startupLanguage);
                    var body = AppStrings.LinuxStartupNoDisplayBody(startupLanguage);
                    logger.Error("GTK initialization failed (no usable X11 or Wayland display).");
                    Console.Error.WriteLine(body);
                    LinuxStartupDiagnostics.TryShowDesktopError(title, body);
                    return 1;
                }
            }
            catch (DllNotFoundException ex)
            {
                var distro = LinuxStartupDiagnostics.DetectDistroFamily();
                var fallbackCheck = depCheck.HasMissingCoreLibraries
                    ? depCheck
                    : new LinuxDependencyCheckResult(
                        [GtkNative.LibGtk3],
                        depCheck.MissingOptionalLibraries);
                var (title, body) = LinuxStartupDiagnostics.FormatMissingLibrariesDiagnostic(fallbackCheck, distro, startupLanguage);
                logger.Error($"GTK 3 runtime library load failed: {ex.Message}");
                Console.Error.WriteLine($"{title}\n\n{body}\n\nDetails: {ex.Message}");
                LinuxStartupDiagnostics.TryShowDesktopError(title, body);
                return 1;
            }

            if (depCheck.MissingOptionalLibraries.Count > 0)
            {
                logger.Warn(
                    $"Optional Linux desktop libraries are missing at startup: {string.Join(", ", depCheck.MissingOptionalLibraries)}. " +
                    "Background mail checking will continue, while affected UI or keyring features will display guidance.");
            }

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                logger.Error("Unhandled domain exception.", e.ExceptionObject as Exception);

            var settingsStore = new JsonSettingsStore(settingsPath, logger);
            using var credentialStore = new LinuxSecretServiceCredentialStore();
            var autoStartService = new LinuxDesktopAutoStartService();
            var webLauncher = new LinuxWebLauncher();
            var soundNotifier = new LinuxSoundNotifier();
            var imapFactory = new MailKitImapClientFactory();
            var coordinator = new MailMonitorCoordinator(
                clientFactory: imapFactory,
                credentialStore: credentialStore,
                logger: logger);

            logger.Info("Starting MailChecker (Linux).");

            using var appController = new LinuxApplicationController(
                settingsStore: settingsStore,
                credentialStore: credentialStore,
                autoStartService: autoStartService,
                webLauncher: webLauncher,
                soundNotifier: soundNotifier,
                coordinator: coordinator,
                logger: logger,
                startMinimized: launchOptions.StartMinimized);

            controller = appController;

            using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
            {
                ctx.Cancel = true;
                appController.RequestExitFromSignal("SIGTERM");
            });

            using var sigInt = PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx =>
            {
                ctx.Cancel = true;
                appController.RequestExitFromSignal("SIGINT");
            });

            appController.Start();

            if (Interlocked.Exchange(ref pendingExit, 0) == 1)
            {
                appController.RequestExitFromSignal("--exit");
            }
            else if (Interlocked.Exchange(ref pendingActivate, 0) == 1)
            {
                appController.RequestActivateFromIpc();
            }

            GtkNative.gtk_main();

            controller = null;
            return AppExitCodes.Success;
        }
    }
}
