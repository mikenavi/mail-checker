using MailChecker.Core.Localization;
using MailChecker.Core.Models;

namespace MailChecker.Core.Imap;

public enum IdleWakeReason
{
    ServerEvent = 0,
    ManualRefresh = 1,
    PeriodicTimeout = 2
}

/// <summary>
/// Исключение проверки IMAP с явным разделением ошибок авторизации и сетевых/серверных сбоев.
/// </summary>
public sealed class ImapCheckException : Exception
{
    public bool IsAuthError { get; }
    public ImapErrorCode? ErrorCode { get; }
    public string? ErrorArgument { get; }

    public ImapCheckException(string message, bool isAuthError = false, Exception? innerException = null)
        : base(message, innerException)
    {
        IsAuthError = isAuthError;
    }

    public ImapCheckException(
        ImapErrorCode errorCode,
        bool isAuthError = false,
        string? argument = null,
        Exception? innerException = null)
        : base(AppStrings.FormatImapError(errorCode, argument, AppLanguages.Default), innerException)
    {
        IsAuthError = isAuthError;
        ErrorCode = errorCode;
        ErrorArgument = argument;
    }

    public string FormatMessage(string? language = null) =>
        ErrorCode.HasValue
            ? AppStrings.FormatImapError(ErrorCode.Value, ErrorArgument, language)
            : Message;
}

/// <summary>
/// Абстракция одного IMAP-сеанса для ящика (подключается к MailKit в продакшене и легко подменяется в тестах).
/// </summary>
public interface IImapMailboxClient : IAsyncDisposable
{
    bool IsConnected { get; }

    bool SupportsIdle { get; }

    Task ConnectAndAuthenticateAsync(
        MailboxConfig config,
        string password,
        CancellationToken cancellationToken);

    Task<int> GetUnreadCountAsync(string folderName, CancellationToken cancellationToken);

    Task<IdleWakeReason> IdleUntilChangedAsync(
        string folderName,
        TimeSpan maxIdleDuration,
        CancellationToken wakeToken,
        CancellationToken cancellationToken);

    Task DisconnectAsync(CancellationToken cancellationToken);
}

public interface IImapClientFactory
{
    IImapMailboxClient Create();
}
