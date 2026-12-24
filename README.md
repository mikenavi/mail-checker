# Mail Checker for Windows and Linux (.NET 10 + WebView2 / WebKitGTK)

[![Download latest release](https://img.shields.io/badge/Download-latest%20release-2ea44f?style=for-the-badge&logo=github)](https://github.com/mikenavi/mail-checker/releases/latest)

Mail Checker monitors multiple IMAP accounts from the Windows or Linux system tray. It works with **Gmail**, **Yandex Mail**, **Mail.ru**, **Rambler**, and custom IMAP servers. Sign in with an app password and check mail even when your browser is closed.

> **Linux users:** Prebuilt `.deb` (Debian/Ubuntu `amd64`), `.rpm` (Fedora / RHEL-compatible / openSUSE `x86_64`), and portable `.tar.gz` (`linux-x64`) packages are published on [**GitHub Releases**](https://github.com/mikenavi/mail-checker/releases/latest). See the [Linux guide](docs/LINUX.md) for installation, runtime dependencies, packaging, and desktop compatibility.
>
> **macOS users (Experimental):** Self-contained Apple Silicon (`arm64`) and Intel (`x64`) `.dmg` builds are available via the dedicated experimental macOS workflow (`.github/workflows/macos.yml`). Experimental macOS builds are ad-hoc signed, **not Apple-notarized**, and require manual verification on real Mac hardware. See the [macOS Experimental guide](docs/MACOS.md) for installation, Gatekeeper/signing notes, and limitations.

## Download and Installation (Windows 10/11 and Linux x64)

Prebuilt Windows and Linux binaries are published automatically on [**GitHub Releases**](https://github.com/mikenavi/mail-checker/releases/latest) via GitHub Actions ([`.github/workflows/release.yml`](.github/workflows/release.yml)) on `v*` tags.

### What's Included in a Release

| File | Description |
| --- | --- |
| `MailChecker-Setup-<version>-win-x64.exe` | **Recommended for Windows.** One-click per-user installer bundling the self-contained .NET 10 build, automatic check and installation of official Microsoft Edge WebView2 Runtime (Evergreen) if missing, Start Menu and optional Desktop shortcuts, and graceful in-place upgrades preserving settings and saved passwords. |
| `MailChecker-Standalone.exe` | Windows portable standalone single-file build (**self-contained**, `win-x64`). Bundles the .NET 10 runtime and **does not require** installing .NET or running an installer. |
| `MailChecker.exe` | Windows compact single-file build (**framework-dependent**, `win-x64`). Requires **.NET 10 Desktop Runtime (x64)** to be installed. |
| `mailchecker_<version>_amd64.deb` | Debian / Ubuntu (`amd64`) package with a self-contained .NET 10 single-file `/usr/bin/mailchecker` binary, desktop entry, Freedesktop hicolor icons, legal notices, and declared runtime dependencies resolved automatically by `apt`. |
| `mailchecker-<version>-1.x86_64.rpm` | Fedora / RHEL-compatible / openSUSE (`x86_64`) package with an unstripped self-contained .NET 10 single-file `/usr/bin/mailchecker` binary, desktop entry, Freedesktop hicolor icons, legal notices, and declared runtime dependencies resolved automatically by `dnf` / `zypper`. |
| `mailchecker-<version>-linux-x64.tar.gz` | Portable Linux x64 archive with a self-contained .NET 10 single-file `mailchecker` binary, optional `./install-user.sh` desktop integration script, desktop entry template, icons, `README.txt`, `LICENSE`, and Linux `THIRD_PARTY_NOTICES.md`. |
| `SHA256SUMS` | Combined SHA-256 checksums for all Windows, Linux, and legal release files. |
| `THIRD_PARTY_NOTICES.md` | Full licenses and copyright notices for the Windows binaries (npm, NuGet, WebView2 SDK, and .NET 10). Each Linux package includes its own Linux-specific `THIRD_PARTY_NOTICES.md` and `LICENSE`. |
| `LICENSE` | Mail Checker license (MIT). |

### Installation and Running (Windows 10/11)

1. **Recommended — Windows Installer (`MailChecker-Setup-<version>-win-x64.exe`, no manual PowerShell):**
   - Download and run `MailChecker-Setup-1.4.0-win-x64.exe`.
   - Installs the self-contained build (with bundled .NET 10) for the current user into `%LocalAppData%\Programs\MailChecker\MailChecker.exe` and creates a Start Menu shortcut (plus an optional Desktop shortcut).
   - Automatically checks whether **Microsoft Edge WebView2 Runtime (Evergreen)** is installed; if missing, Setup downloads and installs the official Microsoft Evergreen WebView2 Runtime as part of installation.
   - **Upgrades:** Run the newer `MailChecker-Setup-<version>-win-x64.exe` directly. Setup gracefully stops a running Mail Checker instance via `--exit` (never force-killing), updates `%LocalAppData%\Programs\MailChecker\MailChecker.exe`, updates an already-enabled autostart path, and preserves all settings in `%LocalAppData%\MailChecker` and app passwords in Windows Credential Manager (`MailChecker:mailbox:*`). There is no background auto-updater on startup; use **Check for updates** in Settings whenever you want to check for a newer release.
2. **Portable or compact direct launch (no installer):**
   - Download `MailChecker-Standalone.exe` (self-contained, bundles .NET 10) or `MailChecker.exe` (compact, requires **.NET 10 Desktop Runtime x64**).
   - Both executables are portable and filename-independent (`MailChecker-Standalone.exe` works out of the box under its own filename or renamed to `MailChecker.exe`).
   - When startup launch is enabled, `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MailChecker` records the actual path of the running executable with `--minimized`. If you move the executable and launch the primary instance from the new path, an already enabled autostart entry updates automatically.
   - **Manual updates (portable/compact):** close the running Mail Checker instance via tray → **Exit** (or run `--exit`), then replace the EXE. Data in `%LocalAppData%\MailChecker` and app passwords in Windows Credential Manager are preserved.
3. **Developer script installation from source** (optional, when cloning the repository):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -SourceExe .\MailChecker-Standalone.exe
   ```

### Installation and Running (Linux x64)

- **Debian / Ubuntu (`amd64` `.deb` package — recommended on Debian-based distros):**
  ```bash
  sudo apt install ./mailchecker_1.4.0_amd64.deb
  ```
  `apt` automatically installs the required desktop runtime libraries (GLib, GdkPixbuf, GTK 3, WebKit2GTK 4.1 or 4.0, `libsecret-1-0`, OpenSSL, CA certificates, and `xdg-utils`). Launch **Mail Checker** from your application menu or run `mailchecker`.
- **Fedora / RHEL-compatible / openSUSE (`x86_64` `.rpm` package — recommended on RPM distros):**
  ```bash
  # Fedora / RHEL / AlmaLinux / Rocky Linux:
  sudo dnf install ./mailchecker-1.4.0-1.x86_64.rpm

  # openSUSE:
  sudo zypper install ./mailchecker-1.4.0-1.x86_64.rpm
  ```
  `dnf` / `zypper` automatically resolves GTK 3, WebKit2GTK, `libsecret`, OpenSSL, CA certificates, and `xdg-utils` via shared-library and package dependencies. The single-file binary is packaged unstripped and verified byte-for-byte.
- **Portable archive (`.tar.gz`, any x64 Linux distribution):**
  ```bash
  tar -xzf mailchecker-1.4.0-linux-x64.tar.gz
  cd mailchecker-1.4.0-linux-x64
  ./mailchecker
  ```
  To add an application menu entry, Freedesktop icons, and `~/.local/bin/mailchecker` symlink for the current user, run `./install-user.sh` (or `./install-user.sh --uninstall` to remove it later without touching settings or passwords). If launched from a desktop menu with missing system libraries, Mail Checker displays a localized desktop diagnostic dialog/notification with exact install commands instead of failing silently.
- Settings and logs are stored in XDG paths (`~/.config/mailchecker` and `~/.local/state/mailchecker`), and app passwords are stored only in Freedesktop Secret Service (`libsecret-1`, such as GNOME Keyring or KWallet) with no plaintext fallback. See [docs/LINUX.md](docs/LINUX.md) for distribution package names and desktop tray behavior.

### Verifying Checksums (`SHA256SUMS`)

Before running, verify the integrity of the downloaded file against `SHA256SUMS`:

- **Windows (PowerShell):**
  ```powershell
  Get-FileHash .\MailChecker-Setup-1.4.0-win-x64.exe -Algorithm SHA256
  # or for portable / compact builds:
  Get-FileHash .\MailChecker-Standalone.exe -Algorithm SHA256
  Get-FileHash .\MailChecker.exe -Algorithm SHA256
  ```
- **Linux:**
  ```bash
  sha256sum -c --ignore-missing SHA256SUMS
  ```

### Microsoft Edge WebView2 Runtime

On **Windows 11** and most up-to-date **Windows 10** systems, the Evergreen WebView2 Runtime is already preinstalled. When you install via **`MailChecker-Setup-<version>-win-x64.exe`**, Setup checks for the official Evergreen WebView2 Runtime automatically and installs it during setup if it is missing. The portable/compact standalone EXEs (`MailChecker-Standalone.exe` and `MailChecker.exe`) embed only `WebView2Loader.dll`; if WebView2 Runtime is missing when running them directly, background mail checking and the system tray continue working, and opening the settings window displays a fallback screen with a link to the official Microsoft download.

### Unsigned Executables and Windows SmartScreen

Release Windows installers and executables (`MailChecker-Setup-<version>-win-x64.exe`, `MailChecker-Standalone.exe`, and `MailChecker.exe`) are **not digitally signed (Authenticode)**, so Windows Defender SmartScreen may display a *"Windows protected your PC"* warning on first launch.

- Release files are built automatically in GitHub Actions from this repository's source code; verify them with `SHA256SUMS` or build locally from source using the instructions below.

## Features

- **System tray integration (`NotifyIcon`)**:
  - Transparent origami-bird icon with no overlaid numbers: white in the normal state and red on error; a bottom-right dot indicates unread mail (orange for 1–9, red for 10+, hidden at 0) independently of errors.
  - Compact tooltip on the tray icon showing an overall summary, active temporary pause status, and mailboxes with unread messages.
  - Left-clicking immediately opens the mailbox list with unread counts (without hover tooltips on list items). Clicking again closes the list. Select a mailbox to open it in your browser.
  - Middle-clicking (pressing the scroll wheel) opens the first mailbox in order that has unread messages and a webmail URL. If none matches, it opens the mailbox list.
  - Right-clicking opens the utility menu. The settings window is accessible via **Manage mailboxes…**, alongside language selection. Choose **Tray menu size** in Settings (Small by default, Medium, or Large).
  - Manual refresh (**Check now**), quick toggles for sound and notifications, temporary **Pause alerts** (**For 1 hour** or **Until 08:00**) with one-click **Resume alerts**, Windows startup configuration, and clean shutdown (including graceful exit via `--exit`).
- **Settings backup** in Settings (gear in the upper-right corner):
  - Export saves a portable JSON file with mailbox order, connection settings, webmail links and global preferences. It includes email addresses and URLs in plain text. Keep it private. Stored app passwords and machine-specific sound paths are excluded.
  - Import a file created with **Export**. Review the counts and startup setting before choosing **Replace all**. This replaces the entire list and removes stored credentials for mailboxes that are no longer present. Cancel leaves everything unchanged.
  - Existing passwords are reused only when the server, port, encryption, username and folder match. For each mailbox without a saved password, enter its app password and turn on background checking in the mailbox editor.
- **Low-memory background tray operation and WebView lifecycle**:
  - When starting minimized to the tray (or when mailboxes are already configured), the embedded WebView is not created until you open the settings window.
  - When you close the settings window to the tray (or macOS menu bar), the embedded WebView (WebView2 / WebKitGTK / WKWebView) is released automatically after a 20-second idle delay and lazily recreated on next open — freeing renderer/GPU memory while background IMAP monitoring, tray updates, notifications, and session history continue uninterrupted.
  - Unsaved mailbox drafts, password input, open confirmation/file dialogs, active operations (saving, testing connection, update checks, backup import/export), and pending tray commands automatically defer release so nothing is lost and secrets are never written to disk.
- **Distribution (`v1.4.0`) and separation of app and data**:
  - Windows offers a one-click Inno Setup installer (`MailChecker-Setup-<version>-win-x64.exe`, self-contained with automatic WebView2 check/install), plus portable self-contained `MailChecker-Standalone.exe` and compact framework-dependent `MailChecker.exe` — with no background auto-updater on startup.
  - The canonical installation path is `%LocalAppData%\Programs\MailChecker\MailChecker.exe` (while `MailChecker-Standalone.exe` can also be run directly under its own filename), and user data remains separate in `%LocalAppData%\MailChecker` (`settings.json`, `logs\mailchecker.log`, `WebView2\`) and **Windows Credential Manager** (`MailChecker:mailbox:<id>`).
  - When moving the EXE, an already enabled autostart entry at `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MailChecker` is automatically updated by the primary instance to the current path with `--minimized`; a disabled autostart setting is never enabled automatically, and a secondary instance cannot hijack the registry entry.
- **Three settings themes (WebView2 + React + shadcn/ui) and full localization (EN / RU)**:
  - In the **Theme** selector next to the language picker and in the tray menu, choose **Black** (default), **White**, or **Dark** (warm gray background). The selection persists across restarts.
  - Supports two languages: **English** (default, including legacy `settings.json` files without a `language` field) and **Russian**.
  - Instant language switching without restarting from the Settings screen (gear in the upper-right corner) or in the tray utility menu, fully synchronizing WebView2, the window title, fallback screen, tray, notifications, validation, and active IMAP statuses/errors. Custom mailbox names are never translated.
  - Modern interface built with `shadcn/ui` components and `lucide-react` icons that works cleanly even in a compact `800×540` window: opening the window shows a concise mail overview (unread mailboxes with quick-open buttons, errors with details and last check time, or a calm all-caught-up state when there is no new mail). Clicking a mailbox row, choosing **Settings**, or clicking **Add mailbox** opens the editor with unsaved-changes protection; double-clicking a row or pressing `Enter` opens webmail; each mailbox has a `⋮` menu (configure, check, move up/down, delete), and mailboxes can be reordered by drag-and-drop or through the menu.
  - Dark native window frame and title bar via Windows DWM.
  - The frontend is embedded in the binary as an `EmbeddedResource` and served directly through `WebResourceRequested` on a virtual HTTPS origin without starting a local HTTP server.
- **Background IMAP TLS monitoring without a browser**:
  - Supports **IMAP IDLE** (instant updates as messages arrive or are read) with periodic fallback polling and automatic reconnection with exponential backoff.
  - On the first two consecutive failed background checks, the last known unread count is preserved and **Reconnecting…** is shown. After the third consecutive failure, an error is displayed. Sign-in errors and manual connection test results appear immediately.
  - Complete mailbox isolation: a network or authentication error in one account does not affect checking the others.
  - **Per-mailbox connection history**: open the **History** tab inside any mailbox's panel (or via the mailbox `⋮` menu and overview error items) to inspect timestamped errors, reconnect attempts, transient IDLE drops that cleared automatically, polling fallbacks, and recoveries. History is bounded in memory for the current session only, never writes extra files to disk, and never exposes secrets.
  - Safe unread count retrieval (`STATUS UNSEEN` / `ReadOnly`) without altering message flags.
- **Multiple Gmail, Yandex, Mail.ru, and custom IMAP accounts at once**:
  - Built-in server presets (`imap.gmail.com`, `imap.yandex.ru`, `imap.mail.ru`, `imap.rambler.ru`, **Other IMAP**) with automatic numbering for new accounts.
  - Customizable webmail URL per mailbox (**From login** inserts `?authuser=...` for Gmail and `?x-email=...` for Mail.ru).
  - Test the connection directly in the mailbox editor before saving.
- **Notifications, temporary pause, and testing**:
  - Windows system notifications and sound alerts trigger only when the unread count **increases** (no false spikes on first launch or after temporary network drops).
  - Clicking a notification opens the corresponding mailbox in the system browser.
  - Mute notifications per mailbox or globally, or use **Temporary pause** from the tray menu or Settings to pause sound and system notifications **for 1 hour** or **until the next 08:00 local time** with one-click early resume. Temporary pause preserves your channel and per-mailbox preferences, survives app restarts, continues IMAP monitoring and unread counters, and avoids any burst of old alerts when resuming.
  - Use **Test notification** in Settings to immediately send a test system notification with sound via the native platform services without waiting for mail or changing any settings or unread counters.
- **Manual update check**:
  - From Settings (**Updates**), click **Check for updates** to query public GitHub Releases (`mikenavi/mail-checker`) on demand and compare your current version with the latest stable release.
  - No mailbox data is sent, nothing is downloaded or installed automatically, and **Open release** only launches trusted `https://github.com/mikenavi/mail-checker/releases...` URLs in your system browser.
- **Security**:
  - App passwords are stored **only** in **Windows Credential Manager** (`MailChecker:mailbox:<id>`) and are never sent back to the WebView2 UI; changing the username or IMAP host does not reuse the previously stored password.
  - `%LocalAppData%\MailChecker\settings.json` stores only non-secret settings (structurally without a password field).
  - Local logs in `%LocalAppData%\MailChecker\logs\mailchecker.log` scrub secrets and authorization commands through `SecretRedactor`.
  - WebView2 enforces a strict CSP and blocks external network requests, navigation, popups, downloads, permissions, and host objects; IPC origin is validated; autofill and password autosave are disabled; the WebView2 profile is isolated in `%LocalAppData%\MailChecker\WebView2`.
  - Opening webmail allows only valid `http://` and `https://` URLs (validated by `WebUrlValidator`) and opens them exclusively in the system browser.

## Project Structure

See the [development guide](docs/DEVELOPMENT.md) for a first build, focused tests, safe smoke checks and release steps.

```text
.github/
  workflows/ci.yml                      # GitHub Actions: Linux and Windows solution build, web build, tests, and script syntax checks
  workflows/macos.yml                   # GitHub Actions: experimental macOS arm64 + x64 builds, tests, sterile DMG smoke checks, and optional experimental publication
  workflows/release.yml                 # GitHub Actions: build, test, package, and publish Windows + Linux releases on v* tags
CHANGELOG.md                            # Release changelog (source of truth for GitHub Release notes)
MailChecker.sln
Directory.Build.props                   # Shared build settings and explicit version 1.4.0
packaging/
  windows/MailChecker.iss               # Inno Setup 6 installer definition (self-contained + Evergreen WebView2 check/install)
scripts/
  export-linux-icons.mjs                # Exports deterministic Freedesktop hicolor SVG + PNG icons from checked-in assets
  export-macos-icns.mjs                 # Exports deterministic macOS MailChecker.icns (16..1024 px) from checked-in assets
  extract-release-notes.mjs             # Extracts concise GitHub Release notes for a tag from CHANGELOG.md
  generate-third-party-notices.mjs      # Generates release THIRD_PARTY_NOTICES.md from restored Windows, Linux, or macOS packages
  install.ps1                           # Installs/updates single EXE in %LocalAppData%\Programs\MailChecker
  linux-build.sh                        # Reproducible build, dependency check, and run script for Linux x64
  linux-package.sh                      # Reproducible Linux x64 portable .tar.gz, Debian/Ubuntu .deb, and Fedora/RPM .rpm packager
  macos-build.sh                        # Reproducible self-contained macOS .app bundle builder and signer (arm64 / x64)
  macos-package.sh                      # Reproducible macOS DMG packager with sterile packaged-.app smoke verification
  windows-package.ps1                   # Builds and optionally smoke-tests the Windows Inno Setup installer (MailChecker-Setup)
docs/
  DEVELOPMENT.md                        # First build, focused checks, safe smoke checks, and release guide
  LINUX.md                              # Prebuilt Linux packages, dependencies, build/packaging steps, tray behavior, and limitations
  MACOS.md                              # Experimental macOS Apple Silicon & Intel guide, DMG installation, signing/notarization caveats, and manual verification checklist
src/
  MailChecker.Core/                     # Cross-platform core logic (net10.0)
    Imap/                               # MailKit IMAP TLS/IDLE client and worker coordinator
    Localization/                       # Languages (EN default / RU), IMAP error codes, and localized C# strings
    Models/                             # Mailbox config (no passwords), settings (language, trayMenuSize, etc.), state snapshots
    Presets/                            # Gmail, Yandex, Mail.ru, Rambler, and Other IMAP presets (EN/RU)
    Security/                           # Credential store interface, SecretRedactor, WebUrlValidator
    Services/                           # Notification/delta engine, pause schedule, manual update checker, backoff, --exit, autostart (Windows/XDG/LaunchAgent), local Unix IPC
    Storage/                            # Canonical paths (AppPaths for Windows, XdgPaths for Linux, MacPaths for macOS), atomic JSON store
    WebView/                            # Shared WebViewBridge IPC and EmbeddedWebAssets resource serving
  MailChecker.Web/                      # Shared settings frontend (React + TypeScript + Vite + Tailwind v4 + shadcn/ui)
    src/components/                     # Header, empty state, mail overview, mailbox list, editor, connection history, settings screen, delete dialog
    src/components/ui/                  # Genuine shadcn/ui components (Radix + Tailwind v4)
    src/lib/                            # i18n dictionaries and context (EN/RU, Windows/Linux/macOS), IPC types, WebView2/WebKit bridge, presets
  MailChecker.App/                      # Windows system tray host and thin WebView2 window (net10.0-windows)
    Assets/MailChecker.ico              # Static multi-size EXE and window icon (16..256 px)
    Platform/                           # Windows Credential Manager (advapi32), HKCU Run registry, browser launcher, sound
    UI/                                 # Thin WebView2 MainForm, icons, and dark tray UI
    TrayApplicationContext.cs
    Program.cs
  MailChecker.Linux/                    # Linux host: GTK 3 + WebKitGTK, SNI/DBusMenu + X11 fallback, Secret Service (net10.0)
    Native/                             # Minimal P/Invoke layer for GLib/GIO/GDBus, GTK 3, WebKit2GTK (4.1/4.0), libsecret-1
    Platform/                           # Secret Service (no plaintext fallback), XDG autostart, xdg-open, sound, D-Bus notifications
    UI/                                 # GTK+WebKitGTK window, SNI/DBusMenu, GTK popups/GtkStatusIcon, icon renderer
    LinuxApplicationController.cs
    Program.cs
  MailChecker.Mac/                      # Experimental macOS host: AppKit + WKWebView, NSStatusItem, Keychain (net10.0, no Mac workload required on Win/Linux)
    Assets/entitlements.plist           # Hardened Runtime entitlements for optional Developer ID signing
    Native/                             # Thin ARC Objective-C AppKit/WKWebView/Security/UserNotifications shim + C# P/Invoke wrapper
    Platform/                           # Security.framework Keychain (no plaintext fallback), LaunchAgent autostart, NSWorkspace launcher, NSSound, UserNotifications
    UI/                                 # NSWindow + WKWebView window, Retina menu bar bird renderer, menu bar model
    MacApplicationController.cs
    Program.cs
tests/
  MailChecker.Tests/                    # Automated tests for core logic, WebViewBridge, Linux, and macOS components using synthetic data (net10.0, xUnit)
```

## Building, Testing, and Publishing

Requires **.NET 10 SDK** and **Node.js 22+** (when using `mise`, run Node commands via `mise exec -- ...`).

### 1. Install Dependencies and Build the Frontend (`src/MailChecker.Web`)

Before building `MailChecker.App`, build the frontend so that `src/MailChecker.Web/dist` is embedded into `MailChecker.exe` as an `EmbeddedResource`:

```bash
cd src/MailChecker.Web
mise exec -- npm ci
mise exec -- npm run typecheck
mise exec -- npm run build
cd ../..
```

*(If `package-lock.json` has not been locked yet or dependencies are being updated, use `mise exec -- npm install` instead of `npm ci`. In environments without `mise`, run `npm` directly.)*

### 2. Run Core Logic Tests (Windows and Linux)

Tests run entirely on synthetic data: they never connect to real servers, modify the Windows registry, or prompt for passwords.

```bash
dotnet test MailChecker.sln
```

### 3. Build the Solution

```bash
dotnet build MailChecker.sln -c Release
```

*(`MailChecker.App.csproj` sets `EnableWindowsTargeting=true`, so the build can be verified even on Linux; running the Windows GUI application itself requires Windows 10/11.)*

### 4. Publish Single-File `.exe` Binaries for Windows (x64) and Release `THIRD_PARTY_NOTICES.md`

- **Compact framework-dependent `MailChecker.exe`** (requires **.NET 10 Desktop Runtime**; `WebView2Loader.dll` is bundled inside via `IncludeNativeLibrariesForSelfExtract=true`):

```bash
dotnet publish src/MailChecker.App/MailChecker.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o publish/framework-dependent
```

- **Standalone self-contained `MailChecker-Standalone.exe`** (bundles .NET 10 and requires no separate .NET installation; rename the published executable to `MailChecker-Standalone.exe`):

```bash
dotnet publish src/MailChecker.App/MailChecker.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish/self-contained
```

- **Generate the release `THIRD_PARTY_NOTICES.md`** from locally restored packages (npm, NuGet, WebView2 SDK, and .NET 10 host/runtime packs, including transitive dependencies):

```bash
node scripts/generate-third-party-notices.mjs --output publish/release/THIRD_PARTY_NOTICES.md --rid win-x64
```

- **Build the Windows x64 Inno Setup installer** (requires Inno Setup 6 `ISCC.exe`, self-contained `MailChecker-Standalone.exe`, and generated `THIRD_PARTY_NOTICES.md`):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\windows-package.ps1
```

*(In GitHub Actions, pushing a `v*` tag such as `v1.4.0` triggers [`.github/workflows/release.yml`](.github/workflows/release.yml), which validates version metadata and `CHANGELOG.md`, builds the Web frontend and runs `.NET 10` tests on both Windows and Linux, publishes and smoke-tests `MailChecker-Setup-<version>-win-x64.exe`, `MailChecker-Standalone.exe`, and `MailChecker.exe`, builds and verifies Linux `.tar.gz`, `.deb`, and `.rpm` via `scripts/linux-package.sh`, generates `THIRD_PARTY_NOTICES.md` and combined `SHA256SUMS`, extracts release notes from `CHANGELOG.md` via `scripts/extract-release-notes.mjs`, and publishes all release assets to GitHub Releases. Running the workflow manually via `workflow_dispatch` uploads the full combined release bundle as a dry-run artifact without creating a GitHub Release.)*

### 5. Installing and Updating on Windows (Current User)

Application binaries and user data are kept separate:

- **Application**: `%LocalAppData%\Programs\MailChecker\MailChecker.exe`
- **User data (preserved across updates)**: `%LocalAppData%\MailChecker` (`settings.json`, `logs\mailchecker.log`, `WebView2\`)
- **App passwords (preserved across updates)**: Windows Credential Manager (`MailChecker:mailbox:<id>`)

The executable and installation script are not digitally signed. Review the script source before running and use your own build when preferred.

To install or update a single EXE in Windows PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

Additional parameters:

- `-SourceExe <path>` — specify a particular `MailChecker.exe` or `MailChecker-Standalone.exe` (by default, the script searches `publish\MailChecker.exe`, `publish\release\MailChecker.exe`, `publish\framework-dependent\MailChecker.exe`, etc.).
- `-NoLaunch` — install or update the file without automatically launching it afterward.
- `-NonInteractive` — do not wait for user input if an older running process must be closed manually (returns exit code `1` without modifying files).

How the script handles updates safely:

1. If a running Mail Checker instance (including `MailChecker-Standalone.exe` or a renamed copy) supports `--exit`, the script sends a graceful shutdown request and waits for the process to exit and release its single-instance mutex.
2. If an older version without `--exit` is running (exit code `2`) or the process does not exit in time, the script **does not force-kill the process and does not overwrite the running EXE** — it asks you to close the app manually from the tray (**Exit**) and continues only once the process has stopped.
3. The executable is replaced via a temporary file in `%LocalAppData%\Programs\MailChecker` with rollback on failure.
4. If autostart in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MailChecker` was already enabled, the path is updated to `%LocalAppData%\Programs\MailChecker\MailChecker.exe` with `--minimized`; a disabled autostart setting is never turned on.

### 6. Building, Packaging, and Running on Linux (`linux-x64`)

See [docs/LINUX.md](docs/LINUX.md) for prebuilt packages, system libraries, XDG paths, Secret Service setup, and tray behavior across Linux desktop environments.

Dependency check and reproducible build:

```bash
./scripts/linux-build.sh --check-deps
./scripts/linux-build.sh
```

Build reproducible Linux release packages (`.tar.gz` portable archive, Debian/Ubuntu `amd64` `.deb`, and Fedora/RHEL/openSUSE `x86_64` `.rpm`, including notices, icons, desktop integration, byte-for-byte integrity verification, and checksums; also runnable locally on WSL):

```bash
./scripts/linux-package.sh
```

Run after building (or install for the current user in `~/.local/bin/mailchecker`):

```bash
./scripts/linux-build.sh --skip-web --run
./scripts/linux-build.sh --install-user
```

### 7. Building and Packaging on macOS (Experimental — Apple Silicon `arm64` and Intel `x64`)

See [docs/MACOS.md](docs/MACOS.md) for experimental DMG installation, signing/notarization caveats, macOS paths, Keychain storage, and required manual verification checks.

```bash
./scripts/macos-build.sh --check-deps
./scripts/macos-package.sh --arch arm64
./scripts/macos-package.sh --arch x64
```

### 8. Command-Line Arguments

- `--minimized` (or `/minimized`) — start minimized to the system tray (used by the Windows startup entry).
- `--exit` (or `/exit`) — gracefully shut down an already running instance via the shutdown event and `ExitApplication()`, waiting for the single-instance mutex to be released. If no instance is running, no UI is opened.
  - Exit code `0` — the running instance exited cleanly (or no instance was running).
  - Exit code `1` — the exit signal was sent, but the process did not finish within the timeout.
  - Exit code `2` — a running instance was detected, but the shutdown event is unavailable (for example, an older version without `--exit` is running).

## Setting Up App Passwords (Without OAuth)

1. **Gmail** (`imap.gmail.com:993`, TLS):
   - Enable 2-Step Verification in your Google Account and create an **App Password** (16 characters, no spaces).
   - For multiple Gmail accounts, set a per-mailbox webmail URL such as `https://mail.google.com/mail/u/0/`, `https://mail.google.com/mail/u/1/`, or click **From login** in the mailbox editor.
2. **Yandex Mail** (`imap.yandex.ru:993`, TLS):
   - To open the right account in your browser, enter the digits after `uid=` in the **Yandex UID** field and save the mailbox. The UID is stored in the webmail URL only and does not affect IMAP authentication.
   - In **Yandex ID → Security → App passwords**, create an app password for **Mail**.
   - In Yandex Mail settings → **Email clients**, enable access **From the `imap.yandex.ru` server via the IMAP protocol**.
3. **Mail.ru** (`imap.mail.ru:993`, TLS):
   - In **Mail ID → Security → Passwords for external apps**, create a separate password for IMAP access.
4. **Other IMAP servers**:
   - Choose the **Other IMAP** preset, enter the server address, port (`993` for TLS or `143` for STARTTLS), username, app password, and optionally a webmail URL.
   - **Auto TLS** mode requires immediate TLS on port 993 and STARTTLS on all other ports. If the server does not support encryption, Mail Checker will not transmit your password.

## Limitations

- The `MailChecker.App` desktop host targets **Windows 10/11** (`NotifyIcon`, WebView2, Windows Credential Manager via `advapi32.dll`, autostart via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`). **Linux** uses the separate `MailChecker.Linux` host (GTK 3 + WebKit2GTK, StatusNotifierItem / DBusMenu + X11 `GtkStatusIcon` fallback, Freedesktop Secret Service, XDG paths); see [docs/LINUX.md](docs/LINUX.md). **macOS (Experimental)** uses `MailChecker.Mac` (AppKit + `WKWebView`, `NSStatusItem`, `Security.framework` Keychain, `UNUserNotificationCenter`, LaunchAgent autostart, macOS 14+); experimental DMGs are ad-hoc signed, **not Apple-notarized**, and require manual verification on real Mac hardware — see [docs/MACOS.md](docs/MACOS.md).
- Displaying the settings window requires **Microsoft Edge WebView2 Runtime (Evergreen)** (preinstalled on Windows 11 and most Windows 10 systems). If it is missing, the window displays a clear fallback screen with a download button while background mail checking and the system tray continue working.
- Single-file `.exe` publishing uses `IncludeNativeLibrariesForSelfExtract=true` (extracting `WebView2Loader.dll` into the user's temporary directory); the WebView2 profile is stored in `%LocalAppData%\MailChecker\WebView2`.
- The frontend (`src/MailChecker.Web/dist`) must be built before running `dotnet build` / `dotnet publish`; without `dist/index.html`, the project still compiles, but opening the settings window displays a notice that the embedded UI is missing.
- Authentication uses username and **app password** over IMAP TLS; OAuth2 (which requires registering a `client_id` with mail providers) is intentionally not used.
- Each mailbox monitors one configurable folder (`INBOX` by default).
- System notifications use standard `NotifyIcon.ShowBalloonTip` (Windows automatically routes them to Action Center / Notification Center without requiring MSIX or an AppUserModelID).

## Privacy When Reporting Issues

Settings and logs may contain email addresses, mailbox names, webmail URLs, and account identifiers. Do not attach your data folder, WebView2 profile, app passwords, or raw log files to bug reports. Redact personal information before sharing screenshots.

## Third-Party Components

- For source code: [copyright notices and UI component licenses](THIRD_PARTY_NOTICES.md).
- For binary releases: an expanded `THIRD_PARTY_NOTICES.md` is generated during the build (`scripts/generate-third-party-notices.mjs`) from locally restored packages. The top-level release `THIRD_PARTY_NOTICES.md` covers the Windows binaries (`MailChecker.exe` and `MailChecker-Standalone.exe`, including npm, NuGet, Microsoft Edge WebView2 SDK, and .NET 10 runtime notices), while each Linux release package (`mailchecker-<version>-linux-x64.tar.gz` and `mailchecker_<version>_amd64.deb`) bundles its own Linux-specific `THIRD_PARTY_NOTICES.md` (npm, NuGet, and .NET 10 `linux-x64` runtime notices) and `LICENSE`.

## License

[MIT](LICENSE).
