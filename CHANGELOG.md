# Changelog

All notable changes to Mail Checker are documented in this file.

GitHub Releases use the matching version section from this file as release notes. Keep entries concise, written in English, and focused on user-visible changes (`Added`, `Changed`, `Fixed`, plus short release-specific `Notes` when needed). Put installation instructions, runtime requirements, and asset tables in [README.md](README.md), [docs/LINUX.md](docs/LINUX.md), and [docs/MACOS.md](docs/MACOS.md).

## [Unreleased]

## [v1.5.0] - 2026-12-25

### Changed
- Unified Russian app menus, dialogs, installer, and desktop entries under the **Mail Checker** name and polished localized wording.
- Standardized Windows release asset filenames with explicit version and architecture (`MailChecker-<version>-win-x64-setup.exe`, `MailChecker-<version>-win-x64-portable.exe`, `MailChecker-<version>-win-x64-net10.exe`) and aligned GitHub Release titles to `Mail Checker v<version>`.

### Fixed
- Mailbox check times, event history timestamps, tray menus/tooltips, and notification pause labels now follow the operating system's regional time format (24-hour vs 12-hour clock) regardless of the app UI language, updating live on Windows when regional settings change and honoring `LC_ALL`/`LC_TIME` on Linux.

## [v1.4.0] - 2026-12-24

### Added
- One-click Windows installer (`MailChecker-Setup-1.4.0-win-x64.exe`) with bundled .NET 10, automatic Microsoft Edge WebView2 Runtime installation when missing, Start Menu and optional Desktop shortcuts, and in-place upgrades that keep your settings and saved passwords.
- Linux `.rpm` package for Fedora, RHEL-compatible, and openSUSE distributions with automatic dependency installation.
- Localized Linux startup dialogs (English and Russian) showing exact install commands if required system libraries are missing, instead of failing silently when launched from the app menu.
- Merged the experimental macOS 14+ menu bar app into the main codebase (macOS `.dmg` builds continue to be published separately as experimental releases).

### Changed
- Greatly reduced idle memory usage in the tray: the settings WebView is no longer loaded on minimized startup and is released automatically 20 seconds after closing the window (while keeping background mail checking, unsaved drafts, open dialogs, and active operations intact).
- Updated tray menus and submenus to use rounded corners on Windows 11 and Linux.
- Improved Linux `.deb` package dependency declarations so required desktop libraries install automatically.

## [macos-v1.3.0-exp.1] - 2026-12-24

### Added
- Experimental native macOS 14+ menu bar app sharing the same IMAP monitor and settings UI as Windows and Linux, with macOS Keychain password storage, native notifications and sound, and login autostart.
- Self-contained drag-and-drop `.dmg` installers for Apple Silicon (`arm64`) and Intel (`x64`) with no external .NET or Homebrew dependencies, plus `SHA256SUMS.macos`.
- Menu bar origami-bird icon adapting to light and dark menu bars, with left-click mailbox list, middle-click first-unread launch, and right-click utility menu.

### Notes
- Experimental prerelease based on 1.3.0. Intel (`x64`) passed automated unit and DMG launch smoke tests; Apple Silicon (`arm64`) was cross-built on Intel and has not yet been launch-tested on Apple Silicon hardware.
- Builds are ad-hoc signed and not Apple-notarized; see [docs/MACOS.md](https://github.com/mikenavi/mail-checker/blob/macos-v1.3.0-exp.1/docs/MACOS.md) for installation, checksum verification, and Gatekeeper notes.

## [v1.3.0] - 2026-12-24

### Added
- Per-mailbox connection history for the current session (last 25 events), showing timestamped errors, reconnects, brief IDLE interruptions, polling fallbacks, and recoveries.
- Temporary alert pause (**For 1 hour** or **Until 08:00** local time) with one-click **Resume alerts** in Settings and the tray menu, while mail checks and unread counts keep running.
- JSON settings backup export and full-replacement import with a confirmation preview (saved passwords are excluded from backups and reused only when server, port, encryption, username, and folder match).
- Dedicated Settings screen (gear icon) with tray menu size options (**Small**, **Medium**, **Large**), **Test notification** with sound, and manual **Check for updates** via GitHub Releases.

### Changed
- Published all documentation, installer help, and release notes in English.
- Improved IMAP reconnection handling, settings saving reliability, Linux sound playback, and Linux tray menus.

### Fixed
- Removed the unintended transition animation on the Settings **Back** button.

## [v1.2.0] - 2026-12-23

### Added
- Native Linux (`x64`) support with system tray integration (plus windowed fallback), system keyring password storage, login autostart, and `.deb` / portable `.tar.gz` packages.
- Mailbox overview screen showing unread mailboxes with quick-open buttons, connection errors with details, and an all-caught-up state.
- Mailbox reordering via drag-and-drop and per-mailbox `⋮` menu actions, plus double-click or `Enter` to open webmail.
- Three UI themes: **Black**, **White**, and **Dark**.

### Changed
- Redesigned the origami-bird tray icon and unread indicators (red bird on error, orange dot for 1–9 unread, red dot for 10+) and added provider icons to the tray menu.
- Made IMAP monitoring more resilient to brief drops: the first two consecutive failures keep the previous unread count and show **Reconnecting…** before surfacing an error.

## [v1.1.0] - 2026-12-23

### Added
- Initial Windows 10/11 (`win-x64`) system tray app for monitoring multiple IMAP accounts over TLS with IMAP IDLE and periodic polling fallback.
- Built-in presets for Gmail, Yandex Mail, Mail.ru, Rambler, and custom IMAP servers, with one-click webmail opening from the tray.
- Settings window with English and Russian localization, connection testing, per-mailbox and global sound/notification controls, and Windows startup integration.
- Secure password storage in Windows Credential Manager, read-only IMAP folder checks, and redacted logs (without passwords or mailbox names).
- Compact (`MailChecker.exe`) and standalone (`MailChecker-Standalone.exe`) single-file builds with `SHA256SUMS` and `THIRD_PARTY_NOTICES.md`.
