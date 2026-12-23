using System.Text;

namespace MailChecker.Core.Services;

/// <summary>
/// Builds, parses, and synchronizes Freedesktop XDG user autostart desktop entries
/// ($XDG_CONFIG_HOME/autostart/mailchecker.desktop).
/// </summary>
public static class LinuxAutoStartEntry
{
    public const string DefaultIconName = "mail-unread";

    public static string BuildExecValue(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));
        }

        var normalizedPath = executablePath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));
        }

        var escaped = EscapeDesktopExecArgument(normalizedPath);
        return $"\"{escaped}\" {AutoStartCommand.MinimizedArgument}";
    }

    public static string BuildDesktopFileContent(string executablePath, string? iconName = null)
    {
        var exec = BuildExecValue(executablePath);
        var resolvedIcon = string.IsNullOrWhiteSpace(iconName) ? DefaultIconName : iconName.Trim();

        var sb = new StringBuilder();
        sb.AppendLine("[Desktop Entry]");
        sb.AppendLine("Type=Application");
        sb.AppendLine("Version=1.0");
        sb.AppendLine("Name=Mail Checker");
        sb.AppendLine("Name[ru]=Почтовая чекалка");
        sb.AppendLine("GenericName=IMAP Mail Notifier");
        sb.AppendLine("Comment=Background IMAP mail checker in the system tray");
        sb.AppendLine("Comment[ru]=Фоновая проверка почтовых ящиков IMAP в системном трее");
        sb.Append("Exec=").AppendLine(exec);
        sb.Append("Icon=").AppendLine(resolvedIcon);
        sb.AppendLine("Terminal=false");
        sb.AppendLine("Categories=Network;Email;");
        sb.AppendLine("StartupNotify=false");
        sb.AppendLine("X-GNOME-Autostart-enabled=true");
        return sb.ToString();
    }

    /// <summary>
    /// Evaluates an existing autostart .desktop entry against the current executable path.
    /// Missing, hidden, or disabled entries are never turned on automatically.
    /// </summary>
    public static AutoStartSyncPlan Evaluate(string? desktopFileContent, string currentExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(desktopFileContent))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        var fields = ParseDesktopEntrySection(desktopFileContent);

        if (fields.TryGetValue("Hidden", out var hidden) &&
            string.Equals(hidden, "true", StringComparison.OrdinalIgnoreCase))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        if (fields.TryGetValue("X-GNOME-Autostart-enabled", out var gnomeEnabled) &&
            string.Equals(gnomeEnabled, "false", StringComparison.OrdinalIgnoreCase))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        if (!fields.TryGetValue("Exec", out var currentExec) || string.IsNullOrWhiteSpace(currentExec))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        var expectedExec = BuildExecValue(currentExecutablePath);
        var matches = string.Equals(currentExec.Trim(), expectedExec, StringComparison.Ordinal);

        return new AutoStartSyncPlan(
            IsEnabled: true,
            ShouldUpdate: !matches,
            TargetCommand: expectedExec);
    }

    public static string UpdateExecLine(string existingContent, string targetExecValue)
    {
        ArgumentNullException.ThrowIfNull(existingContent);
        if (string.IsNullOrWhiteSpace(targetExecValue))
        {
            throw new ArgumentException("Exec value cannot be empty.", nameof(targetExecValue));
        }

        var lines = existingContent.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var sb = new StringBuilder(existingContent.Length + 64);
        var inDesktopEntry = false;
        var updated = false;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                if (inDesktopEntry && !updated)
                {
                    sb.Append("Exec=").Append(targetExecValue).Append('\n');
                    updated = true;
                }

                inDesktopEntry = string.Equals(trimmed, "[Desktop Entry]", StringComparison.Ordinal);
                sb.Append(line);
            }
            else if (inDesktopEntry && TryParseKeyValue(line, out var key, out _) &&
                     string.Equals(key, "Exec", StringComparison.Ordinal))
            {
                if (!updated)
                {
                    sb.Append("Exec=").Append(targetExecValue);
                    updated = true;
                }
                else
                {
                    continue;
                }
            }
            else
            {
                sb.Append(line);
            }

            if (i < lines.Length - 1)
            {
                sb.Append('\n');
            }
        }

        if (!updated)
        {
            if (sb.Length > 0 && sb[^1] != '\n')
            {
                sb.Append('\n');
            }

            if (!inDesktopEntry)
            {
                sb.Append("[Desktop Entry]\n");
            }

            sb.Append("Exec=").Append(targetExecValue).Append('\n');
        }

        return sb.ToString();
    }

    private static Dictionary<string, string> ParseDesktopEntrySection(string content)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var inDesktopEntry = false;

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                inDesktopEntry = string.Equals(trimmed, "[Desktop Entry]", StringComparison.Ordinal);
                continue;
            }

            if (inDesktopEntry && TryParseKeyValue(trimmed, out var key, out var value))
            {
                result[key] = value;
            }
        }

        return result;
    }

    private static bool TryParseKeyValue(string line, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;

        var eqIndex = line.IndexOf('=');
        if (eqIndex <= 0)
        {
            return false;
        }

        key = line[..eqIndex].Trim();
        value = line[(eqIndex + 1)..].Trim();
        return key.Length > 0;
    }

    private static string EscapeDesktopExecArgument(string raw)
    {
        var sb = new StringBuilder(raw.Length + 8);
        foreach (var ch in raw)
        {
            switch (ch)
            {
                case '\\':
                    sb.Append(@"\\");
                    break;
                case '"':
                    sb.Append("\\\"");
                    break;
                case '`':
                    sb.Append("\\`");
                    break;
                case '$':
                    sb.Append("\\$");
                    break;
                case '%':
                    sb.Append("%%");
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        return sb.ToString();
    }
}
