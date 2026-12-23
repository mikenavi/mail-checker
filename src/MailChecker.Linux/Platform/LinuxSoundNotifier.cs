using System.Diagnostics;
using MailChecker.Core.Services;
using MailChecker.Linux.Native;

namespace MailChecker.Linux.Platform;

/// <summary>
/// Plays a non-blocking notification sound on Linux using standard desktop audio helpers
/// (canberra-gtk-play, pw-play, paplay, or aplay), verifying helper exit codes before stopping
/// the fallback chain, never invoking a shell, and never failing notifications.
/// </summary>
public sealed class LinuxSoundNotifier : ISoundNotifier
{
    private const int HelperTimeoutMs = 5000;

    private static readonly string[] DefaultSystemSoundCandidates =
    [
        "/usr/share/sounds/freedesktop/stereo/message-new-instant.oga",
        "/usr/share/sounds/freedesktop/stereo/message.oga",
        "/usr/share/sounds/freedesktop/stereo/bell.oga"
    ];

    private readonly Func<string, string[], bool> _commandRunner;
    private readonly Func<string, bool> _fileExists;
    private readonly Action _beepFallback;
    private readonly string[] _systemSoundCandidates;
    private readonly bool _runSynchronously;
    private int _playbackInFlight;

    public LinuxSoundNotifier()
        : this(
            RunAudioHelper,
            File.Exists,
            TriggerMainLoopBeep,
            DefaultSystemSoundCandidates,
            runSynchronously: false)
    {
    }

    internal LinuxSoundNotifier(
        Func<string, string[], bool> commandRunner,
        Func<string, bool> fileExists,
        Action beepFallback,
        string[]? systemSoundCandidates = null,
        bool runSynchronously = true)
    {
        _commandRunner = commandRunner ?? throw new ArgumentNullException(nameof(commandRunner));
        _fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));
        _beepFallback = beepFallback ?? throw new ArgumentNullException(nameof(beepFallback));
        _systemSoundCandidates = systemSoundCandidates ?? DefaultSystemSoundCandidates;
        _runSynchronously = runSynchronously;
    }

    public void PlayNewMailSound(string? customSoundPath = null)
    {
        if (Interlocked.CompareExchange(ref _playbackInFlight, 1, 0) != 0)
        {
            return;
        }

        if (_runSynchronously)
        {
            ExecutePlaybackSequence(customSoundPath);
            return;
        }

        _ = Task.Run(() => ExecutePlaybackSequence(customSoundPath));
    }

    private void ExecutePlaybackSequence(string? customSoundPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(customSoundPath) && _fileExists(customSoundPath))
            {
                if (TryPlayFile(customSoundPath))
                {
                    return;
                }
            }

            if (_commandRunner("canberra-gtk-play", ["-i", "message-new-email"]))
            {
                return;
            }

            foreach (var soundFile in _systemSoundCandidates)
            {
                if (_fileExists(soundFile) && TryPlayFile(soundFile))
                {
                    return;
                }
            }

            _beepFallback();
        }
        catch
        {
            // Audio subsystem failure must never disrupt mail monitoring or notifications.
        }
        finally
        {
            Volatile.Write(ref _playbackInFlight, 0);
        }
    }

    private bool TryPlayFile(string path)
    {
        if (_commandRunner("pw-play", [path]) ||
            _commandRunner("paplay", [path]) ||
            _commandRunner("canberra-gtk-play", ["-f", path]))
        {
            return true;
        }

        if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            return _commandRunner("aplay", ["-q", path]);
        }

        return false;
    }

    private static bool RunAudioHelper(string executable, string[] arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            // Drain stdout/stderr asynchronously so redirected pipes cannot fill and deadlock the child.
            process.OutputDataReceived += static (_, _) => { };
            process.ErrorDataReceived += static (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (!process.WaitForExit(HelperTimeoutMs))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // ignore kill race
                }

                try
                {
                    process.WaitForExit(500);
                }
                catch
                {
                    // ignore
                }

                return false;
            }

            // WaitForExit() without args flushes async stdout/stderr events before disposal.
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void TriggerMainLoopBeep()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        GLibNative.PostToMainLoop(() =>
        {
            var display = GtkNative.gdk_display_get_default();
            if (display != IntPtr.Zero)
            {
                GtkNative.gdk_display_beep(display);
            }
        });
    }
}
