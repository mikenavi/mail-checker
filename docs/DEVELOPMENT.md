# Developing Mail Checker

## First build

Use the .NET 10 SDK and Node.js 22+ with npm. Run these commands from the repository root. With mise shims active, plain `npm` also works.

```sh
cd src/MailChecker.Web
mise exec -- npm ci
mise exec -- npm run build
cd ../..
dotnet build MailChecker.sln -c Release
dotnet test MailChecker.sln -c Release --no-build
```

The web build runs both TypeScript checks, bundles the UI into `dist/` and records bundled dependencies in `obj/bundled-npm-packages.json` for release notices. Both desktop projects embed the files only when `dist/index.html` exists. If settings are missing or stale, rebuild the web project, then the host. A successful .NET build alone cannot verify the UI.

## Where to change behavior

All project paths below are under `src/`. See the [full tree](../README.md#project-structure) for individual modules.

| Area | Start here |
| --- | --- |
| Shared behavior | `MailChecker.Core` holds models, validation, storage, IMAP, notifications and the WebView protocol. |
| Settings UI | `MailChecker.Web/src/App.tsx` coordinates React components. See `components/ui/` for controls and `index.css` for themes. |
| Windows | `MailChecker.App/Program.cs` starts `TrayApplicationContext`. See `UI/MainForm.cs` for WebView2 and `Platform/` for Credential Manager and startup registration. Linux can cross-build this project. Run it on Windows with WebView2 Runtime. |
| Linux | `MailChecker.Linux/LinuxApplicationController.cs` connects GTK 3, WebKitGTK, the tray and platform services. Check `UI/StatusNotifierTrayHost.cs` for D-Bus behavior and `Native/` for library bindings. See [Linux dependencies and desktop fallbacks](LINUX.md). |
| macOS (Experimental) | `MailChecker.Mac/MacApplicationController.cs` connects AppKit, `WKWebView`, `NSStatusItem`, Keychain (`Security.framework`), `UNUserNotificationCenter`, and LaunchAgent autostart via `Native/MacNativeHost.m` (compiled only on macOS; no Mac SDK or workload required on Windows/Linux). See [macOS Experimental guide](MACOS.md). |
| Tests | [MailChecker.Tests](../tests/MailChecker.Tests) uses xUnit and `Fakes/SyntheticFakes.cs`. It references Core, Linux, and Mac (pure `net10.0`, runnable on Linux, Windows, and macOS). Windows host changes also need a Windows build and desktop check; macOS native UI changes also need macOS CI and real-Mac manual checks. |

### Settings and mail flow

1. The web client sends `ready` through `src/lib/bridge.ts` in the web project. Match the payloads in `types.ts` with `MailChecker.Core/WebView/WebViewBridge.cs`. Each host serves embedded resources and checks the message origin.
2. For `saveMailbox`, the bridge validates the config and whether a stored password can be reused. Changing the host or username requires a new password. The host calls `SettingsWriter.Save` to coordinate JSON, credentials and autostart, then applies the settings to `MailMonitorCoordinator`. Tray changes also go through the host.
3. `JsonSettingsStore` persists non-secret settings. `ICredentialStore` uses Windows Credential Manager, Linux Secret Service, or macOS Keychain (`Security.framework`). Keep passwords out of responses and use `SecretRedactor` for logs.
4. The coordinator manages independent mailbox workers, retries and manual refreshes. `MailKitImapMailboxClient` reads unread counts over TLS, using IDLE when available and polling otherwise. Preserve read-only folder access. Check `UnreadNotificationEngine` for baseline and increase detection.
5. The bridge sends `settingsChanged` and `stateChanged` back to React. For new labels, check both `MailChecker.Web/src/lib/i18n.ts` and `MailChecker.Core/Localization/AppStrings.cs` in English and Russian.

### Native assets

- Edit `MailChecker.App/Assets/MailChecker.svg` and run `mise exec -- ./scripts/app-icon.sh` from the repository root. It regenerates the ICO, web SVG, bird pixels and tray masks. Linux packaging exports hicolor icons from the SVG and ICO.
- Keep provider IDs aligned in Core's `Presets/ProviderPreset.cs` and the web project's `src/lib/presets.ts`. After editing `ProviderLogo.tsx`, run `mise exec -- ./scripts/provider-icons.sh` after `npm ci` to regenerate the native menu icons.
- Both scripts fetch a temporary SVG renderer. Review the tracked generated files with the source change, then rebuild affected projects.

## Focused checks

Run the relevant command from the root. The test project works without a desktop session or real accounts.

```sh
dotnet test tests/MailChecker.Tests -c Release --filter 'FullyQualifiedName~MailMonitorCoordinatorTests|FullyQualifiedName~UnreadNotificationEngineTests'
dotnet test tests/MailChecker.Tests -c Release --filter 'FullyQualifiedName~SettingsWriterTests|FullyQualifiedName~SettingsAndSecurityTests|FullyQualifiedName~UpdateCheckerTests'
dotnet test tests/MailChecker.Tests -c Release --filter 'FullyQualifiedName~WebViewBridgeAndAssetsTests|FullyQualifiedName~WebViewLifecycleTests'
dotnet test tests/MailChecker.Tests -c Release --filter 'FullyQualifiedName~LinuxTrayAndIconTests|FullyQualifiedName~LinuxPlatformAndXdgTests|FullyQualifiedName~LinuxStartupDiagnosticsTests'
dotnet test tests/MailChecker.Tests -c Release --filter 'FullyQualifiedName~MacTrayAndIconTests|FullyQualifiedName~MacPlatformAndPathsTests'
dotnet test tests/MailChecker.Tests -c Release --filter 'FullyQualifiedName~PackagingAndReleaseNotesTests'
mise exec -- npm --prefix src/MailChecker.Web run typecheck
node scripts/extract-release-notes.mjs --tag v1.3.0
./scripts/linux-build.sh --check-deps
./scripts/macos-build.sh --check-deps  # on macOS
```

For UI work, run `mise exec -- npm --prefix src/MailChecker.Web run dev`. The browser bridge keeps synthetic data in memory. Try editing and discarding a mailbox at 800×540 in both languages. Verify native IPC, tray actions and persistence separately in a disposable desktop profile. Browser preview cannot test IMAP.

## Safe smoke checks

On Linux, after the Release build, run this Bash check without GTK or a display. The short temporary path isolates the instance lock and socket. Expect exit code 0 when no instance exists.

```bash
(
  runtime=$(mktemp -d /tmp/mailchecker.XXXXXXXX) || exit 1
  trap 'rm -rf "$runtime"' EXIT
  XDG_RUNTIME_DIR="$runtime" timeout 15s src/MailChecker.Linux/bin/Release/net10.0/mailchecker --exit
)
```

This checks startup and exit handling only. Running `--exit` against the normal profile can close a live instance on either OS. XDG runtime isolation alone leaves settings and the keyring shared. For a Windows smoke check, run `MailChecker.exe --exit` in a clean test account and verify exit code 0. On macOS, `scripts/macos-package.sh` mounts the built DMG, copies `Mail Checker.app` into a temporary `Applications` folder, and runs sterile smoke checks (`--exit`, `--minimized` + `--exit`, and `WKWebView` IPC `ready` handshake + `--exit`) from `/` under `env -i` with `MAILCHECKER_{DATA,LOG,RUNTIME,LAUNCH_AGENTS}_DIR` overrides. Avoid installation scripts for smoke checks because they can replace an installed build.

## Memory Measurement Plan (WebView Lazy Release)

Use this reproducible checklist to compare memory before vs. after the 20-second idle WebView release on each OS in an **isolated test profile** (with 1–2 synthetic or test mailboxes so normal startup stays in the tray).

### Checkpoints (record main app process + WebView child processes at each step)

1. **T0 — Tray startup (`--minimized`)**: launch with `--minimized`, wait 5 s. Verify **zero** WebView child processes (`msedgewebview2.exe`, `WebKitWebProcess` / `WebKitNetworkProcess`, or `com.apple.WebKit.WebContent`) exist for Mail Checker.
2. **T1 — Settings window open**: open settings from the tray, wait until the overview renders and settles (~5 s). Record main process + WebView subprocess RSS / Working Set / Private Bytes.
3. **T2 — Hidden for 5 s (< 20 s delay)**: close window to tray, wait 5 s, then reopen before 20 s. Verify WebView stayed resident (instant reopen, same child PIDs).
4. **T3 — Hidden for 30 s (> 20 s delay)**: close window to tray with no unsaved drafts or open dialogs, wait 30 s. Verify WebView child processes belonging to Mail Checker exited cleanly (without killing unrelated browser tabs/processes), and record total RAM again.
5. **T4 — Lazy reopen & repeated cycle**: reopen from tray (or trigger **Add first mailbox…** when empty), verify UI bootstraps with up-to-date unread counts, session history, theme, and language. Repeat hide → wait 30 s → reopen once more to verify no leaked handles or growing baseline RSS.
6. **T5 — Retention safety check**: open a mailbox editor, type a draft or password (do not save), hide window to tray, wait 30 s, reopen. Verify WebView was **retained** and the unsaved draft / password input / open dialog is still intact; save or cancel, hide again, wait 30 s, and verify WebView now releases.

### Platform measurement commands

- **Windows (PowerShell — Private Working Set of `MailChecker` and its `%LocalAppData%\MailChecker\WebView2` `msedgewebview2.exe` children):**
  ```powershell
  Get-CimInstance Win32_Process -Filter "Name='MailChecker.exe' OR Name='msedgewebview2.exe'" |
    Where-Object { $_.Name -eq 'MailChecker.exe' -or $_.CommandLine -like '*\MailChecker\WebView2*' } |
    Select-Object ProcessId, Name, @{N='WorkingSetMB';E={[math]::Round($_.WorkingSetSize/1MB,1)}}, @{N='PrivateMB';E={[math]::Round($_.PrivatePageCount/1MB,1)}} |
    Format-Table -AutoSize
  ```
- **Linux (Bash — RSS/VSZ of `mailchecker` and its child WebKit processes):**
  ```bash
  MC_PID="$(pgrep -xo mailchecker)"
  ps -o pid,ppid,rss,vsz,comm -p "$MC_PID" $(pgrep -P "$MC_PID" 2>/dev/null)
  ```
- **macOS (Zsh — RSS of `MailChecker` and its child WebKit helpers):**
  ```zsh
  MC_PID="$(pgrep -xo MailChecker)"
  ps -o pid,ppid,rss,comm -p "$MC_PID" $(pgrep -P "$MC_PID" 2>/dev/null)
  ```

### Expected outcome

- **T0 (tray startup)** and **T3 (30 s after hide)**: zero WebView child processes for Mail Checker; resident memory drops back near the .NET + native tray baseline (typically saving ~100–350 MB of renderer/GPU memory compared to keeping WebView alive indefinitely).
- **T4 (repeated cycles)**: baseline memory at T3 remains flat across cycles (no leaking WebView contexts, signal handlers, or IPC subscriptions).
- **T5 (retention)**: zero loss of unsaved drafts, password fields, open dialogs, active operations, or tray commands; zero secrets written to disk.

## Release

1. Match `Version` and `InformationalVersion` in [Directory.Build.props](../Directory.Build.props) with the web package version. Update the numeric assembly and file versions, npm lockfile, versioned documentation examples and the explicit version assertions in [AppLifecycleAndPathsTests.cs](../tests/MailChecker.Tests/AppLifecycleAndPathsTests.cs) together.
2. Update [CHANGELOG.md](../CHANGELOG.md): move the relevant items out of `## [Unreleased]` into a new `## [vX.Y.Z] - YYYY-MM-DD` (or `## [macos-vX.Y.Z-exp.N] - YYYY-MM-DD`) section.
   - Keep GitHub release notes strictly as a concise English changelog of what changed in that release (`Added`, `Changed`, `Fixed`, plus short release-specific `Notes` only when needed, such as experimental or verification caveats).
   - Never paste installation manuals, full asset tables, or README boilerplate into `CHANGELOG.md` or GitHub release notes — link to [README.md](../README.md), [docs/LINUX.md](LINUX.md), or [docs/MACOS.md](MACOS.md) instead.
   - Verify extraction locally before tagging (both [`.github/workflows/release.yml`](../.github/workflows/release.yml) and [`.github/workflows/macos.yml`](../.github/workflows/macos.yml) generate GitHub Release notes exclusively from `CHANGELOG.md` and fail fast if the section is missing or empty):
     ```sh
     node scripts/extract-release-notes.mjs --tag vX.Y.Z
     ```
3. Run the first-build checks. For local packaging, follow the [Windows publish commands](../README.md#building-testing-and-publishing) (including `scripts/windows-package.ps1` for `MailChecker-<version>-win-x64-setup.exe`) and [Linux packaging guide](LINUX.md#building-reproducible-release-packages-locally-targz-deb-and-rpm) (`scripts/linux-package.sh` for `.tar.gz`, `.deb`, and `.rpm`). Use `--skip-web` only with fresh assets and the bundled package manifest.
4. Run the [Release workflow](../.github/workflows/release.yml) manually for a dry run. Inspect the `mailchecker-release-dry-run` artifact and verify `sha256sum -c SHA256SUMS` from the extracted bundle.
5. Keep canonical release asset filenames and titles (`Mail Checker vX.Y.Z`):
   - Windows: `MailChecker-<version>-win-x64-setup.exe`, `MailChecker-<version>-win-x64-portable.exe`, `MailChecker-<version>-win-x64-net10.exe`
   - Linux: `mailchecker_<deb-version>_amd64.deb`, `mailchecker-<rpm-version>-1.x86_64.rpm`, `mailchecker-<version>-linux-x64.tar.gz`
   - macOS (Experimental): `MailChecker-<version>-macos-arm64.dmg`, `MailChecker-<version>-macos-x64.dmg`, `SHA256SUMS.macos`
   - Never rename assets on already-published releases.
6. To publish Windows and Linux releases, push a matching `vX.Y.Z` tag on the tested commit. A prerelease tag such as `vX.Y.Z-rc.1` accepts either the base or full prerelease project version. Tag pushes publish the Windows installer, portable/net10 Windows binaries, Linux `.deb`, `.rpm`, and `.tar.gz` packages, legal files, and checksums to GitHub Releases using notes extracted from `CHANGELOG.md`.
7. For experimental macOS DMGs (without risking Windows/Linux releases), add a matching `## [macos-vX.Y.Z-exp.N]` section to [CHANGELOG.md](../CHANGELOG.md), then run [`.github/workflows/macos.yml`](../.github/workflows/macos.yml) via `workflow_dispatch` (with `publish_mode` set to `none`, `attach-to-release`, or `create-prerelease`) or push a dedicated `macos-vX.Y.Z-exp.1` tag. Regular branches and non-`-exp.N` tags use the native dual-runner matrix, whereas `macos-vX.Y.Z-exp.N` tags use a `macos-15-intel` fallback (full native Intel tests + DMG smoke, with Apple Silicon `arm64` marked **cross-built on Intel, not launch-tested on Apple Silicon** alongside Gatekeeper/unnotarized warnings). See [macOS Experimental guide](MACOS.md).
