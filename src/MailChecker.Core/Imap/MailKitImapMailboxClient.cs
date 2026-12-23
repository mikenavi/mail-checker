using System.Net.Sockets;
using System.Security.Authentication;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace MailChecker.Core.Imap;

/// <summary>
/// Реализация IMAP TLS / IDLE клиента поверх MailKit.
/// Использует пароли приложений без OAuth, читает только статус непрочитанных (ReadOnly / STATUS UNSEEN).
/// </summary>
public sealed class MailKitImapMailboxClient : IImapMailboxClient
{
    private const int DefaultTimeoutMs = 20_000;
    private static readonly TimeSpan IdleCancelGracePeriod = TimeSpan.FromSeconds(1);

    private readonly ImapClient _client;
    private IMailFolder? _activeFolder;
    private string? _activeFolderName;

    public MailKitImapMailboxClient()
    {
        _client = new ImapClient
        {
            Timeout = DefaultTimeoutMs
        };
    }

    public bool IsConnected => _client.IsConnected && _client.IsAuthenticated;

    public bool SupportsIdle => IsConnected && _client.Capabilities.HasFlag(ImapCapabilities.Idle);

    public async Task ConnectAndAuthenticateAsync(
        MailboxConfig config,
        string password,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (string.IsNullOrEmpty(password))
        {
            throw new ImapCheckException(
                ImapErrorCode.MissingAppPassword,
                isAuthError: true);
        }

        try
        {
            var socketOptions = MapSecurityMode(config.SecurityMode, config.ImapPort);
            await _client.ConnectAsync(config.ImapHost.Trim(), config.ImapPort, socketOptions, cancellationToken)
                .ConfigureAwait(false);

            // Авторизация по паролю приложения без OAuth2.
            _client.AuthenticationMechanisms.Remove("XOAUTH2");
            _client.AuthenticationMechanisms.Remove("OAUTHBEARER");

            await _client.AuthenticateAsync(config.Username.Trim(), password, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (MailKit.Security.AuthenticationException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.AuthFailed,
                isAuthError: true,
                innerException: ex);
        }
        catch (System.Security.Authentication.AuthenticationException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.TlsError,
                isAuthError: false,
                innerException: ex);
        }
        catch (SslHandshakeException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.SslHandshakeFailed,
                isAuthError: false,
                innerException: ex);
        }
        catch (ImapCommandException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.CommandRejected,
                isAuthError: false,
                innerException: ex);
        }
        catch (ImapProtocolException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.ProtocolDisconnected,
                isAuthError: false,
                innerException: ex);
        }
        catch (SocketException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.ServerUnreachable,
                isAuthError: false,
                innerException: ex);
        }
        catch (IOException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.NetworkError,
                isAuthError: false,
                innerException: ex);
        }
        catch (TimeoutException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.NetworkError,
                isAuthError: false,
                innerException: ex);
        }
        catch (ServiceNotConnectedException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.ConnectionInterrupted,
                isAuthError: false,
                innerException: ex);
        }
    }

    public async Task<int> GetUnreadCountAsync(string folderName, CancellationToken cancellationToken)
    {
        try
        {
            var folder = await ResolveFolderAsync(folderName, cancellationToken).ConfigureAwait(false);

            // По RFC 3501 не вызываем STATUS на открытой папке: безопасно закрываем ReadOnly-сессию без expunge.
            if (folder.IsOpen)
            {
                await folder.CloseAsync(expunge: false, cancellationToken).ConfigureAwait(false);
            }

            await folder.StatusAsync(StatusItems.Unread, cancellationToken).ConfigureAwait(false);
            return Math.Max(0, folder.Unread);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FolderNotFoundException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.FolderNotFound,
                isAuthError: false,
                argument: folderName,
                innerException: ex);
        }
        catch (ImapCommandException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.FolderUnreadUnavailable,
                isAuthError: false,
                argument: folderName,
                innerException: ex);
        }
        catch (Exception ex) when (ex is ImapProtocolException or ServiceNotConnectedException or IOException or SocketException or TimeoutException)
        {
            throw new ImapCheckException(
                ImapErrorCode.ConnectionInterrupted,
                isAuthError: false,
                innerException: ex);
        }
    }

    public async Task<IdleWakeReason> IdleUntilChangedAsync(
        string folderName,
        TimeSpan maxIdleDuration,
        CancellationToken wakeToken,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (wakeToken.IsCancellationRequested)
        {
            return IdleWakeReason.ManualRefresh;
        }

        IMailFolder folder;
        try
        {
            folder = await ResolveFolderAsync(folderName, cancellationToken).ConfigureAwait(false);

            if (!folder.IsOpen)
            {
                await folder.OpenAsync(FolderAccess.ReadOnly, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FolderNotFoundException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.FolderNotFound,
                isAuthError: false,
                argument: folderName,
                innerException: ex);
        }
        catch (ImapCommandException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.CommandRejected,
                isAuthError: false,
                innerException: ex);
        }
        catch (Exception ex) when (ex is ImapProtocolException or ServiceNotConnectedException or IOException or SocketException or TimeoutException)
        {
            throw new ImapCheckException(
                ImapErrorCode.IdleInterrupted,
                isAuthError: false,
                innerException: ex);
        }

        using var doneCts = CancellationTokenSource.CreateLinkedTokenSource(wakeToken);
        doneCts.CancelAfter(maxIdleDuration);

        // On TLS streams, cancelling the operational token first can abort SslStream.ReadAsync
        // mid-frame before DONE is sent. Signal doneToken first to send DONE cleanly and only
        // cancel the operational token after a short grace period if the remote server is hung.
        using var opCts = new CancellationTokenSource();
        using var cancelRegistration = cancellationToken.Register(static state =>
        {
            var (done, op) = ((CancellationTokenSource, CancellationTokenSource))state!;
            try
            {
                done.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // IDLE already completed.
            }

            try
            {
                op.CancelAfter(IdleCancelGracePeriod);
            }
            catch (ObjectDisposedException)
            {
                // IDLE already completed.
            }
        }, (doneCts, opCts));

        var serverEventTriggered = 0;

        void SignalServerEvent()
        {
            if (Interlocked.Exchange(ref serverEventTriggered, 1) == 0)
            {
                try
                {
                    doneCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // IDLE уже завершился.
                }
            }
        }

        void OnCountChanged(object? sender, EventArgs e) => SignalServerEvent();
        void OnMessageExpunged(object? sender, MessageEventArgs e) => SignalServerEvent();
        void OnMessageFlagsChanged(object? sender, MessageFlagsChangedEventArgs e) => SignalServerEvent();

        folder.CountChanged += OnCountChanged;
        folder.MessageExpunged += OnMessageExpunged;
        folder.MessageFlagsChanged += OnMessageFlagsChanged;

        try
        {
            if (!doneCts.IsCancellationRequested)
            {
                await _client.IdleAsync(doneCts.Token, opCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Штатный выход из IDLE по doneToken.
        }
        catch (OperationCanceledException)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (ImapCommandException ex)
        {
            throw new ImapCheckException(
                ImapErrorCode.CommandRejected,
                isAuthError: false,
                innerException: ex);
        }
        catch (Exception ex) when (ex is ImapProtocolException or ServiceNotConnectedException or IOException or SocketException or TimeoutException)
        {
            throw new ImapCheckException(
                ImapErrorCode.IdleInterrupted,
                isAuthError: false,
                innerException: ex);
        }
        finally
        {
            folder.CountChanged -= OnCountChanged;
            folder.MessageExpunged -= OnMessageExpunged;
            folder.MessageFlagsChanged -= OnMessageFlagsChanged;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (Volatile.Read(ref serverEventTriggered) == 1)
        {
            return IdleWakeReason.ServerEvent;
        }

        if (wakeToken.IsCancellationRequested)
        {
            return IdleWakeReason.ManualRefresh;
        }

        return IdleWakeReason.PeriodicTimeout;
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            // Игнорируем сбой при штатном закрытии уже потерянного сокета.
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _client.DisconnectAsync(quit: false, cts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // ignore dispose disconnect failures
        }
        finally
        {
            _client.Dispose();
        }
    }

    private async Task<IMailFolder> ResolveFolderAsync(string folderName, CancellationToken cancellationToken)
    {
        var normalized = string.IsNullOrWhiteSpace(folderName) ? "INBOX" : folderName.Trim();
        if (_activeFolder is not null &&
            string.Equals(_activeFolderName, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return _activeFolder;
        }

        _activeFolder = string.Equals(normalized, "INBOX", StringComparison.OrdinalIgnoreCase)
            ? _client.Inbox
            : await _client.GetFolderAsync(normalized, cancellationToken).ConfigureAwait(false);
        _activeFolderName = normalized;
        return _activeFolder;
    }

    private static SecureSocketOptions MapSecurityMode(ImapSecurityMode mode, int port) => mode switch
    {
        ImapSecurityMode.SslOnConnect => SecureSocketOptions.SslOnConnect,
        ImapSecurityMode.StartTls => SecureSocketOptions.StartTls,
        ImapSecurityMode.Auto => port == 993 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,
        _ => SecureSocketOptions.SslOnConnect
    };
}

public sealed class MailKitImapClientFactory : IImapClientFactory
{
    public IImapMailboxClient Create() => new MailKitImapMailboxClient();
}
