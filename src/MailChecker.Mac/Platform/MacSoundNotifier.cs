using MailChecker.Core.Services;
using MailChecker.Mac.Native;

namespace MailChecker.Mac.Platform;

/// <summary>
/// Plays a non-blocking macOS notification sound via AppKit NSSound (custom audio file,
/// standard macOS system sound, or NSBeep fallback). Never throws or disrupts monitoring.
/// </summary>
public sealed class MacSoundNotifier : ISoundNotifier
{
    private readonly Func<string?, bool> _nativePlayer;
    private readonly Func<string, bool> _fileExists;

    public MacSoundNotifier()
        : this(PlayViaNativeSound, File.Exists)
    {
    }

    internal MacSoundNotifier(
        Func<string?, bool> nativePlayer,
        Func<string, bool> fileExists)
    {
        _nativePlayer = nativePlayer ?? throw new ArgumentNullException(nameof(nativePlayer));
        _fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));
    }

    public void PlayNewMailSound(string? customSoundPath = null)
    {
        try
        {
            var effectivePath = !string.IsNullOrWhiteSpace(customSoundPath) && _fileExists(customSoundPath)
                ? customSoundPath
                : null;
            _ = _nativePlayer(effectivePath);
        }
        catch
        {
            // Audio failures must never disrupt mail monitoring or notifications.
        }
    }

    private static bool PlayViaNativeSound(string? customSoundPath)
    {
        if (!OperatingSystem.IsMacOS() || !MacNative.IsLibraryAvailable())
        {
            return false;
        }

        return MacNative.mc_mac_sound_play(customSoundPath) != 0;
    }
}
