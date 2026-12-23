using System.Text;

namespace MailChecker.Core.Storage;

/// <summary>
/// XDG Base Directory Specification paths for Linux user config, state/logs, data, cache, autostart, and runtime IPC.
/// Per XDG spec, relative paths in XDG_* environment variables are ignored in favor of $HOME defaults.
/// </summary>
public static class XdgPaths
{
    public const string AppSlug = "mailchecker";
    public const string SettingsFileName = "settings.json";
    public const string LogsFolderName = "logs";
    public const string LogFileName = "mailchecker.log";
    public const string AutostartFolderName = "autostart";
    public const string DesktopEntryFileName = "mailchecker.desktop";
    public const string LockFileName = "instance.lock";
    public const string ControlSocketFileName = "control.sock";

    // Linux sockaddr_un.sun_path limit is 108 bytes including trailing NUL.
    public const int MaxUnixSocketPathUtf8Bytes = 104;

    public static string GetConfigDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null)
    {
        var configHome = ResolveXdgDirectory("XDG_CONFIG_HOME", ".config", getEnv, homeDirectory);
        return CombinePosixSafe(configHome, AppSlug);
    }

    public static string GetSettingsFilePath(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null) =>
        Path.Combine(GetConfigDirectory(getEnv, homeDirectory), SettingsFileName);

    public static string GetStateDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null)
    {
        var stateHome = ResolveXdgDirectory("XDG_STATE_HOME", Path.Combine(".local", "state"), getEnv, homeDirectory);
        return CombinePosixSafe(stateHome, AppSlug);
    }

    public static string GetLogsDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null) =>
        Path.Combine(GetStateDirectory(getEnv, homeDirectory), LogsFolderName);

    public static string GetLogFilePath(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null) =>
        Path.Combine(GetLogsDirectory(getEnv, homeDirectory), LogFileName);

    public static string GetDataDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null)
    {
        var dataHome = ResolveXdgDirectory("XDG_DATA_HOME", Path.Combine(".local", "share"), getEnv, homeDirectory);
        return CombinePosixSafe(dataHome, AppSlug);
    }

    public static string GetCacheDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null)
    {
        var cacheHome = ResolveXdgDirectory("XDG_CACHE_HOME", ".cache", getEnv, homeDirectory);
        return CombinePosixSafe(cacheHome, AppSlug);
    }

    public static string GetAutostartDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null)
    {
        var configHome = ResolveXdgDirectory("XDG_CONFIG_HOME", ".config", getEnv, homeDirectory);
        return CombinePosixSafe(configHome, AutostartFolderName);
    }

    public static string GetAutostartDesktopFilePath(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null) =>
        Path.Combine(GetAutostartDirectory(getEnv, homeDirectory), DesktopEntryFileName);

    public static string GetRuntimeDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null,
        string? tempDirectory = null,
        string? userDiscriminator = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var xdgRuntime = env("XDG_RUNTIME_DIR");
        string candidate;

        if (IsAbsoluteXdgPath(xdgRuntime))
        {
            candidate = CombinePosixSafe(xdgRuntime!.Trim(), AppSlug);
        }
        else
        {
            candidate = Path.Combine(GetStateDirectory(env, homeDirectory), "run");
        }

        var candidateSocketPath = Path.Combine(candidate, ControlSocketFileName);
        if (Encoding.UTF8.GetByteCount(candidateSocketPath) <= MaxUnixSocketPathUtf8Bytes)
        {
            return candidate;
        }

        var tempBase = !string.IsNullOrWhiteSpace(tempDirectory) ? tempDirectory.Trim() : Path.GetTempPath();
        var userTag = SanitizeDiscriminator(userDiscriminator ?? env("UID") ?? env("USER") ?? Environment.UserName);
        return Path.Combine(tempBase, $"{AppSlug}-{userTag}");
    }

    public static string GetLockFilePath(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null,
        string? tempDirectory = null,
        string? userDiscriminator = null) =>
        Path.Combine(GetRuntimeDirectory(getEnv, homeDirectory, tempDirectory, userDiscriminator), LockFileName);

    public static string GetControlSocketPath(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null,
        string? tempDirectory = null,
        string? userDiscriminator = null) =>
        Path.Combine(GetRuntimeDirectory(getEnv, homeDirectory, tempDirectory, userDiscriminator), ControlSocketFileName);

    private static string ResolveXdgDirectory(
        string envVarName,
        string homeRelativeFallback,
        Func<string, string?>? getEnv,
        string? homeDirectory)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var configured = env(envVarName);
        if (IsAbsoluteXdgPath(configured))
        {
            return configured!.Trim();
        }

        var home = ResolveHomeDirectory(env, homeDirectory);
        return Path.Combine(home, homeRelativeFallback);
    }

    private static string ResolveHomeDirectory(Func<string, string?> env, string? explicitHome)
    {
        if (!string.IsNullOrWhiteSpace(explicitHome))
        {
            return explicitHome.Trim();
        }

        var envHome = env("HOME");
        if (!string.IsNullOrWhiteSpace(envHome))
        {
            return envHome.Trim();
        }

        var specialHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(specialHome))
        {
            return specialHome;
        }

        return AppContext.BaseDirectory;
    }

    private static bool IsAbsoluteXdgPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return trimmed.StartsWith('/') || Path.IsPathFullyQualified(trimmed);
    }

    private static string CombinePosixSafe(string baseDir, string child) =>
        Path.Combine(baseDir.TrimEnd('/', '\\'), child);

    private static string SanitizeDiscriminator(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "user";
        }

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
            {
                sb.Append(ch);
            }
        }

        return sb.Length > 0 ? sb.ToString() : "user";
    }
}
