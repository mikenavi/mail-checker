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
dotnet test tests/MailChecker.Tests -c Release --filter 'FullyQualifiedName~WebViewBridgeAndAssetsTests'
dotnet test tests/MailChecker.Tests -c Release --filter 'FullyQualifiedName~LinuxTrayAndIconTests|FullyQualifiedName~LinuxPlatformAndXdgTests'
dotnet test tests/MailChecker.Tests -c Release --filter 'FullyQualifiedName~MacTrayAndIconTests|FullyQualifiedName~MacPlatformAndPathsTests'
mise exec -- npm --prefix src/MailChecker.Web run typecheck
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

## Release

1. Match `Version` and `InformationalVersion` in [Directory.Build.props](../Directory.Build.props) with the web package version. Update the numeric assembly and file versions, npm lockfile, versioned documentation examples and the explicit version assertions in [AppLifecycleAndPathsTests.cs](../tests/MailChecker.Tests/AppLifecycleAndPathsTests.cs) together.
2. Run the first-build checks. For local packaging, follow the [Windows publish commands](../README.md#building-testing-and-publishing) and [Linux packaging guide](LINUX.md#building-reproducible-release-packages-locally-targz-and-deb). Use `--skip-web` only with fresh assets and the bundled package manifest.
3. Run the [Release workflow](../.github/workflows/release.yml) manually for a dry run. Inspect the `mailchecker-release-dry-run` artifact and verify `sha256sum -c SHA256SUMS` from the extracted bundle.
4. To publish Windows and Linux releases, push a matching `vX.Y.Z` tag on the tested commit. A prerelease tag such as `vX.Y.Z-rc.1` accepts either the base or full prerelease project version. Tag pushes publish both Windows binaries, Linux packages, legal files and checksums to GitHub Releases.
5. For experimental macOS DMGs (without risking Windows/Linux releases), run [`.github/workflows/macos.yml`](../.github/workflows/macos.yml) via `workflow_dispatch` (with `publish_mode` set to `none`, `attach-to-release`, or `create-prerelease`) or push a dedicated `macos-vX.Y.Z-exp.1` tag. Regular branches and non-`-exp.N` tags use the native dual-runner matrix, whereas `macos-vX.Y.Z-exp.N` tags use a `macos-15-intel` fallback (full native Intel tests + DMG smoke, with Apple Silicon `arm64` marked **cross-built on Intel, not launch-tested on Apple Silicon** alongside Gatekeeper/unnotarized warnings). See [macOS Experimental guide](MACOS.md).
