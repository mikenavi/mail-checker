# Mail Checker for macOS — Experimental (AppKit + WKWebView)

> **Experimental port:** macOS builds target both Apple Silicon (`arm64`) and Intel (`x86_64`) via [`.github/workflows/macos.yml`](../.github/workflows/macos.yml). Ordinary branch runs use the native dual-runner matrix (`macos-latest` arm64 and `macos-15-intel` x64), while dedicated `macos-vX.Y.Z-exp.N` experimental prerelease tags use a `macos-15-intel` fallback where Apple Silicon (`arm64`) is **cross-built on Intel, not launch-tested on Apple Silicon** when GitHub Actions macOS arm64 runners face capacity constraints. Experimental DMGs are **ad-hoc signed and NOT notarized by Apple**, and **manual verification on real Mac hardware is required** before treating macOS as production-ready.

The macOS host (`src/MailChecker.Mac`) reuses `MailChecker.Core` (.NET 10, MailKit IMAP TLS/IDLE, notifications engine, settings backup, manual update checks), the shared `MailChecker.Web` React/shadcn UI (themes and EN/RU localization), and `WebViewBridge`. Platform integration is isolated in `MailChecker.Mac` with a small Objective-C AppKit/WKWebView/Keychain native host (`Native/MacNativeHost.m`) compiled only on macOS, so Windows and Linux builds never depend on Apple SDKs, Xcode, or macOS workloads.

## Requirements

- **macOS 14 (Sonoma) or later** (required by .NET 10).
- **No external runtime dependencies for end users:** each DMG contains a self-contained `Mail Checker.app` bundling the .NET 10 runtime and `libMailCheckerMacNative.dylib` (linked exclusively against standard macOS system frameworks — no .NET installation, no Homebrew packages, and no separate WebView runtime required).

## Download and Installation (Experimental DMG)

Two architecture-specific DMG images are produced by [`.github/workflows/macos.yml`](../.github/workflows/macos.yml):

| File | Architecture | Target Macs |
| --- | --- | --- |
| `MailChecker-<version>-macos-arm64.dmg` | Apple Silicon (`osx-arm64`) | M1 / M2 / M3 / M4 Macs |
| `MailChecker-<version>-macos-x64.dmg` | Intel (`osx-x64`) | Intel x86_64 Macs |
| `SHA256SUMS.macos` | Checksums | Combined SHA-256 verification file for both DMGs |

### Verify Checksums First

```bash
shasum -a 256 -c --ignore-missing SHA256SUMS.macos
```

### Install from DMG

1. Open the DMG matching your Mac architecture.
2. Drag **Mail Checker.app** into the **Applications** shortcut inside the DMG window.
3. Eject the DMG volume.
4. Launch **Mail Checker** from `/Applications`.

### Code Signing, Lack of Apple Notarization, and Gatekeeper

- Experimental DMGs built without Apple Developer ID secrets are **ad-hoc signed locally** (`codesign --force --sign -`) and are **not Apple-notarized**.
- Because the app is not notarized, macOS Gatekeeper will warn on first launch (*"unverified developer"* / *"Apple could not verify"*).
- **Do not disable Gatekeeper globally** and do not use unsafe global workarounds. If you choose to trust the build after verifying `SHA256SUMS.macos`, use the standard macOS approval flow:
  - Right-click (or Control-click) **Mail Checker.app** in Finder → **Open**, or
  - Open **System Settings → Privacy & Security** and approve **Open Anyway** for Mail Checker.
- **Keychain prompts on ad-hoc builds:** Because ad-hoc signatures do not have a stable Apple Developer Team ID, each rebuilt version has a new code directory hash (`cdhash`). After updating an ad-hoc build, macOS Keychain may prompt you to re-authorize access to saved mailbox passwords.
- **Login autostart on macOS 14/15:** Ad-hoc LaunchAgent entries (`~/Library/LaunchAgents/org.mailchecker.app.plist`) may require explicit user approval in **System Settings → General → Login Items & Extensions → Allow in the Background**.

## Menu Bar Gestures, Icon States, and Shortcuts

- **Origami bird icon**:
  - Neutral idle state (0 unread, no errors): uses native macOS `NSImage` template rendering so the bird adapts automatically to light, dark, and translucent menu bars.
  - Unread mail (1–9 orange dot, 10+ red dot) and errors (red bird, independent of the unread dot): adapts bird ink automatically between dark menu bars (white bird) and light menu bars (dark charcoal bird) using `effectiveAppearance`.
