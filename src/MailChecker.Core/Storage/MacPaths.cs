using System.Text;

namespace MailChecker.Core.Storage;

/// <summary>
/// Canonical macOS user directories (Application Support, Logs, Caches, LaunchAgents)
/// and bounded single-instance runtime paths, with optional explicit absolute environment
/// overrides for isolated smoke tests.
/// </summary>
public static class MacPaths
{
    public const string AppFolderName = "MailChecker";
    public const string BundleIdentifier = "org.mailchecker.app";
    public const string SettingsFileName = "settings.json";
    public const string LogFileName = "mailchecker.log";
    public const string LaunchAgentFileName = "org.mailchecker.app.plist";
    public const string LockFileName = "instance.lock";
    public const string ControlSocketFileName = "control.sock";

    // macOS sockaddr_un.sun_path limit is 104 bytes including trailing NUL.
    public const int MaxUnixSocketPathUtf8Bytes = 100;

    public const string DataDirEnvVar = "MAILCHECKER_DATA_DIR";
    public const string LogDirEnvVar = "MAILCHECKER_LOG_DIR";
    public const string RuntimeDirEnvVar = "MAILCHECKER_RUNTIME_DIR";
    public const string LaunchAgentsDirEnvVar = "MAILCHECKER_LAUNCH_AGENTS_DIR";

    public static string GetApplicationSupportDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var overrideDir = env(DataDirEnvVar);
        if (IsAbsolutePath(overrideDir))
        {
            return TrimTrailingSeparators(overrideDir!);
        }

        var home = ResolveHomeDirectory(env, homeDirectory);
        return Path.Combine(home, "Library", "Application Support", AppFolderName);
    }

    public static string GetSettingsFilePath(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null) =>
        Path.Combine(GetApplicationSupportDirectory(getEnv, homeDirectory), SettingsFileName);

    public static string GetLogsDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var overrideDir = env(LogDirEnvVar);
        if (IsAbsolutePath(overrideDir))
        {
            return TrimTrailingSeparators(overrideDir!);
        }

        var home = ResolveHomeDirectory(env, homeDirectory);
        return Path.Combine(home, "Library", "Logs", AppFolderName);
    }

    public static string GetLogFilePath(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null) =>
        Path.Combine(GetLogsDirectory(getEnv, homeDirectory), LogFileName);

    public static string GetCachesDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var home = ResolveHomeDirectory(env, homeDirectory);
        return Path.Combine(home, "Library", "Caches", AppFolderName);
    }

    public static string GetLaunchAgentsDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var overrideDir = env(LaunchAgentsDirEnvVar);
        if (IsAbsolutePath(overrideDir))
        {
            return TrimTrailingSeparators(overrideDir!);
        }

        var home = ResolveHomeDirectory(env, homeDirectory);
        return Path.Combine(home, "Library", "LaunchAgents");
    }

    public static string GetLaunchAgentPlistPath(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null) =>
        Path.Combine(GetLaunchAgentsDirectory(getEnv, homeDirectory), LaunchAgentFileName);

    public static string GetRuntimeDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null,
        string? tempDirectory = null,
        string? userDiscriminator = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var overrideDir = env(RuntimeDirEnvVar);
        string candidate = IsAbsolutePath(overrideDir)
            ? TrimTrailingSeparators(overrideDir!)
            : Path.Combine(GetCachesDirectory(env, homeDirectory), "run");

        if (FitsUnixSocketLimit(candidate))
        {
            return candidate;
        }

        var userTag = SanitizeDiscriminator(userDiscriminator ?? env("UID") ?? env("USER") ?? Environment.UserName);
        var tempBase = !string.IsNullOrWhiteSpace(tempDirectory)
            ? TrimTrailingSeparators(tempDirectory)
            : TrimTrailingSeparators(Path.GetTempPath());
        var tempCandidate = Path.Combine(tempBase, $"mailchecker-{userTag}");
        if (FitsUnixSocketLimit(tempCandidate))
        {
            return tempCandidate;
        }

        return Path.Combine("/tmp", $"mailchecker-{userTag}");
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

    private static bool FitsUnixSocketLimit(string directory)
    {
        var socketPath = Path.Combine(directory, ControlSocketFileName);
        return Encoding.UTF8.GetByteCount(socketPath) <= MaxUnixSocketPathUtf8Bytes;
    }

    private static string ResolveHomeDirectory(Func<string, string?> env, string? explicitHome)
    {
        if (!string.IsNullOrWhiteSpace(explicitHome))
        {
            return TrimTrailingSeparators(explicitHome);
        }

        var envHome = env("HOME");
        if (!string.IsNullOrWhiteSpace(envHome))
        {
            return TrimTrailingSeparators(envHome);
        }

        var specialHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(specialHome))
        {
            return TrimTrailingSeparators(specialHome);
        }

        return TrimTrailingSeparators(AppContext.BaseDirectory);
    }

    private static bool IsAbsolutePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return trimmed.StartsWith('/') || Path.IsPathFullyQualified(trimmed);
    }

    private static string TrimTrailingSeparators(string path)
    {
        var trimmed = path.Trim();
        if (trimmed is "/" or "\\")
        {
            return trimmed;
        }

        return trimmed.TrimEnd('/', '\\');
    }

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
