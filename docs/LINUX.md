# Mail Checker for Linux (GTK 3 + WebKitGTK)

The Linux host (`src/MailChecker.Linux`) shares the `MailChecker.Core` business logic (.NET 10, MailKit IMAP TLS/IDLE), the `MailChecker.Web` settings interface (React + shadcn/ui, themes, EN/RU), and the `WebViewBridge` IPC bridge. The platform layer is isolated in `MailChecker.Linux` without changing the Windows build or Windows release checks.

## Prebuilt Releases (`linux-x64`)

Prebuilt self-contained Linux x64 packages (bundling the .NET 10 runtime — no separate .NET installation required) are published on [**GitHub Releases**](https://github.com/mikenavi/mail-checker/releases/latest) alongside the Windows binaries:

| File | Format | Best For |
| --- | --- | --- |
| `mailchecker_<version>_amd64.deb` | Debian / Ubuntu package (`amd64`, `xz`-compressed) | Debian 11/12/13, Ubuntu 20.04/22.04/24.04+, Linux Mint, Pop!_OS |
| `mailchecker-<version>-1.x86_64.rpm` | RPM package (`x86_64`, `xz`-compressed, unstripped single-file) | Fedora, RHEL / AlmaLinux / Rocky Linux 9+, openSUSE |
| `mailchecker-<version>-linux-x64.tar.gz` | Portable self-contained archive (`linux-x64`) | Arch Linux, immutable desktops, or user-level portable installation on any x64 Linux distribution |

### Verify Checksums (`SHA256SUMS`)

Download `SHA256SUMS` from the same GitHub Release and verify your downloaded package before installing or running:

```bash
sha256sum -c --ignore-missing SHA256SUMS
```

### Install the Debian / Ubuntu `.deb` Package (`amd64`)

Use `apt` (recommended over raw `dpkg -i` so system runtime dependencies are resolved automatically):

```bash
sudo apt install ./mailchecker_1.5.0_amd64.deb
```

What the `.deb` package installs:

- `/usr/bin/mailchecker` — self-contained single-file executable (`0755`)
- `/usr/share/applications/mailchecker.desktop` — application menu entry
- `/usr/share/icons/hicolor/{scalable,16x16..256x256}/apps/mailchecker.{svg,png}` — Freedesktop hicolor icons
- `/usr/share/doc/mailchecker/{copyright,LICENSE,THIRD_PARTY_NOTICES.md,README.txt}` — legal notices and English usage guide

Declared package dependencies handle both standard and `t64`-transitioned Debian/Ubuntu library names (`libglib2.0-0t64 | libglib2.0-0`, `libgdk-pixbuf-2.0-0 | libgdk-pixbuf2.0-0`, `libgtk-3-0t64 | libgtk-3-0`, `libwebkit2gtk-4.1-0 | libwebkit2gtk-4.0-37`, `libsecret-1-0`, `libssl3t64 | libssl3 | libssl1.1`, `ca-certificates`, `xdg-utils`, `hicolor-icon-theme`, `libc6 (>= 2.27)`, `libstdc++6`, `libgcc-s1 | libgcc1`, `zlib1g`) and recommend a D-Bus session bus and Secret Service provider (`gnome-keyring` / KWallet / KeePassXC).

Updating and removing:

```bash
# Upgrade to a newer release:
sudo apt install ./mailchecker_<new-version>_amd64.deb

# Remove the package (user settings, logs, and keyring passwords remain intact):
sudo apt remove mailchecker
```

### Install the Fedora / RHEL / openSUSE `.rpm` Package (`x86_64`)

Use `dnf` or `zypper` so system runtime libraries are resolved automatically:

```bash
# Fedora / RHEL / AlmaLinux / Rocky Linux:
sudo dnf install ./mailchecker-1.5.0-1.x86_64.rpm

# openSUSE:
sudo zypper install ./mailchecker-1.5.0-1.x86_64.rpm
```

What the `.rpm` package installs:

- `/usr/bin/mailchecker` — unstripped self-contained `.NET 10` single-file executable (`0755`, verified byte-for-byte against the published binary so RPM strip hooks never truncate the appended single-file bundle)
- `/usr/share/applications/mailchecker.desktop` — application menu entry
- `/usr/share/icons/hicolor/{scalable,16x16..256x256}/apps/mailchecker.{svg,png}` — Freedesktop hicolor icons
- `/usr/share/doc/mailchecker/{LICENSE,THIRD_PARTY_NOTICES.md,README.txt}` — legal notices and English usage guide

Declared SONAME and package dependencies (`libc.so.6(GLIBC_2.27)(64bit)`, `libstdc++.so.6()(64bit)`, `libgcc_s.so.1()(64bit)`, `libz.so.1()(64bit)`, `libssl.so.3` or `libssl.so.1.1`, `ca-certificates`, GLib/GObject/GIO, GdkPixbuf, GTK 3/GDK 3, WebKit2GTK 4.1 or 4.0 + JavaScriptCoreGTK, `libsecret-1`, `xdg-utils`, and `hicolor-icon-theme`) resolve cleanly across Fedora, RHEL-compatible, and openSUSE package repositories.

Updating and removing:

```bash
# Upgrade to a newer release:
sudo dnf install ./mailchecker-<new-version>-1.x86_64.rpm

# Remove the package (user settings, logs, and keyring passwords remain intact):
sudo dnf remove mailchecker
```

### Run or Install the Portable `.tar.gz` Archive (`linux-x64`)

Extract and run directly from any directory:

```bash
tar -xzf mailchecker-1.5.0-linux-x64.tar.gz
cd mailchecker-1.5.0-linux-x64
./mailchecker
```

The archive contains `mailchecker`, `install-user.sh`, `share/applications/mailchecker.desktop`, `share/icons/hicolor/...`, `README.txt`, `LICENSE`, and Linux `THIRD_PARTY_NOTICES.md`.

For optional per-user desktop integration (`~/.local/share/mailchecker/app`, `~/.local/bin/mailchecker` symlink, application menu entry, and Freedesktop icons):

```bash
./install-user.sh
```

To remove the user installation later (preserving `~/.config/mailchecker`, `~/.local/state/mailchecker`, and keyring passwords):

```bash
./install-user.sh --uninstall
```

## Dependencies

### Build and Packaging Requirements (`linux-x64`)

- **.NET 10 SDK** (`dotnet`)
- **Node.js 22+** and `npm` (to build the `src/MailChecker.Web/dist` frontend, export icons, and generate `THIRD_PARTY_NOTICES.md`)
- For release packaging (`./scripts/linux-package.sh`): standard Linux/WSL tools `tar` (GNU tar), `gzip`, `dpkg-deb`, `ar`, `sha256sum`, `md5sum`, and `rpmbuild` / `rpm` / `rpm2cpio` / `cpio` (from the `rpm` package on Debian/Ubuntu or `rpm-build` on Fedora; pass `--skip-rpm` on local dev machines without `rpmbuild`)

### Linux Runtime Requirements

The application uses a minimal native stack via dynamic loading of system libraries (no extra NuGet dependencies in `MailChecker.Linux`):

- **GTK 3** (`libgtk-3.so.0`, `libgdk-3.so.0`, `libgdk_pixbuf-2.0.so.0`, `libglib-2.0.so.0`, `libgobject-2.0.so.0`, `libgio-2.0.so.0`)
- **WebKit2GTK** (`libwebkit2gtk-4.1.so.0`, with automatic fallback to `libwebkit2gtk-4.0.so.37` and the matching `libjavascriptcoregtk`)
- **libsecret** (`libsecret-1.so.0`) and a running **Freedesktop Secret Service** daemon (for example, `gnome-keyring-daemon` or KWallet with the Secret Service API enabled)
- **TLS / Globalization**: OpenSSL (`libssl3` / `libssl3t64` / `libssl1.1`), ICU (`libicu*`, pulled in by WebKit2GTK), `zlib1g`, and `ca-certificates`
- **Browser URL launcher**: `xdg-open` (from `xdg-utils`) or `gio`
- **Optional for notification sounds**: `canberra-gtk-play`, `pw-play`, `paplay`, or `aplay` (if none are installed, notifications continue working cleanly)
- **Optional for framework-dependent .NET execution**: **.NET 10 Runtime** (not needed for the self-contained `.deb`, `.tar.gz`, or `--self-contained` builds)

Example commands for installing system packages (the build script itself does not install system packages):

- **Debian 13 / Ubuntu 24.04+**:
  ```bash
  sudo apt install libgtk-3-0t64 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils gnome-keyring
  ```
- **Debian 12 / Ubuntu 22.04**:
  ```bash
  sudo apt install libgtk-3-0 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils gnome-keyring
  ```
- **Fedora**:
  ```bash
  sudo dnf install gtk3 webkit2gtk4.1 libsecret xdg-utils
  ```
- **openSUSE**:
  ```bash
  sudo zypper install libgtk-3-0 libwebkit2gtk-4_1-0 libsecret-1-0 xdg-utils
  ```
- **Arch Linux**:
  ```bash
  sudo pacman -S gtk3 webkit2gtk-4.1 libsecret xdg-utils
  ```

Check dependencies without building or installing packages:

```bash
./scripts/linux-build.sh --check-deps
```

## Building and Running (`linux-x64`)

### Quick Reproducible Build

```bash
./scripts/linux-build.sh
```

The script builds `src/MailChecker.Web`, runs `npm run typecheck` and `npm run build`, and then publishes `MailChecker.Linux` to `publish/linux-x64/mailchecker`.

Useful script options:

- `./scripts/linux-build.sh --self-contained` — publish a self-contained `linux-x64` bundle that does not require installing the .NET 10 Runtime.
- `./scripts/linux-build.sh --single-file` — publish with `-p:PublishSingleFile=true`.
- `./scripts/linux-build.sh --skip-web` — skip rebuilding the frontend when `src/MailChecker.Web/dist/index.html` is already up to date.
- `./scripts/linux-build.sh --run` — launch the built binary after publishing (pass application flags after `--`, for example `./scripts/linux-build.sh --skip-web --run -- --minimized`).
- `./scripts/linux-build.sh --install-user` — install the published build into `~/.local/share/mailchecker/app`, create the `~/.local/bin/mailchecker` symlink, install Freedesktop hicolor icons (`mailchecker`), and create the desktop menu entry `~/.local/share/applications/mailchecker.desktop` (after gracefully stopping any running instance via `--exit`).

### Building Reproducible Release Packages Locally (`.tar.gz`, `.deb`, and `.rpm`)

`scripts/linux-package.sh` builds the self-contained single-file `linux-x64` binary via `scripts/linux-build.sh`, runs headless `--exit` smoke checks (in isolated XDG runtime directories so running user instances are untouched), generates Linux `THIRD_PARTY_NOTICES.md`, exports deterministic Freedesktop hicolor icons from the checked-in SVG/ICO assets, verifies byte-for-byte SHA-256 identity of `/usr/bin/mailchecker` inside every package (confirming RPM build hooks never strip the `.NET` single-file bundle), and writes reproducible `mailchecker-<version>-linux-x64.tar.gz`, `mailchecker_<version>_amd64.deb`, `mailchecker-<version>-1.x86_64.rpm`, and `SHA256SUMS.linux` into `publish/linux-release/`:

```bash
./scripts/linux-package.sh
```

Useful options (works on native Linux and WSL):

- `--output-dir <dir>` — write packages and `SHA256SUMS.linux` to a custom directory (default: `publish/linux-release`).
- `--source-date-epoch <sec>` — pin archive/package timestamps for reproducible builds (for example, `--source-date-epoch "$(git log -1 --format=%ct v1.5.0)"`; defaults to `$SOURCE_DATE_EPOCH` or the `HEAD` commit timestamp).
- `--skip-web` — reuse an already-built `src/MailChecker.Web/dist/index.html` and `src/MailChecker.Web/obj/bundled-npm-packages.json`.
- `--skip-rpm` — build only `.tar.gz` and `.deb` on local environments where `rpmbuild` is not installed.
- `--binary <path>` — package an already-built self-contained single-file `linux-x64` `mailchecker` binary without re-running `scripts/linux-build.sh`.
- `--dotnet-root <dir>` — point to a custom `.NET 10 SDK` directory when `dotnet` is not installed globally on `PATH`.

### Command-Line Arguments

- `--minimized` (or `/minimized`) — start in the background without showing the settings window (used in the autostart entry).
- `--exit` (or `/exit`) — gracefully shut down an already running instance over the local Unix socket and wait for the lock to be released.
  - Exit code `0`: the instance exited cleanly (or was not running).
  - Exit code `1`: the exit command was sent, but the process did not terminate within the timeout.
  - Exit code `2`: the lock is held, but the control socket is unavailable.
- Launching `mailchecker` again without `--exit` activates and raises the settings window of the already running instance.
- Standard POSIX signals `SIGTERM` and `SIGINT` are handled cleanly.

## XDG Paths, Autostart, and Security

- **Configuration (no passwords)**: `${XDG_CONFIG_HOME:-~/.config}/mailchecker/settings.json`
- **Logs (scrubbed with `SecretRedactor`)**: `${XDG_STATE_HOME:-~/.local/state}/mailchecker/logs/mailchecker.log`
- **User autostart**: `${XDG_CONFIG_HOME:-~/.config}/autostart/mailchecker.desktop`
  - When the binary is moved, an already enabled autostart entry is updated only by the primary instance; a disabled autostart setting is never enabled automatically, and a secondary instance never modifies the entry.
- **Single-instance local IPC**: `${XDG_RUNTIME_DIR}/mailchecker/instance.lock` and `control.sock` (`0700` directory, `0600` socket; falls back to `~/.local/state/mailchecker/run` when `XDG_RUNTIME_DIR` is unset, or a short `/tmp/mailchecker-<user>` directory if the Unix socket path length limit would be exceeded). The socket accepts only the fixed commands `ACTIVATE` and `EXIT` (up to 64 bytes) and never returns secrets.
- **App passwords**: stored **only** in Freedesktop Secret Service (`libsecret-1`, schema `org.mailchecker.MailboxPassword`, attributes `service=mailchecker` and `target=MailChecker:mailbox:<id>`). There is no plaintext fallback: if the keyring is locked or unavailable, saving or reading returns a clear error and writes nothing to disk.
- **WebKitGTK isolation and memory lifecycle**:
  - Uses an ephemeral `WebKitWebContext` (no cookies, cache, or autofill persisted to disk), created lazily when the settings window opens and released automatically after the window stays hidden to the tray for 20 seconds (canceling immediately on reopen and deferring whenever an unsaved draft, password input, open dialog, active operation, or queued tray command is present).
  - The frontend is served exclusively from embedded resources over the custom scheme `mailchecker://app.mailchecker.local/index.html` with no local HTTP server.
  - External navigations, popups, downloads, permission requests, DevTools, and context menus outside text inputs are blocked; `index.html` embeds a strict CSP (`default-src 'none'; connect-src 'none'; ...`).
  - Incoming `window.webkit.messageHandlers.mailchecker` IPC messages are accepted only from the trusted origin `mailchecker://app.mailchecker.local/`.
  - Webmail URLs are validated by `WebUrlValidator` (`http://` and `https://`) and opened in the system browser via `xdg-open` / `gio open` without invoking a shell. Manual update checks in Settings query public GitHub Releases (`mikenavi/mail-checker`) from the host process only when requested, send no mailbox data, and only open trusted `https://github.com/mikenavi/mail-checker/releases...` links.
  - Explicit **Test notification** in Settings uses the existing `org.freedesktop.Notifications` D-Bus notifier and `LinuxSoundNotifier` without changing saved settings or unread counters. Per-mailbox connection history stays in memory for the current session only.

## System Tray Behavior Across Desktop Environments

1. **KDE Plasma (X11 and Wayland), XFCE (StatusNotifier), LXQt, Waybar / Sway / Hyprland**:
   - Uses `org.kde.StatusNotifierItem` (`/StatusNotifierItem`) + `com.canonical.dbusmenu` (`/MenuBar`) with a dynamically rendered transparent origami-bird icon (white normally, red on error) and an unread dot in the bottom-right corner (orange for 1–9, red for 10+, hidden at 0).
   - **Left click (`Activate`)**: opens the mailbox list (native `GtkMenu` on X11; compact GTK popup window on Wayland that closes on click, `Escape`, or focus loss).
   - **Middle click (`SecondaryActivate`)**: opens the first enabled mailbox in order with unread mail and a webmail URL; if none matches, opens the mailbox list.
   - **Right click (`Menu` / `ContextMenu`)**: opens the utility menu (`Check now`, `Manage mailboxes…`, `Sound & notifications`, `Pause alerts` (`For 1 hour`, `Until 08:00`) / one-click `Resume alerts`, `Launch on login`, `Language`, `Theme` (`Black`, `White`, `Dark`), `Exit`) plus a `Mailboxes` submenu as a fallback.
2. **GNOME / Ubuntu (with AppIndicator / KStatusNotifierItem extension)**:
   - The GNOME extension typically opens `com.canonical.dbusmenu` on any click instead of calling `Activate`, so when GNOME, Ubuntu, Unity, Pantheon, or Budgie is detected, the mailbox list is automatically placed at the top of `DBusMenu` above the utility actions. Middle click (`SecondaryActivate`) works wherever the extension forwards it.
3. **Minimal X11 environments without `StatusNotifierWatcher` (i3, Openbox, Awesome, etc.)**:
   - Automatically enables the `GtkStatusIcon` fallback (and hides it immediately if `StatusNotifierWatcher` appears, preventing duplicate icons). Supports left click (mailbox list), middle click (first unread mailbox), and right click (utility menu).
4. **Sessions without a system tray (for example, stock GNOME without the AppIndicator extension)**:
   - After a brief tray detection timeout (~1.5 s), the application switches to trayless fallback mode: it opens the settings window (unless `--minimized` was passed) and shows an informational banner along with a **Quit** button (and `Ctrl+Q`) directly in the window. Closing the window in this mode exits the application cleanly instead of hiding it into an unreachable background state. Launching `mailchecker` again from the application menu or terminal always brings back the settings window.

## Known Limitations

- In pure Wayland compositors without `StatusNotifierWatcher` (such as stock GNOME without the AppIndicator extension), the desktop protocol does not expose a tray icon; the app falls back to windowed mode with access to checking, mailboxes, settings, and exiting.
- On Wayland, positioning the mailbox list popup at exact screen coordinates is restricted by the Wayland protocol itself (the compositor chooses the toplevel window position); on X11, a native `GtkMenu` opens at the cursor.
- If GTK 3 or GLib libraries are missing when launching the portable `.tar.gz` from a desktop launcher (where `stderr` is hidden), Mail Checker detects the distribution from `/etc/os-release`, logs the error, and displays a localized (EN/RU) desktop alert via `zenity`, `kdialog`, `notify-send`, or `xmessage` with exact install commands instead of failing silently.
- If `libwebkit2gtk-4.1-0` (or `4.0`) is not installed, the settings window displays a native GTK fallback screen with distribution package commands and **Retry** / **Exit Mail Checker** buttons while background IMAP checking and the system tray continue working.
- If `libsecret-1.so.0` is missing or no Secret Service daemon is running (for example, a minimal window manager without `gnome-keyring-daemon` or KWallet), saving and reading passwords is intentionally blocked with a clear error message and no plaintext file fallback.
- Whether clicking a system notification opens webmail (`ActionInvoked`) depends on notification action support in the desktop environment's notification daemon (supported in GNOME Shell, KDE Plasma, dunst, mako, and XFCE notifyd).
- The tray menu size in Settings (`Small` / `Medium` / `Large`) applies to native GTK menus and the mailbox list popup; the appearance of the system `DBusMenu` is rendered by the desktop panel itself.
