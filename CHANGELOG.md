# Changelog

All notable changes to Mail Checker are documented in this file.

GitHub Releases use the matching version section from this file as release notes. Keep entries concise, written in English, and focused strictly on what changed in each release (`Added`, `Changed`, `Fixed`, and optional short release-specific `Notes`). Put installation instructions, runtime requirements, and asset tables in [README.md](README.md), [docs/LINUX.md](docs/LINUX.md), and [docs/MACOS.md](docs/MACOS.md).

## [Unreleased]

## [v1.4.0] - 2026-12-24

### Added
- Windows `x64` Inno Setup installer (`MailChecker-Setup-1.4.0-win-x64.exe`) bundling the self-contained `.NET 10` build, automatic Evergreen WebView2 Runtime detection and installation when missing, Start Menu and optional Desktop shortcuts, and graceful in-place upgrades via `--exit` preserving settings and Windows Credential Manager passwords.
- Linux `x86_64` `.rpm` package for Fedora, RHEL-compatible, and openSUSE distributions with automatic dependency resolution and unstripped `.NET` single-file preservation.
- Localized (EN/RU) Linux desktop startup diagnostics displaying missing system libraries and distribution-specific install commands via `zenity`, `kdialog`, `notify-send`, or `xmessage` instead of failing silently when launched from a desktop menu.
- Experimental native macOS 14+ menu bar host (`MailChecker.Mac`) and dedicated macOS DMG build/verification workflow merged into `main`.
- Automated GitHub Release notes extraction from `CHANGELOG.md` (`scripts/extract-release-notes.mjs`) for Windows/Linux and macOS release workflows.

### Changed
- Release the embedded WebView after the settings window stays hidden to the tray/menu bar for 20 seconds on Windows, Linux, and macOS (and skip creating WebView on minimized tray startup), cutting idle memory significantly while keeping background IMAP monitoring, unsaved drafts, password input, open dialogs, active operations, and pending tray commands intact.
- Applied rounded Windows 11 DWM popup corners and matching borders across all tray menus and submenus (with square border fallback on Windows 10), and aligned Linux X11 GTK tray menus with the same rounded style.
- Declared explicit GLib and GdkPixbuf dependencies in the Linux `.deb` package and added byte-for-byte binary integrity checks across all Linux packages.

## [macos-v1.3.0-exp.1] - 2026-12-24

### Added
- Experimental native macOS 14+ menu bar host (`MailChecker.Mac`) built on AppKit, `WKWebView`, `NSStatusItem`, `Security.framework` Keychain, `UNUserNotificationCenter`, `NSSound`, and LaunchAgent autostart, sharing `MailChecker.Core` and the embedded React UI.
- Self-contained drag-and-drop `.dmg` builds for Apple Silicon (`arm64`) and Intel (`x64`) with no external `.NET` or Homebrew dependencies, plus `SHA256SUMS.macos`.
- Retina origami-bird menu bar icon adapting to light and dark menu bars, with left-click mailbox list, middle-click first-unread launch, and right-click utility menu.

### Fixed
- Fixed Objective-C selector ownership for Cocoa menu copy handling and propagated `hdiutil` DMG build failures.
- Accepted `WKWebView` custom-scheme requests without an `Origin` header for the embedded settings UI.

### Notes
- Experimental prerelease based on 1.3.0. Intel (`x64`) passed unit tests and sterile DMG launch smoke tests; Apple Silicon (`arm64`) was cross-built on Intel and not launch-tested on Apple Silicon (Mach-O architecture, bundle layout, system-only library linkage, ad-hoc signature, and DMG integrity verified).
- Builds are ad-hoc signed and not Apple-notarized; see [docs/MACOS.md](https://github.com/mikenavi/mail-checker/blob/macos-v1.3.0-exp.1/docs/MACOS.md) for installation, checksum verification, and Gatekeeper notes.

## [v1.3.0] - 2026-12-24

### Added
- Per-mailbox session connection history (last 25 events) showing timestamped IMAP errors, reconnect attempts, transient IDLE drops, polling fallbacks, and recoveries.
- Temporary alert pause (**For 1 hour** or **Until 08:00** local time) with one-click **Resume alerts** in Settings and the tray menu, while background mail checking and unread counters continue.
- JSON settings backup export and full-replacement import with confirmation preview (stored passwords are excluded from backups; existing passwords are reused only when server, port, encryption, username, and folder match).
- Dedicated Settings screen (gear icon) with tray menu size selection (**Small**, **Medium**, **Large**), **Test notification** with sound, and manual **Check for updates** via GitHub Releases.
- Automated Linux `x64` `.deb` and portable `.tar.gz` packaging in the combined release workflow alongside Windows builds.

### Changed
- Published all documentation, installer help, and release notes in English.
- Improved IMAP reconnection handling, atomic settings persistence, Linux sound playback, and Linux tray menu reliability.

### Fixed
- Removed the unintended transition animation on the Settings **Back** button.

## [v1.2.0] - 2026-12-23

### Added
- Native Linux (`x64`) GTK 3 + WebKitGTK host sharing `MailChecker.Core` and the React UI, with StatusNotifierItem/DBusMenu tray support, X11 fallback, XDG paths and autostart, Freedesktop Secret Service credential storage, and `.deb` / portable `.tar.gz` packages.
- Mailbox overview screen displaying unread mailboxes with quick-open buttons, connection errors with details, and an all-caught-up state.
- Mailbox reordering via drag-and-drop and per-mailbox `⋮` menu actions (configure, check, move up/down, delete), plus double-click / `Enter` to open webmail.
- Three selectable UI themes: **Black**, **White**, and **Dark**.

### Changed
- Redesigned the origami-bird tray icon and status indicators: red bird on error, orange bottom-right dot for 1–9 unread messages, red dot for 10+, and provider icons in the tray menu.
- Made IMAP monitoring more resilient to brief drops: the first two consecutive background failures preserve the last known unread count and display **Reconnecting…** before reporting an error.

## [v1.1.0] - 2026-12-23

### Added
- Initial Windows 10/11 (`win-x64`) system tray application for monitoring multiple IMAP accounts over TLS with IMAP IDLE support and periodic polling fallback.
- Built-in presets for Gmail, Yandex Mail, Mail.ru, Rambler, and custom IMAP servers, with one-click webmail launch from the tray and customizable webmail URLs.
- Embedded WebView2 + React settings UI with English and Russian localization, connection testing, per-mailbox and global sound/notification controls, and Windows startup integration.
- Credential storage in Windows Credential Manager (never stored in `settings.json` or logs) with read-only IMAP folder checks and secret redaction in logs.
- Compact framework-dependent (`MailChecker.exe`) and standalone self-contained (`MailChecker-Standalone.exe`) single-file builds with `SHA256SUMS` and `THIRD_PARTY_NOTICES.md`.

### Changed
- Excluded mailbox names from check logs for privacy.
