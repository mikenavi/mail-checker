using System.Runtime.InteropServices;
using MailChecker.Core.Imap;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using MailChecker.Mac.Native;
using MailChecker.Mac.Platform;

namespace MailChecker.Mac;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("MailChecker.Mac can only run on macOS.");
            return 1;
        }

        var launchOptions = AppCommandLine.Parse(args);
        var lockFilePath = MacPaths.GetLockFilePath();
        var controlSocketPath = MacPaths.GetControlSocketPath();

        if (launchOptions.RequestExit)
        {
            return UnixSingleInstanceController.RequestRunningInstanceExit(lockFilePath, controlSocketPath);
        }

        var logger = new RedactingFileLogger(MacPaths.GetLogFilePath());

        MacApplicationController? controller = null;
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
            if (!MacNative.IsLibraryAvailable())
            {
                Console.Error.WriteLine(
                    $"Failed to load native macOS host library ({MacNative.DylibFileName}). " +
                    "Rebuild with scripts/macos-build.sh on macOS.");
                return 1;
            }

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                logger.Error("Unhandled domain exception.", e.ExceptionObject as Exception);

            var settingsStore = new JsonSettingsStore(MacPaths.GetSettingsFilePath(), logger);
            var credentialStore = new MacKeychainCredentialStore();
            var autoStartService = new MacLaunchAgentAutoStartService();
            var webLauncher = new MacWebLauncher();
            var soundNotifier = new MacSoundNotifier();
            var imapFactory = new MailKitImapClientFactory();
            var coordinator = new MailMonitorCoordinator(
                clientFactory: imapFactory,
                credentialStore: credentialStore,
                logger: logger);

            logger.Info("Starting MailChecker (macOS).");

            using var appController = new MacApplicationController(
                settingsStore: settingsStore,
                credentialStore: credentialStore,
                autoStartService: autoStartService,
                webLauncher: webLauncher,
                soundNotifier: soundNotifier,
                coordinator: coordinator,
                logger: logger,
                startMinimized: launchOptions.StartMinimized);

            if (!appController.InitializeNativeApp())
            {
                Console.Error.WriteLine("Failed to initialize macOS AppKit host (NSApplication).");
                return 1;
            }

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

            if (Interlocked.Exchange(ref pendingExit, 0) == 1)
            {
                appController.RequestExitFromSignal("--exit");
            }
            else if (Interlocked.Exchange(ref pendingActivate, 0) == 1)
            {
                appController.RequestActivateFromIpc();
            }

            appController.RunMainLoop();

            controller = null;
            return AppExitCodes.Success;
        }
    }
}
