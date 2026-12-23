using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace MailChecker.Core.Security;

/// <summary>
/// Гарантирует отсутствие паролей и чувствительных IMAP-команд в логах и диагностических сообщениях.
/// </summary>
public sealed partial class SecretRedactor
{
    private const string RedactedPlaceholder = "[REDACTED]";
    private readonly ConcurrentDictionary<string, byte> _registeredSecrets = new(StringComparer.Ordinal);

    public void RegisterSecret(string? secret)
    {
        if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 3)
        {
            _registeredSecrets.TryAdd(secret, 0);
        }
    }

    public void UnregisterSecret(string? secret)
    {
        if (!string.IsNullOrEmpty(secret))
        {
            _registeredSecrets.TryRemove(secret, out _);
        }
    }

    public string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = RedactRegisteredSecrets(text);

        result = ImapLoginRegex().Replace(result, "$1 " + RedactedPlaceholder);
        result = ImapAuthRegex().Replace(result, "$1 " + RedactedPlaceholder);
        result = PasswordKeyValueRegex().Replace(result, "$1=" + RedactedPlaceholder);

        return result;
    }

    private string RedactRegisteredSecrets(string text)
    {
        if (_registeredSecrets.IsEmpty)
        {
            return text;
        }

        List<(int Start, int End)>? matches = null;
        foreach (var secret in _registeredSecrets.Keys)
        {
            if (string.IsNullOrEmpty(secret))
            {
                continue;
            }

            var searchIndex = 0;
            while (searchIndex < text.Length)
            {
                var found = text.IndexOf(secret, searchIndex, StringComparison.Ordinal);
                if (found < 0)
                {
                    break;
                }

                matches ??= new List<(int Start, int End)>();
                matches.Add((found, found + secret.Length));
                searchIndex = found + 1;
            }
        }

        if (matches is null || matches.Count == 0)
        {
            return text;
        }

        matches.Sort(static (a, b) =>
        {
            var cmp = a.Start.CompareTo(b.Start);
            return cmp != 0 ? cmp : a.End.CompareTo(b.End);
        });

        var sb = new StringBuilder(text.Length);
        var cursor = 0;
        var mergedStart = matches[0].Start;
        var mergedEnd = matches[0].End;

        for (var i = 1; i < matches.Count; i++)
        {
            var (start, end) = matches[i];
            if (start <= mergedEnd)
            {
                if (end > mergedEnd)
                {
                    mergedEnd = end;
                }
            }
            else
            {
                sb.Append(text, cursor, mergedStart - cursor);
                sb.Append(RedactedPlaceholder);
                cursor = mergedEnd;
                mergedStart = start;
                mergedEnd = end;
            }
        }

        sb.Append(text, cursor, mergedStart - cursor);
        sb.Append(RedactedPlaceholder);
        if (mergedEnd < text.Length)
        {
            sb.Append(text, mergedEnd, text.Length - mergedEnd);
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"(?i)\b(LOGIN\s+\S+)\s+(""[^""]*""|\S+)")]
    private static partial Regex ImapLoginRegex();

    [GeneratedRegex(@"(?i)\b(AUTHENTICATE\s+\S+)\s+(\S+)")]
    private static partial Regex ImapAuthRegex();

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|pass|secret|token)\s*[:=]\s*(""[^""]*""|'[^']*'|[^\s;,]+)")]
    private static partial Regex PasswordKeyValueRegex();
}

public interface IAppLogger
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
    void RegisterSecret(string? secret);
}

public sealed class NullAppLogger : IAppLogger
{
    public static NullAppLogger Instance { get; } = new();

    public void Info(string message) { }
    public void Warn(string message) { }
    public void Error(string message, Exception? exception = null) { }
    public void RegisterSecret(string? secret) { }
}

/// <summary>
/// Локальный файловый логгер с автоматической очисткой секретов и ограничением размера файла.
/// </summary>
public sealed class RedactingFileLogger : IAppLogger
{
    private readonly string _logFilePath;
    private readonly long _maxBytes;
    private readonly SecretRedactor _redactor;
    private readonly object _sync = new();

    public RedactingFileLogger(string logFilePath, SecretRedactor? redactor = null, long maxBytes = 512 * 1024)
    {
        _logFilePath = logFilePath ?? throw new ArgumentNullException(nameof(logFilePath));
        _redactor = redactor ?? new SecretRedactor();
        _maxBytes = Math.Max(16 * 1024, maxBytes);
    }

    public void RegisterSecret(string? secret) => _redactor.RegisterSecret(secret);

    public void Info(string message) => Write("INFO", message, null);

    public void Warn(string message) => Write("WARN", message, null);

    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        var safeMessage = _redactor.Redact(message);
        var sb = new StringBuilder();
        sb.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
          .Append(" [").Append(level).Append("] ")
          .Append(safeMessage);

        if (exception is not null)
        {
            sb.Append(" | ")
              .Append(exception.GetType().Name)
              .Append(": ")
              .Append(_redactor.Redact(exception.Message));
        }

        sb.AppendLine();

        lock (_sync)
        {
            try
            {
                var dir = Path.GetDirectoryName(_logFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                    {
                        Directory.CreateDirectory(
                            dir,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    }
                    else
                    {
                        Directory.CreateDirectory(dir);
                    }
                }

                if (File.Exists(_logFilePath))
                {
                    var info = new FileInfo(_logFilePath);
                    if (info.Length > _maxBytes)
                    {
                        var backupPath = _logFilePath + ".old";
                        File.Move(_logFilePath, backupPath, overwrite: true);
                    }
                }

                var options = new FileStreamOptions
                {
                    Mode = FileMode.Append,
                    Access = FileAccess.Write,
                    Share = FileShare.Read
                };

                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                var lineBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(sb.ToString());
                using var stream = new FileStream(_logFilePath, options);
                stream.Write(lineBytes, 0, lineBytes.Length);
            }
            catch
            {
                // Ошибка записи лога не должна нарушать фоновую работу чекалки.
            }
        }
    }
}
