using System.Net.Sockets;
using System.Text;
using MailChecker.Core.Security;

namespace MailChecker.Core.Services;

/// <summary>
/// Single-instance lock (exclusive flock file) and owner-only local Unix domain socket IPC
/// supporting only bounded ACTIVATE and EXIT commands.
/// </summary>
public sealed class UnixSingleInstanceController : IDisposable
{
    public const string ActivateCommand = "ACTIVATE";
    public const string ExitCommand = "EXIT";
    public const string OkResponse = "OK";
    public const string ErrorResponse = "ERR";
    public const int MaxCommandBytes = 64;

    private readonly string _lockFilePath;
    private readonly string _socketPath;
    private readonly FileStream _lockStream;
    private readonly Socket _listenSocket;
    private readonly Action _onActivate;
    private readonly Action _onExit;
    private readonly IAppLogger _logger;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoopTask;
    private int _disposed;

    private UnixSingleInstanceController(
        string lockFilePath,
        string socketPath,
        FileStream lockStream,
        Socket listenSocket,
        Action onActivate,
        Action onExit,
        IAppLogger logger)
    {
        _lockFilePath = lockFilePath;
        _socketPath = socketPath;
        _lockStream = lockStream;
        _listenSocket = listenSocket;
        _onActivate = onActivate;
        _onExit = onExit;
        _logger = logger;
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
    }

    public static bool TryAcquirePrimary(
        string lockFilePath,
        string socketPath,
        Action onActivate,
        Action onExit,
        out UnixSingleInstanceController? controller,
        IAppLogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);
        ArgumentNullException.ThrowIfNull(onActivate);
        ArgumentNullException.ThrowIfNull(onExit);

        controller = null;
        var resolvedLogger = logger ?? NullAppLogger.Instance;

        EnsurePrivateDirectory(Path.GetDirectoryName(lockFilePath));
        EnsurePrivateDirectory(Path.GetDirectoryName(socketPath));