- **Left-click**: opens the mailbox list with provider icons and unread counts; clicking a mailbox opens its webmail URL in the default browser.
- **Middle-click** (three-button mouse): opens the first enabled mailbox with unread mail and a webmail URL, or falls back to the mailbox list.
- **Right-click** (or **Control-click**): opens the utility menu (`Mailboxes` submenu fallback, `Check now`, `Manage mailboxes…`, `Sound & notifications`, `Pause alerts` (`For 1 hour`, `Until 08:00`) / one-click `Resume alerts`, `Launch on login`, `Language`, `Theme` (`Black`, `White`, `Dark`), and `Quit Mail Checker`).
- **Settings window**: hides cleanly back into the menu bar when closed (`⌘W` or red close button) and returns the app to menu-bar-only (`Accessory`) mode. `⌘R` / `F5` checks all mailboxes, `⌘,` opens Settings, `⌘Q` quits cleanly, and standard macOS Edit shortcuts (`⌘C`/`⌘V`/`⌘X`/`⌘A`/`⌘Z`) work in text fields.

## Paths, Storage, and Security

- **Settings (non-secret JSON)**: `~/Library/Application Support/MailChecker/settings.json` (`0600` owner-only)
- **Logs (scrubbed via `SecretRedactor`)**: `~/Library/Logs/MailChecker/mailchecker.log` (`0600` owner-only)
- **Single-instance lock & local IPC socket**: `~/Library/Caches/MailChecker/run/{instance.lock,control.sock}` (`0700` dir, `0600` socket; falls back to a short temp path if the 104-byte macOS `sun_path` limit would be exceeded). Supports only bounded `ACTIVATE` and `EXIT` commands.
- **Login autostart**: `~/Library/LaunchAgents/org.mailchecker.app.plist` (`RunAtLoad = true`, `ProgramArguments = [<executable>, "--minimized"]`). Only the primary instance updates an already enabled entry if `Mail Checker.app` is moved; a disabled entry is never enabled automatically.
- **App passwords**: stored exclusively in the macOS login Keychain via Apple's `Security.framework` C API (`SecItemAdd`, `SecItemCopyMatching`, `SecItemUpdate`, `SecItemDelete`, service `org.mailchecker.app`, account `MailChecker:mailbox:<id>`). Passwords are never passed through CLI tools or process arguments, never written to `settings.json` or logs, never returned to `WKWebView`, and never stored in plaintext if the Keychain is unavailable.
- **WKWebView isolation**:
  - Uses `WKWebsiteDataStore.nonPersistentDataStore` (no cookies, cache, or autofill written to disk).
  - Embedded UI is served via a custom `WKURLSchemeHandler` at `mailchecker://app.mailchecker.local/index.html` with strict CSP (`default-src 'none'; connect-src 'none'; ...`) and no local HTTP server.
  - External navigations, popups, downloads, media permissions, DevTools, and non-editing context menu items are blocked; `window.webkit.messageHandlers.mailchecker` IPC messages are accepted only from the main frame of `mailchecker://app.mailchecker.local/`.
  - Native import/export uses `NSOpenPanel` / `NSSavePanel` restricted to `UTTypeJSON`.
  - Webmail URLs are validated (`http://` and `https://` only) before launching via `NSWorkspace.openURL:`.
- **Notifications & sound**: uses `UNUserNotificationCenter` (requires launching from `Mail Checker.app` with `CFBundleIdentifier`) with click-to-open webmail routing, and `NSSound` / `NSBeep` for independent sound playback.

## Building and Packaging Locally on macOS

Requires **macOS 14+**, **Xcode Command Line Tools** (`clang`, `codesign`, `lipo`, `otool`, `plutil`, `hdiutil`, `iconutil`), **.NET 10 SDK**, and **Node.js 22+**.

```bash
# Check macOS toolchain without building
./scripts/macos-build.sh --check-deps

# Build self-contained Mail Checker.app (defaults to host arch and local ad-hoc signing '-')
./scripts/macos-build.sh --arch arm64
./scripts/macos-build.sh --arch x64

# Build, verify DMG, copy .app out of mounted DMG, run sterile smoke checks, and write SHA256SUMS
./scripts/macos-package.sh --arch arm64
./scripts/macos-package.sh --arch x64
```

To sign with an Apple Developer ID Application certificate instead of local ad-hoc signing:

```bash
MACOS_SIGN_IDENTITY="Developer ID Application: Your Name (TEAMID)" ./scripts/macos-package.sh --arch arm64
```

When `MACOS_SIGN_IDENTITY` is non-`-`, the scripts automatically apply Hardened Runtime (`--options runtime --timestamp`) and `src/MailChecker.Mac/Assets/entitlements.plist` (required for the .NET 10 JIT runtime) using inside-out signing.

### Isolated Smoke Checks (Without Touching Real User Data)

`MacPaths` supports explicit absolute environment overrides (`MAILCHECKER_DATA_DIR`, `MAILCHECKER_LOG_DIR`, `MAILCHECKER_RUNTIME_DIR`, `MAILCHECKER_LAUNCH_AGENTS_DIR`) so smoke tests never touch `~/Library` or a running user instance. `scripts/macos-package.sh` mounts the generated DMG, copies `Mail Checker.app` into a temporary `Applications` folder, detaches the DMG, verifies `codesign`, `lipo`, and system-only `otool -L` linkage, and runs three sterile smoke tests from `/` under `env -i` (without `.NET`, Homebrew, or the repo working directory):

