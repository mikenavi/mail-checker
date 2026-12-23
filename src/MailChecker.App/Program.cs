using MailChecker.App.Platform;
using MailChecker.Core.Imap;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;

namespace MailChecker.App;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\MailChecker_WinForms_SingleInstance_Mutex";
    private const string ActivationEventName = @"Local\MailChecker_WinForms_ActivateWindow_Event";
    private const string ExitEventName = @"Local\MailChecker_WinForms_Exit_Event";

    [STAThread]
    private static int Main(string[] args)
    {
        var launchOptions = AppCommandLine.Parse(args);
        if (launchOptions.RequestExit)
        {
            return RequestRunningInstanceExit();
        }

        var ownsSingleInstanceMutex = false;
        using var singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        try
        {
            if (createdNew)
            {
                ownsSingleInstanceMutex = true;
            }
            else
            {
                try
                {
                    ownsSingleInstanceMutex = singleInstanceMutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    ownsSingleInstanceMutex = true;
                }
            }

            if (!ownsSingleInstanceMutex)
            {
                SignalRunningInstance();
                return AppExitCodes.Success;
            }

            using var activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);
            using var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
#pragma warning disable WFO5001
            Application.SetColorMode(SystemColorMode.Dark);
#pragma warning restore WFO5001

            var settingsPath = AppPaths.GetSettingsFilePath();
            var logger = new RedactingFileLogger(AppPaths.GetLogFilePath());

            Application.ThreadException += (_, e) =>
                logger.Error("Необработанное исключение UI-потока.", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                logger.Error("Необработанное исключение домена.", e.ExceptionObject as Exception);

            var settingsStore = new JsonSettingsStore(settingsPath, logger);
            var credentialStore = new WindowsCredentialStore();
            var autoStartService = new WindowsRegistryAutoStartService();
            var webLauncher = new WindowsWebLauncher();
            var soundNotifier = new WindowsSoundNotifier();
            var imapFactory = new MailKitImapClientFactory();
            var coordinator = new MailMonitorCoordinator(
                clientFactory: imapFactory,
                credentialStore: credentialStore,
                logger: logger);

            logger.Info("Запуск Почтовой чекалки.");

            using var trayContext = new TrayApplicationContext(
                settingsStore: settingsStore,
                credentialStore: credentialStore,
                autoStartService: autoStartService,
                webLauncher: webLauncher,
                soundNotifier: soundNotifier,
                coordinator: coordinator,
                logger: logger,
                startMinimized: launchOptions.StartMinimized,
                activationEvent: activationEvent,
                exitEvent: exitEvent);

            Application.Run(trayContext);
            return AppExitCodes.Success;
        }
        finally
        {
            if (ownsSingleInstanceMutex)
            {
                try
                {
                    singleInstanceMutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Мьютекс уже освобождён.
                }
            }
        }
    }

    private static int RequestRunningInstanceExit()
    {
        Mutex? existingMutex;
        try
        {
            if (!Mutex.TryOpenExisting(SingleInstanceMutexName, out existingMutex) || existingMutex is null)
            {
                return AppExitCodes.Success;
            }
        }
        catch (UnauthorizedAccessException)
        {
            return AppExitCodes.ExitSignalUnavailable;
        }
        catch (IOException)
        {
            return AppExitCodes.ExitSignalUnavailable;
        }

        using (existingMutex)
        {
            return SingleInstanceExitClient.RequestExit(
                tryAcquirePrimaryLock: timeout => TryWaitMutexAndRelease(existingMutex, timeout),
                trySignalExit: TrySignalExitEvent);
        }
    }

    private static bool TryWaitMutexAndRelease(Mutex mutex, TimeSpan timeout)
    {
        var acquired = false;
        try
        {
            acquired = mutex.WaitOne(timeout);
            return acquired;
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
            return true;
        }
        finally
        {
            if (acquired)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Мьютекс уже освобождён.
                }
            }
        }
    }

    private static bool TrySignalExitEvent()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(ExitEventName, out var exitEvent) || exitEvent is null)
            {
                return false;
            }

            using (exitEvent)
            {
                exitEvent.Set();
                return true;
            }
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void SignalRunningInstance()
    {
        try
        {
            using var existingEvent = EventWaitHandle.OpenExisting(ActivationEventName);
            existingEvent.Set();
        }
        catch
        {
            // Основной экземпляр ещё инициализируется или завершается.
        }
    }
}