        FileStream? lockStream = null;
        Socket? listenSocket = null;
        try
        {
            lockStream = new FileStream(
                lockFilePath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);

            SetOwnerOnlyFileMode(lockFilePath);
            WriteCurrentPid(lockStream);

            TryDeleteStaleSocket(socketPath);

            listenSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listenSocket.Bind(new UnixDomainSocketEndPoint(socketPath));
            SetOwnerOnlyFileMode(socketPath);
            listenSocket.Listen(backlog: 8);

            controller = new UnixSingleInstanceController(
                lockFilePath,
                socketPath,
                lockStream,
                listenSocket,
                onActivate,
                onExit,
                resolvedLogger);
            return true;
        }
        catch (IOException)
        {
            listenSocket?.Dispose();
            lockStream?.Dispose();
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            listenSocket?.Dispose();
            lockStream?.Dispose();
            return false;
        }
        catch
        {
            listenSocket?.Dispose();
            lockStream?.Dispose();
            throw;
        }
    }

    public static bool TrySignalActivate(string socketPath, TimeSpan? timeout = null) =>
        TrySendCommand(socketPath, ActivateCommand, timeout ?? TimeSpan.FromSeconds(2));

    public static bool TrySignalExit(string socketPath, TimeSpan? timeout = null) =>
        TrySendCommand(socketPath, ExitCommand, timeout ?? TimeSpan.FromSeconds(2));

    public static int RequestRunningInstanceExit(
        string lockFilePath,
        string socketPath,
        TimeSpan? signalLookupTimeout = null,
        TimeSpan? signalPollInterval = null,
        TimeSpan? exitWaitTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);

        if (!File.Exists(lockFilePath))
        {
            return AppExitCodes.Success;
        }

        return SingleInstanceExitClient.RequestExit(
            tryAcquirePrimaryLock: timeout => TryAcquireAndReleaseLock(lockFilePath, timeout),
            trySignalExit: () => TrySignalExit(socketPath, TimeSpan.FromSeconds(2)),
            signalLookupTimeout: signalLookupTimeout,
            signalPollInterval: signalPollInterval,
            exitWaitTimeout: exitWaitTimeout);
    }

    public static bool TrySendCommand(string socketPath, string command, TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(socketPath) || string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        if (!Path.Exists(socketPath))
        {
            return false;
        }

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            var timeoutMs = Math.Clamp((int)timeout.TotalMilliseconds, 100, 10_000);
            socket.ReceiveTimeout = timeoutMs;
            socket.SendTimeout = timeoutMs;
            socket.Connect(new UnixDomainSocketEndPoint(socketPath));

            var payload = Encoding.UTF8.GetBytes(command.Trim() + "\n");
            socket.Send(payload);

            var buffer = new byte[MaxCommandBytes];
            var received = socket.Receive(buffer);
            if (received <= 0)
            {
                return false;
            }

            var reply = Encoding.UTF8.GetString(buffer, 0, received).Trim();
            return string.Equals(reply, OkResponse, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket? client = null;
            try
            {
                client = await _listenSocket.AcceptAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                client?.Dispose();
                _logger.Warn($"Local IPC accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(Socket client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(2));

                var command = await ReadBoundedLineAsync(client, readCts.Token).ConfigureAwait(false);
                if (string.Equals(command, ActivateCommand, StringComparison.Ordinal))
                {
                    await SendLineAsync(client, OkResponse, readCts.Token).ConfigureAwait(false);
                    _onActivate();
                }
                else if (string.Equals(command, ExitCommand, StringComparison.Ordinal))
                {
                    await SendLineAsync(client, OkResponse, readCts.Token).ConfigureAwait(false);
                    _onExit();
                }
                else
                {
                    await SendLineAsync(client, ErrorResponse, readCts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Ignore disconnected or malformed local IPC clients.
            }
        }
    }

    private static async Task<string?> ReadBoundedLineAsync(Socket client, CancellationToken ct)
    {
        var buffer = new byte[MaxCommandBytes];
        var total = 0;

        while (total < buffer.Length)
        {
            var slice = new Memory<byte>(buffer, total, buffer.Length - total);
            var read = await client.ReceiveAsync(slice, SocketFlags.None, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            var newlineIndex = Array.IndexOf(buffer, (byte)'\n', 0, total);
            if (newlineIndex >= 0)
            {
                return Encoding.UTF8.GetString(buffer, 0, newlineIndex).Trim();
            }
        }

        if (total == 0)
        {
            return null;
        }

        // Oversized command without terminator is rejected.
        if (total >= buffer.Length && Array.IndexOf(buffer, (byte)'\n', 0, total) < 0)
        {
            return null;
        }

        return Encoding.UTF8.GetString(buffer, 0, total).Trim();
    }

    private static async Task SendLineAsync(Socket client, string line, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await client.SendAsync(bytes, SocketFlags.None, ct).ConfigureAwait(false);
    }

    private static bool TryAcquireAndReleaseLock(string lockFilePath, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + (timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);

        while (true)
        {
            if (!File.Exists(lockFilePath))
            {
                return true;
            }

            try
            {
                using var stream = new FileStream(
                    lockFilePath,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.None);
                return true;
            }
            catch (FileNotFoundException)
            {
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (IOException)
            {
                // Lock still held by the running primary instance.
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return false;
            }

            var sleepMs = (int)Math.Min(remaining.TotalMilliseconds, 50);
            if (sleepMs > 0)
            {
                Thread.Sleep(sleepMs);
            }
        }
    }

    private static void WriteCurrentPid(FileStream lockStream)
    {
        try
        {
            lockStream.SetLength(0);
            var pidBytes = Encoding.UTF8.GetBytes(Environment.ProcessId.ToString() + "\n");
            lockStream.Write(pidBytes, 0, pidBytes.Length);
            lockStream.Flush();
        }
        catch
        {
            // Lock ownership is enforced by the open file handle, not the PID text.
        }
    }

    private static void EnsurePrivateDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            try
            {
                File.SetUnixFileMode(
                    directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch
            {
                // Best-effort hardening on filesystems that support POSIX modes.
            }
        }
    }

    private static void SetOwnerOnlyFileMode(string path)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // Best-effort hardening.
            }
        }
    }

    private static void TryDeleteStaleSocket(string socketPath)
    {
        try
        {
            if (Path.Exists(socketPath))
            {
                File.Delete(socketPath);
            }
        }
        catch
        {
            // If unlink fails, Bind will report the error.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _cts.Cancel();

        try
        {
            _listenSocket.Dispose();
        }
        catch
        {
            // ignore
        }

        try
        {
            _acceptLoopTask.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch
        {
            // ignore
        }

        TryDeleteStaleSocket(_socketPath);

        try
        {
            _lockStream.Dispose();
        }
        catch
        {
            // ignore
        }

        _cts.Dispose();
    }
}
