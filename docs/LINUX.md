# Mail Checker for Linux (GTK 3 + WebKitGTK)

The Linux host (`src/MailChecker.Linux`) shares the `MailChecker.Core` business logic (.NET 10, MailKit IMAP TLS/IDLE), the `MailChecker.Web` settings interface (React + shadcn/ui, themes, EN/RU), and the `WebViewBridge` IPC bridge. The platform layer is isolated in `MailChecker.Linux` without changing the Windows build or Windows release workflow.

## Dependencies

### Build Requirements (`linux-x64`)

- **.NET 10 SDK** (`dotnet`)
- **Node.js 22+** and `npm` (to build the `src/MailChecker.Web/dist` frontend, which is embedded into the assembly as an `EmbeddedResource`)

### Linux Runtime Requirements

The application uses a minimal native stack via dynamic loading of system libraries (no extra NuGet dependencies in `MailChecker.Linux`):

- **GTK 3** (`libgtk-3.so.0`, `libgdk-3.so.0`, `libgdk_pixbuf-2.0.so.0`, `libglib-2.0.so.0`, `libgobject-2.0.so.0`, `libgio-2.0.so.0`)
- **WebKit2GTK** (`libwebkit2gtk-4.1.so.0`, with automatic fallback to `libwebkit2gtk-4.0.so.37` and the matching `libjavascriptcoregtk`)
- **libsecret** (`libsecret-1.so.0`) and a running **Freedesktop Secret Service** daemon (for example, `gnome-keyring-daemon` or KWallet with the Secret Service API enabled)
- **Browser URL launcher**: `xdg-open` (from `xdg-utils`) or `gio`
- **Optional for notification sounds**: `canberra-gtk-play`, `pw-play`, `paplay`, or `aplay` (if none are installed, notifications continue working cleanly)
- **Optional for framework-dependent .NET execution**: **.NET 10 Runtime** (or build with `--self-contained` to bundle the runtime)

Example commands for installing system packages (the build script itself does not install system packages):

- **Debian / Ubuntu**:
  ```bash
  sudo apt install libgtk-3-0 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils gnome-keyring
  ```
- **Fedora**:
  ```bash
  sudo dnf install gtk3 webkit2gtk4.1 libsecret xdg-utils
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
- `./scripts/linux-build.sh --install-user` — install the published build into `~/.local/share/mailchecker/app`, create the `~/.local/bin/mailchecker` symlink, and create the desktop menu entry `~/.local/share/applications/mailchecker.desktop` (after gracefully stopping any running instance via `--exit`).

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
- **WebKitGTK isolation**:
  - Uses an ephemeral `WebKitWebContext` (no cookies, cache, or autofill persisted to disk).
  - The frontend is served exclusively from embedded resources over the custom scheme `mailchecker://app.mailchecker.local/index.html` with no local HTTP server.
  - External navigations, popups, downloads, permission requests, DevTools, and context menus outside text inputs are blocked; `index.html` embeds a strict CSP (`default-src 'none'; connect-src 'none'; ...`).
  - Incoming `window.webkit.messageHandlers.mailchecker` IPC messages are accepted only from the trusted origin `mailchecker://app.mailchecker.local/`.
  - Webmail URLs are validated by `WebUrlValidator` (`http://` and `https://`) and opened in the system browser via `xdg-open` / `gio open` without invoking a shell.

## System Tray Behavior Across Desktop Environments

1. **KDE Plasma (X11 and Wayland), XFCE (StatusNotifier), LXQt, Waybar / Sway / Hyprland**:
   - Uses `org.kde.StatusNotifierItem` (`/StatusNotifierItem`) + `com.canonical.dbusmenu` (`/MenuBar`) with a dynamically rendered transparent origami-bird icon (white normally, red on error) and an unread dot in the bottom-right corner (orange for 1–9, red for 10+, hidden at 0).
   - **Left click (`Activate`)**: opens the mailbox list (native `GtkMenu` on X11; compact GTK popup window on Wayland that closes on click, `Escape`, or focus loss).
   - **Middle click (`SecondaryActivate`)**: opens the first enabled mailbox in order with unread mail and a webmail URL; if none matches, opens the mailbox list.
   - **Right click (`Menu` / `ContextMenu`)**: opens the utility menu (`Check now`, `Manage mailboxes…`, `Sound & notifications`, `Launch on login`, `Menu size`, `Language`, `Theme` (`Black`, `White`, `Dark`), `Exit`) plus a `Mailboxes` submenu as a fallback.
2. **GNOME / Ubuntu (with AppIndicator / KStatusNotifierItem extension)**:
   - The GNOME extension typically opens `com.canonical.dbusmenu` on any click instead of calling `Activate`, so when GNOME, Ubuntu, Unity, Pantheon, or Budgie is detected, the mailbox list is automatically placed at the top of `DBusMenu` above the utility actions. Middle click (`SecondaryActivate`) works wherever the extension forwards it.
3. **Minimal X11 environments without `StatusNotifierWatcher` (i3, Openbox, Awesome, etc.)**:
   - Automatically enables the `GtkStatusIcon` fallback (and hides it immediately if `StatusNotifierWatcher` appears, preventing duplicate icons). Supports left click (mailbox list), middle click (first unread mailbox), and right click (utility menu).
4. **Sessions without a system tray (for example, stock GNOME without the AppIndicator extension)**:
   - After a brief tray detection timeout (~1.5 s), the application switches to trayless fallback mode: it opens the settings window (unless `--minimized` was passed) and shows an informational banner along with a **Quit** button (and `Ctrl+Q`) directly in the window. Closing the window in this mode exits the application cleanly instead of hiding it into an unreachable background state. Launching `mailchecker` again from the application menu or terminal always brings back the settings window.

## Known Limitations

- In pure Wayland compositors without `StatusNotifierWatcher` (such as stock GNOME without the AppIndicator extension), the desktop protocol does not expose a tray icon; the app falls back to windowed mode with access to checking, mailboxes, settings, and exiting.
- On Wayland, positioning the mailbox list popup at exact screen coordinates is restricted by the Wayland protocol itself (the compositor chooses the toplevel window position); on X11, a native `GtkMenu` opens at the cursor.
- If `libwebkit2gtk-4.1-0` (or `4.0`) is not installed, the settings window displays a native GTK fallback screen with package installation instructions and **Retry** / **Exit Mail Checker** buttons while background IMAP checking and the system tray continue working.
- If no Secret Service daemon is running (for example, a minimal window manager without `gnome-keyring-daemon` or KWallet), saving and reading passwords is intentionally blocked with no plaintext file fallback.
- Whether clicking a system notification opens webmail (`ActionInvoked`) depends on notification action support in the desktop environment's notification daemon (supported in GNOME Shell, KDE Plasma, dunst, mako, and XFCE notifyd).
- The tray menu size setting (`Small` / `Medium` / `Large`) applies to native GTK menus and the mailbox list popup; the appearance of the system `DBusMenu` is rendered by the desktop panel itself.