1. `MailChecker --exit` with no running instance (exit code `0`).
2. `MailChecker --minimized` live startup + single-instance `--exit` clean shutdown (exit code `0`, zero `[ERROR]` log lines).
3. Windowed `MailChecker` startup + embedded `WKWebView` load + trusted `ready` IPC handshake + `--exit` clean shutdown (exit code `0`, zero `[ERROR]` log lines).

## GitHub Actions Verification and Experimental Publication

[`.github/workflows/macos.yml`](../.github/workflows/macos.yml) is kept completely separate from [`.github/workflows/release.yml`](../.github/workflows/release.yml) so experimental macOS builds never block or affect Windows/Linux releases:

- **Automatic branch verification**: runs on every branch push (`push.branches: ['**']`) on the standard native dual-runner matrix (`macos-latest` Apple Silicon and `macos-15-intel` Intel), executes full `.NET 10` tests, packages both DMGs, runs sterile DMG smoke checks, verifies `SHA256SUMS.macos`, and uploads the `mailchecker-macos-experimental-dmg` workflow artifact.
- **Manual run (`workflow_dispatch`)**: supports `publish_mode = none` (artifacts only), `attach-to-release` (uploads experimental DMGs + `SHA256SUMS.macos` to an existing release without modifying Windows/Linux assets), or `create-prerelease` (creates a separate `macos-v*` experimental GitHub prerelease).
- **Experimental macOS tags (`macos-v*`)**: pushing a `macos-v*` tag does not trigger `release.yml`'s `v*` filter and publishes a dedicated experimental GitHub prerelease. Non-`-exp.N` tags (such as `macos-v1.3.0` or `macos-v1.3.0-rc.1`) keep the standard native dual-runner matrix.
- **Intel-runner fallback for `macos-vX.Y.Z-exp.N` tags** (for example `macos-v1.3.0-exp.1`): when GitHub Actions macOS `arm64` runners are unavailable due to capacity constraints, pushing or dispatching a `macos-vX.Y.Z-exp.N` tag builds both DMGs on `macos-15-intel`:
  - **Intel (`x64`)**: runs all `.NET 10` tests natively, builds and signs `MailChecker-<version>-macos-x64.dmg`, and runs the full sterile packaged-`.app` launch smoke suite copied out of the mounted DMG.
  - **Apple Silicon (`arm64`)**: **cross-built on Intel, not launch-tested on Apple Silicon** (`dotnet publish -r osx-arm64` + `clang -arch arm64`). Packaging still mounts the DMG, copies `Mail Checker.app` out, and verifies `lipo -archs == arm64`, `Info.plist` versions, bundle layout, system-only `otool -L` linkage, inside-out `codesign --verify --deep --strict`, and `README.txt` notices without attempting to execute `arm64` binaries on Intel. Both the DMG `README.txt` and GitHub prerelease notes explicitly mark the ARM64 DMG as **cross-built on Intel, not launch-tested on Apple Silicon** alongside the Gatekeeper/notarization warning.

## Known Experimental Limitations & Required Manual Checks

Automated CI verifies compilation, unit tests, packaging, signature integrity, system-only linkage, single-instance `--exit`, and live `WKWebView` IPC bootstrap, but **cannot replace hands-on testing on real macOS hardware**. Before promoting macOS out of Experimental, manually verify on both Apple Silicon and Intel Macs:

- First-launch Finder / Gatekeeper experience after dragging `Mail Checker.app` from the DMG into `/Applications`.
- Menu bar bird icon readability across Light Mode, Dark Mode, bright/dark wallpapers, and multi-display setups (idle template mode, 1–9 orange dot, 10+ red dot, error red bird).
- Left-click mailbox list, right-click / Control-click utility menu, middle-click (three-button mouse) first-unread launch, and `TrayMenuSize` (`Small` / `Medium` / `Large`) readability.
- Real macOS Keychain save, read, update, delete, and reboot/upgrade prompt behavior with an IMAP account.
- Native `UNUserNotificationCenter` permission flow, foreground/background banners, click-to-open webmail, **Test notification**, and sound playback (`NSSound`).
- Native `NSOpenPanel` / `NSSavePanel` settings backup export & import sheets.
- Login autostart (`~/Library/LaunchAgents/org.mailchecker.app.plist`) across a real macOS login/reboot cycle and **System Settings → General → Login Items & Extensions** approval.
- Window themes (`Black`, `White`, `Dark`), EN/RU live switching (including native macOS App/Edit/Window menus), `⌘C`/`⌘V`/`⌘A`/`⌘Z`, `⌘R`, `⌘W`, and `⌘Q`.
