using System.Runtime.InteropServices;
using MailChecker.Core.Imap;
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
            try
            {
                if (GtkNative.gtk_init_check(IntPtr.Zero, IntPtr.Zero) == 0)
                {
                    Console.Error.WriteLine(
                        "MailChecker requires an active graphical desktop session (X11 or Wayland). " +
                        "Check DISPLAY / WAYLAND_DISPLAY and GTK 3 runtime libraries.");
                    return 1;
                }
            }
            catch (DllNotFoundException ex)
            {
                Console.Error.WriteLine($"GTK 3 runtime library (libgtk-3.so.0) is not installed: {ex.Message}");
                return 1;
            }

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                logger.Error("Unhandled domain exception.", e.ExceptionObject as Exception);

            var settingsStore = new JsonSettingsStore(XdgPaths.GetSettingsFilePath(), logger);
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
