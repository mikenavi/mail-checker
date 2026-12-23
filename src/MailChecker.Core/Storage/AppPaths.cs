namespace MailChecker.Core.Storage;

/// <summary>
/// Канонические каталоги установки программы и пользовательских данных MailChecker.
/// Исполняемый файл размещается в %LocalAppData%\Programs\MailChecker,
/// а настройки, логи и профиль WebView2 хранятся отдельно в %LocalAppData%\MailChecker.
/// </summary>
public static class AppPaths
{
    public const string AppFolderName = "MailChecker";
    public const string ProgramsFolderName = "Programs";
    public const string ExecutableFileName = "MailChecker.exe";
    public const string SettingsFileName = "settings.json";
    public const string LogsFolderName = "logs";
    public const string LogFileName = "mailchecker.log";
    public const string WebView2FolderName = "WebView2";

    public static string GetProgramDirectory(string? localAppDataPath = null, string? fallbackBaseDirectory = null)
    {
        var baseDir = ResolveBaseDirectory(localAppDataPath, fallbackBaseDirectory);
        return Path.Combine(baseDir, ProgramsFolderName, AppFolderName);
    }

    public static string GetInstalledExecutablePath(string? localAppDataPath = null, string? fallbackBaseDirectory = null) =>
        Path.Combine(GetProgramDirectory(localAppDataPath, fallbackBaseDirectory), ExecutableFileName);

    public static string GetDataDirectory(string? localAppDataPath = null, string? fallbackBaseDirectory = null)
    {
        var baseDir = ResolveBaseDirectory(localAppDataPath, fallbackBaseDirectory);
        return Path.Combine(baseDir, AppFolderName);
    }

    public static string GetSettingsFilePath(string? localAppDataPath = null, string? fallbackBaseDirectory = null) =>
        Path.Combine(GetDataDirectory(localAppDataPath, fallbackBaseDirectory), SettingsFileName);

    public static string GetLogsDirectory(string? localAppDataPath = null, string? fallbackBaseDirectory = null) =>
        Path.Combine(GetDataDirectory(localAppDataPath, fallbackBaseDirectory), LogsFolderName);

    public static string GetLogFilePath(string? localAppDataPath = null, string? fallbackBaseDirectory = null) =>
        Path.Combine(GetLogsDirectory(localAppDataPath, fallbackBaseDirectory), LogFileName);

    public static string GetWebViewUserDataDirectory(string? localAppDataPath = null, string? fallbackBaseDirectory = null) =>
        Path.Combine(GetDataDirectory(localAppDataPath, fallbackBaseDirectory), WebView2FolderName);

    private static string ResolveBaseDirectory(string? localAppDataPath, string? fallbackBaseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(localAppDataPath))
        {
            return localAppDataPath;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return localAppData;
        }

        return !string.IsNullOrWhiteSpace(fallbackBaseDirectory)
            ? fallbackBaseDirectory
            : AppContext.BaseDirectory;
    }
}
