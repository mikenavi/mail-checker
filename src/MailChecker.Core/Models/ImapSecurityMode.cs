namespace MailChecker.Core.Models;

/// <summary>
/// Режим TLS-шифрования IMAP-подключения.
/// </summary>
public enum ImapSecurityMode
{
    /// <summary>
    /// Немедленный TLS (IMAPS, стандартный порт 993).
    /// </summary>
    SslOnConnect = 0,

    /// <summary>
    /// Явный STARTTLS (обычно порт 143).
    /// </summary>
    StartTls = 1,

    /// <summary>
    /// TLS при подключении на порту 993, обязательный STARTTLS на остальных портах.
    /// </summary>
    Auto = 2
}
