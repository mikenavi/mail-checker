using System.Diagnostics;
using MailChecker.Core.Services;
using MailChecker.Linux.Native;

namespace MailChecker.Linux.Platform;

/// <summary>
/// Plays a non-blocking notification sound on Linux using standard desktop audio helpers
/// (canberra-gtk-play, pw-play, paplay, or aplay), never invoking a shell and never failing notifications.
/// </summary>
public sealed class LinuxSoundNotifier : ISoundNotifier
{
    private static readonly string[] SystemSoundCandidates =
    [
        "/usr/share/sounds/freedesktop/stereo/message-new-instant.oga",
        "/usr/share/sounds/freedesktop/stereo/message.oga",
        "/usr/share/sounds/freedesktop/stereo/bell.oga"
    ];

    public void PlayNewMailSound(string? customSoundPath = null)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(customSoundPath) && File.Exists(customSoundPath))
            {
                if (TryPlayFile(customSoundPath))
                {
                    return;
                }
            }

            if (TryStart("canberra-gtk-play", ["-i", "message-new-email"]))
            {
                return;
            }

            foreach (var soundFile in SystemSoundCandidates)
            {
                if (File.Exists(soundFile) && TryPlayFile(soundFile))
                {
                    return;
                }
            }

            if (OperatingSystem.IsLinux())
            {
                var display = GtkNative.gdk_display_get_default();
                if (display != IntPtr.Zero)
                {
                    GtkNative.gdk_display_beep(display);
                }
            }
        }
        catch
        {
            // Audio subsystem failure must never disrupt mail monitoring or notifications.
        }
    }

    private static bool TryPlayFile(string path)
    {
        if (TryStart("pw-play", [path]) ||
            TryStart("paplay", [path]) ||
            TryStart("canberra-gtk-play", ["-f", path]))
        {
            return true;
        }

        if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            return TryStart("aplay", ["-q", path]);
        }

        return false;
    }

    private static bool TryStart(string executable, string[] arguments)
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

            var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    process.WaitForExit(5000);
                }
                catch
                {
                    // ignore
                }
                finally
                {
                    process.Dispose();
                }
            });

            return true;
        }
        catch
        {
            return false;
        }
    }
}
