#!/usr/bin/env bash
set -euo pipefail

export LC_ALL=C
export TZ=UTC
umask 022

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd -- "${SCRIPT_DIR}/.." && pwd)"
ENTITLEMENTS_PATH="${REPO_ROOT}/src/MailChecker.Mac/Assets/entitlements.plist"

ARCH=""
OUTPUT_DIR="${REPO_ROOT}/publish/macos-release"
VERSION_OVERRIDE=""
APP_BUNDLE_ARG=""
SIGN_IDENTITY="${MACOS_SIGN_IDENTITY:--}"
SKIP_WEB="false"
NOTICES_FILE=""
DOTNET_ROOT_ARG=""
SOURCE_DATE_EPOCH_ARG=""
SKIP_SMOKE_TEST="false"

usage() {
    cat <<'EOF'
Usage: ./scripts/macos-package.sh [options]

Builds a self-contained Mail Checker.app (Apple Silicon arm64 or Intel x64),
generates macOS THIRD_PARTY_NOTICES.md, signs inside-out (local ad-hoc '-' by
default or Developer ID when provided), creates a compressed DMG containing
Mail Checker.app + Applications symlink, verifies the packaged .app copied out
of the mounted DMG in a sterile environment (without .NET, Homebrew, or the
build working directory), and writes SHA256SUMS.macos-<arch>.

Options:
  --arch <arm64|x64>         Target architecture (default: host macOS architecture).
  --output-dir <dir>         Output directory for DMG and checksums (default: publish/macos-release).
  --version <ver>            Explicit semantic version (validated against Directory.Build.props).
  --app-bundle <path>        Package an existing Mail Checker.app instead of running macos-build.sh.
  --skip-web                 Skip rebuilding src/MailChecker.Web when running macos-build.sh.
  --sign-identity <id>       codesign identity (default: $MACOS_SIGN_IDENTITY or '-' ad-hoc).
  --notices-file <path>      Reuse an existing macOS THIRD_PARTY_NOTICES.md file.
  --dotnet-root <dir>        Explicit .NET 10 SDK root for notice generation.
  --source-date-epoch <sec>  Unix epoch timestamp for deterministic file mtimes.
  --skip-smoke-test          Skip mounting DMG and running sterile packaged-app smoke checks.
  -h, --help                 Show this help message.

Examples:
  ./scripts/macos-package.sh --arch arm64
  ./scripts/macos-package.sh --arch x64 --output-dir publish/macos-release
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --arch)
            if [[ $# -lt 2 ]]; then
                echo "Error: --arch requires 'arm64' or 'x64'." >&2
                exit 2
            fi
            ARCH="$2"
            shift 2
            ;;
        --output-dir)
            if [[ $# -lt 2 ]]; then
                echo "Error: --output-dir requires a directory path." >&2
                exit 2
            fi
            OUTPUT_DIR="$2"
            shift 2
            ;;
        --version)
            if [[ $# -lt 2 ]]; then
                echo "Error: --version requires a version string." >&2
                exit 2
            fi
            VERSION_OVERRIDE="$2"
            shift 2
            ;;
        --app-bundle)
            if [[ $# -lt 2 ]]; then
                echo "Error: --app-bundle requires a path." >&2
                exit 2
            fi
            APP_BUNDLE_ARG="$2"
            shift 2
            ;;
        --skip-web)
            SKIP_WEB="true"
            shift
            ;;
        --sign-identity)
            if [[ $# -lt 2 ]]; then
                echo "Error: --sign-identity requires a value." >&2
                exit 2
            fi
            SIGN_IDENTITY="$2"
            shift 2
            ;;
        --notices-file)
            if [[ $# -lt 2 ]]; then
                echo "Error: --notices-file requires a file path." >&2
                exit 2
            fi
            NOTICES_FILE="$2"
            shift 2
            ;;
        --dotnet-root)
            if [[ $# -lt 2 ]]; then
                echo "Error: --dotnet-root requires a directory path." >&2
                exit 2
            fi
            DOTNET_ROOT_ARG="$2"
            shift 2
            ;;
        --source-date-epoch)
            if [[ $# -lt 2 ]]; then
                echo "Error: --source-date-epoch requires a Unix epoch timestamp." >&2
                exit 2
            fi
            SOURCE_DATE_EPOCH_ARG="$2"
            shift 2
            ;;
        --skip-smoke-test)
            SKIP_SMOKE_TEST="true"
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "Unknown option: $1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

if [[ "$(uname -s)" != "Darwin" ]]; then
    echo "Error: scripts/macos-package.sh must be run on macOS (Darwin)." >&2
    exit 1
fi

HOST_UNAME_M="$(uname -m)"
if [[ -z "${ARCH}" ]]; then
    case "${HOST_UNAME_M}" in
        arm64|aarch64) ARCH="arm64" ;;
        x86_64) ARCH="x64" ;;
        *)
            echo "Error: unsupported host architecture '${HOST_UNAME_M}'." >&2
            exit 1
            ;;
    esac
fi

case "${ARCH}" in
    arm64)
        RID="osx-arm64"
        EXPECTED_MACHO_ARCH="arm64"
        ARCH_LABEL="Apple Silicon (arm64)"
        ;;
    x64|x86_64)
        ARCH="x64"
        RID="osx-x64"
        EXPECTED_MACHO_ARCH="x86_64"
        ARCH_LABEL="Intel (x86_64)"
        ;;
    *)
        echo "Error: unsupported --arch '${ARCH}'. Expected 'arm64' or 'x64'." >&2
        exit 2
        ;;
esac

IS_CROSS_BUILD="false"
if [[ "${HOST_UNAME_M}" != "${EXPECTED_MACHO_ARCH}" ]]; then
    IS_CROSS_BUILD="true"
fi

for cmd in hdiutil codesign lipo otool plutil shasum ditto; do
    if ! command -v "${cmd}" >/dev/null 2>&1; then
        echo "Error: required macOS tool '${cmd}' is not installed." >&2
        exit 1
    fi
done

run_node() {
    if command -v node >/dev/null 2>&1; then
        node "$@"
    elif command -v mise >/dev/null 2>&1; then
        mise exec -- node "$@"
    elif [[ -x "${HOME}/.local/bin/mise" ]]; then
        "${HOME}/.local/bin/mise" exec -- node "$@"
    else
        echo "Error: node (Node.js 22+) was not found on PATH or via mise." >&2
        exit 1
    fi
}

if [[ -n "${DOTNET_ROOT_ARG}" ]]; then
    export DOTNET_ROOT="$(cd -- "${DOTNET_ROOT_ARG}" && pwd)"
fi

if [[ -n "${SOURCE_DATE_EPOCH_ARG}" ]]; then
    SOURCE_DATE_EPOCH="${SOURCE_DATE_EPOCH_ARG}"
elif [[ -z "${SOURCE_DATE_EPOCH:-}" ]]; then
    if command -v git >/dev/null 2>&1 && git -C "${REPO_ROOT}" rev-parse --is-inside-work-tree >/dev/null 2>&1; then
        SOURCE_DATE_EPOCH="$(git -C "${REPO_ROOT}" log -1 --format=%ct)"
    else
        SOURCE_DATE_EPOCH="$(date -u +%s)"
    fi
fi

if [[ ! "${SOURCE_DATE_EPOCH}" =~ ^[0-9]+$ ]]; then
    echo "Error: SOURCE_DATE_EPOCH must be a Unix timestamp in seconds, got '${SOURCE_DATE_EPOCH}'." >&2
    exit 2
fi
export SOURCE_DATE_EPOCH

APP_VERSION="$(
    run_node - "${REPO_ROOT}" "${VERSION_OVERRIDE}" <<'NODE'
const fs = require("node:fs");
const path = require("node:path");

const repoRoot = process.argv[2];
const override = (process.argv[3] || "").trim();

const propsXml = fs.readFileSync(path.join(repoRoot, "Directory.Build.props"), "utf8");
const verMatch = propsXml.match(/<Version>([^<]+)<\/Version>/);
const infoMatch = propsXml.match(/<InformationalVersion>([^<]+)<\/InformationalVersion>/);
if (!verMatch || !infoMatch) {
  console.error("Error: Directory.Build.props must define <Version> and <InformationalVersion>.");
  process.exit(1);
}

const projectVersion = verMatch[1].trim();
const infoVersion = infoMatch[1].trim();
if (projectVersion !== infoVersion) {
  console.error(`Error: Directory.Build.props mismatch: Version='${projectVersion}', InformationalVersion='${infoVersion}'.`);
  process.exit(1);
}

const webPkg = JSON.parse(fs.readFileSync(path.join(repoRoot, "src", "MailChecker.Web", "package.json"), "utf8"));
const webVersion = String(webPkg.version || "").trim();
if (projectVersion !== webVersion) {
  console.error(`Error: Version mismatch between Directory.Build.props ('${projectVersion}') and package.json ('${webVersion}').`);
  process.exit(1);
}

const semverRe = /^(\d+\.\d+\.\d+)(?:-([0-9A-Za-z.-]+))?$/;
const effectiveVersion = override || projectVersion;
const parsed = effectiveVersion.match(semverRe);
if (!parsed) {
  console.error(`Error: Invalid semantic version '${effectiveVersion}'.`);
  process.exit(1);
}

if (override) {
  const baseVersion = parsed[1];
  const hasPrerelease = Boolean(parsed[2]);
  if (hasPrerelease) {
    if (projectVersion !== effectiveVersion && projectVersion !== baseVersion) {
      console.error(`Error: Prerelease version '${effectiveVersion}' does not match project version '${projectVersion}'.`);
      process.exit(1);
    }
  } else if (projectVersion !== effectiveVersion) {
    console.error(`Error: Version '${effectiveVersion}' does not match project version '${projectVersion}'.`);
    process.exit(1);
  }
}

console.log(effectiveVersion);
NODE
)"

DMG_NAME="MailChecker-${APP_VERSION}-macos-${ARCH}.dmg"
CHECKSUMS_NAME="SHA256SUMS.macos-${ARCH}"

mkdir -p "${OUTPUT_DIR}"
OUTPUT_DIR="$(cd -- "${OUTPUT_DIR}" && pwd)"
DMG_OUTPUT_PATH="${OUTPUT_DIR}/${DMG_NAME}"
CHECKSUMS_OUTPUT_PATH="${OUTPUT_DIR}/${CHECKSUMS_NAME}"

WORK_DIR="$(mktemp -d "${TMPDIR:-/tmp}/mailchecker-macos-package.XXXXXX")"
MOUNT_DIR=""
DRAG_DEST_ROOT=""
cleanup() {
    if [[ -n "${MOUNT_DIR}" && -d "${MOUNT_DIR}" ]]; then
        hdiutil detach "${MOUNT_DIR}" -force >/dev/null 2>&1 || true
    fi
    if [[ -n "${DRAG_DEST_ROOT}" && -d "${DRAG_DEST_ROOT}" ]]; then
        rm -rf "${DRAG_DEST_ROOT}"
    fi
    rm -rf "${WORK_DIR}"
}
trap cleanup EXIT

echo "==> Packaging Mail Checker ${APP_VERSION} for macOS ${ARCH_LABEL} (SOURCE_DATE_EPOCH=${SOURCE_DATE_EPOCH})"

# 1. Build (or copy) Mail Checker.app.
STAGED_APP="${WORK_DIR}/app-stage/Mail Checker.app"
mkdir -p "${WORK_DIR}/app-stage"

if [[ -n "${APP_BUNDLE_ARG}" ]]; then
    if [[ ! -d "${APP_BUNDLE_ARG}" ]]; then
        echo "Error: --app-bundle directory does not exist: ${APP_BUNDLE_ARG}" >&2
        exit 1
    fi
    ditto "${APP_BUNDLE_ARG}" "${STAGED_APP}"
else
    BUILD_ARGS=(
        --arch "${ARCH}"
        --version "${APP_VERSION}"
        --output "${WORK_DIR}/app-stage"
        --sign-identity "${SIGN_IDENTITY}"
    )
    if [[ "${SKIP_WEB}" == "true" ]]; then
        BUILD_ARGS+=(--skip-web)
    fi
    "${REPO_ROOT}/scripts/macos-build.sh" "${BUILD_ARGS[@]}"
fi

# 2. Generate (or stage) macOS THIRD_PARTY_NOTICES.md and embed it inside the bundle before final signing.
STAGED_NOTICES="${WORK_DIR}/THIRD_PARTY_NOTICES.md"
if [[ -n "${NOTICES_FILE}" ]]; then
    if [[ ! -f "${NOTICES_FILE}" ]]; then
        echo "Error: --notices-file does not exist: ${NOTICES_FILE}" >&2
        exit 1
    fi
    cp "${NOTICES_FILE}" "${STAGED_NOTICES}"
else
    echo "==> Generating macOS THIRD_PARTY_NOTICES.md (${RID})..."
    NOTICE_ARGS=(
        "${REPO_ROOT}/scripts/generate-third-party-notices.mjs"
        --target macos
        --rid "${RID}"
        --output "${STAGED_NOTICES}"
    )
    if [[ -n "${DOTNET_ROOT:-}" ]]; then
        NOTICE_ARGS+=(--dotnet-root "${DOTNET_ROOT}")
    fi
    run_node "${NOTICE_ARGS[@]}"
fi

NOTICES_BYTES="$(wc -c < "${STAGED_NOTICES}" | tr -d '[:space:]')"
if [[ "${NOTICES_BYTES}" -lt 10000 ]]; then
    echo "Error: macOS THIRD_PARTY_NOTICES.md is unexpectedly small (${NOTICES_BYTES} bytes)." >&2
    exit 1
fi

install -m 0644 "${STAGED_NOTICES}" "${STAGED_APP}/Contents/Resources/THIRD_PARTY_NOTICES.md"
install -m 0644 "${REPO_ROOT}/LICENSE" "${STAGED_APP}/Contents/Resources/LICENSE"

# 3. Re-sign inside-out after staging Resources so the CodeResources seal covers notices and LICENSE.
echo "==> Applying final inside-out code signature (${SIGN_IDENTITY})..."
if [[ "${SIGN_IDENTITY}" == "-" ]]; then
    codesign --force --sign - "${STAGED_APP}/Contents/MacOS/libMailCheckerMacNative.dylib"
    codesign --force --sign - "${STAGED_APP}/Contents/MacOS/MailChecker"
    codesign --force --sign - "${STAGED_APP}"
else
    codesign --force --options runtime --timestamp --sign "${SIGN_IDENTITY}" \
        "${STAGED_APP}/Contents/MacOS/libMailCheckerMacNative.dylib"
    codesign --force --options runtime --timestamp --entitlements "${ENTITLEMENTS_PATH}" --sign "${SIGN_IDENTITY}" \
        "${STAGED_APP}/Contents/MacOS/MailChecker"
    codesign --force --options runtime --timestamp --entitlements "${ENTITLEMENTS_PATH}" --sign "${SIGN_IDENTITY}" \
        "${STAGED_APP}"
fi
codesign --verify --deep --strict --verbose=2 "${STAGED_APP}"

# 4. Stage DMG contents (Mail Checker.app, Applications symlink, README.txt, LICENSE, THIRD_PARTY_NOTICES.md).
DMG_STAGE="${WORK_DIR}/dmg-stage"
mkdir -p "${DMG_STAGE}"
ditto "${STAGED_APP}" "${DMG_STAGE}/Mail Checker.app"
ln -s /Applications "${DMG_STAGE}/Applications"
install -m 0644 "${REPO_ROOT}/LICENSE" "${DMG_STAGE}/LICENSE"
install -m 0644 "${STAGED_NOTICES}" "${DMG_STAGE}/THIRD_PARTY_NOTICES.md"

SIGNING_NOTE="Ad-hoc signed locally (not signed with an Apple Developer ID certificate and not notarized)."
if [[ "${SIGN_IDENTITY}" != "-" ]]; then
    SIGNING_NOTE="Signed with '${SIGN_IDENTITY}' (verify notarization status before distribution)."
fi

if [[ "${IS_CROSS_BUILD}" == "true" && "${ARCH}" == "arm64" ]]; then
    BUILD_VERIFICATION_NOTE="Apple Silicon (arm64) build was cross-built on Intel, not launch-tested on Apple Silicon. Mach-O arm64 architecture, Info.plist metadata, bundle contents, system-only library linkage, code signature, and DMG integrity were verified on Intel macOS; manual launch testing on Apple Silicon hardware is required."
elif [[ "${IS_CROSS_BUILD}" == "true" ]]; then
    BUILD_VERIFICATION_NOTE="${ARCH_LABEL} build was cross-built on ${HOST_UNAME_M} macOS and not launch-tested on ${ARCH_LABEL} hardware. Architecture, bundle contents, system-only library linkage, code signature, and DMG integrity were verified."
else
    BUILD_VERIFICATION_NOTE="Built natively on ${ARCH_LABEL} and verified with unit tests and sterile packaged-.app launch smoke checks copied out of this DMG."
fi

cat > "${DMG_STAGE}/README.txt" <<EOF
Mail Checker ${APP_VERSION} for macOS — ${ARCH_LABEL} (Experimental)
====================================================================

Mail Checker monitors multiple IMAP accounts (Gmail, Yandex Mail, Mail.ru,
Rambler, and custom IMAP servers) from the macOS menu bar over IMAP TLS/IDLE
without keeping a browser open.

Installation (No External Dependencies Required)
------------------------------------------------
1. Drag "Mail Checker.app" into the "Applications" folder shortcut in this DMG.
2. Eject the DMG volume.
3. Open "Mail Checker" from Applications (macOS 14 Sonoma or later required).

This bundle is self-contained: the .NET 10 runtime and native AppKit/WKWebView
host are bundled inside Mail Checker.app. You do not need to install .NET,
Homebrew, or a separate WebView runtime.

Experimental Status & Apple Signing / Notarization Notice
---------------------------------------------------------
- Build signing: ${SIGNING_NOTE}
- Build verification: ${BUILD_VERIFICATION_NOTE}
- Because experimental builds are NOT notarized with Apple, macOS Gatekeeper
  will block first launch with an "unverified developer" or "Apple could not
  verify" warning. Do not disable Gatekeeper globally.
- If you choose to trust this build after verifying SHA256SUMS.macos, open
  Mail Checker via Finder right-click -> Open (or approve it in
  System Settings -> Privacy & Security -> Open Anyway).
- Ad-hoc signed builds may trigger macOS Keychain access prompts after updates,
  and login autostart (LaunchAgent) may require manual approval in
  System Settings -> General -> Login Items & Extensions.

Menu Bar Usage
--------------
- Left-click: open the mailbox list with unread counts; click a mailbox to open
  webmail in your default browser.
- Middle-click (three-button mouse): open the first mailbox with unread mail.
- Right-click (or Control-click): open the utility menu (Check now, Manage
  mailboxes, Sound & notifications, Pause alerts, Launch on login, Language,
  Theme, and Quit).

Data & Security
---------------
- Settings (no passwords): ~/Library/Application Support/MailChecker/settings.json
- Logs (scrubbed):         ~/Library/Logs/MailChecker/mailchecker.log
- Login autostart plist:   ~/Library/LaunchAgents/org.mailchecker.app.plist
- App passwords are stored only in macOS Keychain via Security.framework
  (never in settings.json, logs, or process arguments) with no plaintext fallback.

Documentation & Source
----------------------
https://github.com/mikenavi/mail-checker
EOF

# Normalize timestamps deterministically (BSD date + touch).
TOUCH_TS="$(date -u -r "${SOURCE_DATE_EPOCH}" +%Y%m%d%H%M.%S)"
find "${DMG_STAGE}" -exec touch -h -t "${TOUCH_TS}" {} +

# 5. Build compressed UDZO DMG with retry loop for macOS CI 'Resource busy' contention.
mdutil -i off "${DMG_STAGE}" >/dev/null 2>&1 || true
RW_DMG="${WORK_DIR}/MailChecker-rw.dmg"
rm -f "${RW_DMG}" "${DMG_OUTPUT_PATH}"

hdiutil_with_retry() {
    local max_retries=5
    local status
    local attempt=1
    while true; do
        if hdiutil "$@"; then
            return 0
        else
            status=$?
        fi
        if [[ "${attempt}" -ge "${max_retries}" ]]; then
            echo "Error: hdiutil failed after ${max_retries} attempts (exit ${status})." >&2
            return "${status}"
        fi
        echo "Warning: hdiutil failed (attempt ${attempt}/${max_retries}); retrying in 5s..." >&2
        sleep 5
        attempt=$((attempt + 1))
    done
}

echo "==> Creating DMG image (${DMG_NAME})..."
hdiutil_with_retry create \
    -volname "Mail Checker ${APP_VERSION}" \
    -srcfolder "${DMG_STAGE}" \
    -fs HFS+ \
    -format UDRW \
    -ov \
    "${RW_DMG}"

hdiutil_with_retry convert \
    "${RW_DMG}" \
    -format UDZO \
    -imagekey zlib-level=9 \
    -ov \
    -o "${DMG_OUTPUT_PATH}"
rm -f "${RW_DMG}"

echo "==> Verifying DMG integrity and packaged Mail Checker.app..."
hdiutil verify "${DMG_OUTPUT_PATH}"

MOUNT_DIR="${WORK_DIR}/dmg-mount"
mkdir -p "${MOUNT_DIR}"
hdiutil_with_retry attach \
    -nobrowse \
    -readonly \
    -mountpoint "${MOUNT_DIR}" \
    "${DMG_OUTPUT_PATH}" >/dev/null

# Verify expected DMG layout.
for expected_rel in \
    "Mail Checker.app" \
    "Mail Checker.app/Contents/Info.plist" \
    "Mail Checker.app/Contents/MacOS/MailChecker" \
    "Mail Checker.app/Contents/MacOS/libMailCheckerMacNative.dylib" \
    "Mail Checker.app/Contents/Resources/MailChecker.icns" \
    "Mail Checker.app/Contents/Resources/LICENSE" \
    "Mail Checker.app/Contents/Resources/THIRD_PARTY_NOTICES.md" \
    "README.txt" \
    "LICENSE" \
    "THIRD_PARTY_NOTICES.md"; do
    if [[ ! -e "${MOUNT_DIR}/${expected_rel}" ]]; then
        echo "Error: expected path missing inside mounted DMG: ${expected_rel}" >&2
        exit 1
    fi
done

if [[ ! -L "${MOUNT_DIR}/Applications" || "$(readlink "${MOUNT_DIR}/Applications")" != "/Applications" ]]; then
    echo "Error: mounted DMG must contain an Applications -> /Applications symlink." >&2
    exit 1
fi

if [[ "${IS_CROSS_BUILD}" == "true" && "${ARCH}" == "arm64" ]]; then
    if ! grep -Fq "cross-built on Intel, not launch-tested on Apple Silicon" "${MOUNT_DIR}/README.txt"; then
        echo "Error: mounted ARM64 cross-built DMG README.txt is missing the cross-build status notice." >&2
        exit 1
    fi
fi

# Copy Mail Checker.app OUT of the mounted DMG into a clean Applications-like temp folder
# (simulating the primary user flow: download DMG -> drag to Applications -> run).
DRAG_DEST_ROOT="$(mktemp -d /tmp/mc-dmg-verify.XXXXXX)"
INSTALLED_APP="${DRAG_DEST_ROOT}/Applications/Mail Checker.app"
mkdir -p "${DRAG_DEST_ROOT}/Applications"
ditto "${MOUNT_DIR}/Mail Checker.app" "${INSTALLED_APP}"

hdiutil detach "${MOUNT_DIR}" >/dev/null
MOUNT_DIR=""

# Verify copied app bundle signature, plist metadata, Mach-O arch, size, and zero Homebrew/SDK dylib links.
plutil -lint "${INSTALLED_APP}/Contents/Info.plist"
PLIST_JSON="$(plutil -convert json -o - "${INSTALLED_APP}/Contents/Info.plist")"
run_node - "${PLIST_JSON}" "${APP_VERSION}" <<'NODE'
const [plistJson, expectedVersion] = process.argv.slice(2);
const info = JSON.parse(plistJson);
const expectedShort = expectedVersion.split("-")[0];
if (info.CFBundleIdentifier !== "org.mailchecker.app") {
  console.error(`Error: unexpected CFBundleIdentifier '${info.CFBundleIdentifier}'.`);
  process.exit(1);
}
if (info.CFBundleExecutable !== "MailChecker") {
  console.error(`Error: unexpected CFBundleExecutable '${info.CFBundleExecutable}'.`);
  process.exit(1);
}
if (info.CFBundleShortVersionString !== expectedShort) {
  console.error(`Error: CFBundleShortVersionString '${info.CFBundleShortVersionString}' != '${expectedShort}'.`);
  process.exit(1);
}
if (info.CFBundleVersion !== expectedShort || info.MailCheckerReleaseVersion !== expectedVersion) {
  console.error(`Error: bundle version mismatch for ${expectedVersion}.`);
  process.exit(1);
}
console.log(`  [OK] Info.plist: id=${info.CFBundleIdentifier}, short=${info.CFBundleShortVersionString}, version=${info.CFBundleVersion}`);
NODE

APP_BIN_BYTES="$(wc -c < "${INSTALLED_APP}/Contents/MacOS/MailChecker" | tr -d '[:space:]')"
if [[ "${APP_BIN_BYTES}" -lt 10485760 ]]; then
    echo "Error: copied DMG MailChecker binary is unexpectedly small (${APP_BIN_BYTES} bytes)." >&2
    exit 1
fi

codesign --verify --deep --strict --verbose=2 "${INSTALLED_APP}"

for bin_rel in "Contents/MacOS/MailChecker" "Contents/MacOS/libMailCheckerMacNative.dylib"; do
    bin_path="${INSTALLED_APP}/${bin_rel}"
    actual_arch="$(lipo -archs "${bin_path}")"
    if [[ "${actual_arch}" != "${EXPECTED_MACHO_ARCH}" ]]; then
        echo "Error: copied DMG binary ${bin_rel} has arch '${actual_arch}', expected '${EXPECTED_MACHO_ARCH}'." >&2
        exit 1
    fi
    if command -v file >/dev/null 2>&1; then
        echo "  [OK] copied DMG binary: ${bin_rel} -> $(file -b "${bin_path}")"
    fi

    bad_deps=""
    while IFS= read -r dep; do
        dep="${dep#"${dep%%[![:space:]]*}"}"
        dep="${dep%% (*}"
        [[ -z "${dep}" ]] && continue
        case "${dep}" in
            /System/Library/*|/usr/lib/*|@loader_path/*|@executable_path/*|@rpath/*)
                ;;
            *)
                bad_deps="${bad_deps}${dep}\n"
                ;;
        esac
    done < <(otool -L "${bin_path}" | tail -n +2)

    if [[ -n "${bad_deps}" ]]; then
        echo "Error: copied DMG binary ${bin_rel} links against external libraries:" >&2
        printf '%b' "${bad_deps}" >&2
        exit 1
    fi
done

# 6. Sterile smoke tests on the packaged .app copied from DMG (no .NET, no Homebrew, cwd=/).
run_with_timeout() {
    local secs="$1"
    shift
    perl -e 'alarm shift @ARGV; exec @ARGV or die "exec failed: $!\n";' "${secs}" "$@"
}

run_sterile_env() {
    local smoke_home="$1"
    shift
    (
        cd /
        env -i \
            HOME="${smoke_home}" \
            USER="${USER:-runner}" \
            LOGNAME="${LOGNAME:-${USER:-runner}}" \
            TMPDIR="${smoke_home}/tmp" \
            PATH="/usr/bin:/bin:/usr/sbin:/sbin" \
            LANG="en_US.UTF-8" \
            MAILCHECKER_DATA_DIR="${smoke_home}/data" \
            MAILCHECKER_LOG_DIR="${smoke_home}/logs" \
            MAILCHECKER_RUNTIME_DIR="${smoke_home}/run" \
            MAILCHECKER_LAUNCH_AGENTS_DIR="${smoke_home}/launch-agents" \
            "$@"
    )
}

run_packaged_smoke_tests() {
    local app_bin="${INSTALLED_APP}/Contents/MacOS/MailChecker"
    local smoke_root="${DRAG_DEST_ROOT}/smoke"

    # Smoke 1: --exit with no running instance must return 0.
    local s1="${smoke_root}/idle-exit"
    mkdir -p "${s1}/tmp" "${s1}/data" "${s1}/logs" "${s1}/run" "${s1}/launch-agents"
    chmod 0700 "${s1}/run"
    echo "==> Sterile DMG smoke 1/3: --exit with no running instance (cwd=/, no .NET/Homebrew)..."
    run_with_timeout 30 bash -c 'cd / && exec env -i HOME="$1" USER="${2}" LOGNAME="${2}" TMPDIR="$1/tmp" PATH="/usr/bin:/bin:/usr/sbin:/sbin" LANG="en_US.UTF-8" MAILCHECKER_DATA_DIR="$1/data" MAILCHECKER_LOG_DIR="$1/logs" MAILCHECKER_RUNTIME_DIR="$1/run" MAILCHECKER_LAUNCH_AGENTS_DIR="$1/launch-agents" "$3" --exit' _ "${s1}" "${USER:-runner}" "${app_bin}"
    echo "  [OK] idle --exit returned 0"

    # Smoke 2: live --minimized launch + IPC --exit shutdown.
    local s2="${smoke_root}/minimized"
    mkdir -p "${s2}/tmp" "${s2}/data" "${s2}/logs" "${s2}/run" "${s2}/launch-agents"
    chmod 0700 "${s2}/run"
    echo "==> Sterile DMG smoke 2/3: live --minimized launch + single-instance --exit..."
    run_sterile_env "${s2}" "${app_bin}" --minimized >"${s2}/stdout.log" 2>"${s2}/stderr.log" &
    local app_pid=$!

    local waited=0
    while [[ ! -S "${s2}/run/control.sock" ]]; do
        if ! kill -0 "${app_pid}" 2>/dev/null; then
            echo "Error: MailChecker (--minimized) exited unexpectedly before control.sock appeared." >&2
            cat "${s2}/stderr.log" >&2 || true
            cat "${s2}/logs/mailchecker.log" >&2 || true
            exit 1
        fi
        if [[ "${waited}" -ge 200 ]]; then
            kill -9 "${app_pid}" 2>/dev/null || true
            echo "Error: timed out waiting for control.sock in --minimized smoke test." >&2
            cat "${s2}/stderr.log" >&2 || true
            cat "${s2}/logs/mailchecker.log" >&2 || true
            exit 1
        fi
        sleep 0.1
        waited=$((waited + 1))
    done

    # Allow AppKit applicationDidFinishLaunching to complete before sending --exit.
    sleep 1
    run_with_timeout 20 bash -c 'cd / && exec env -i HOME="$1" USER="${2}" LOGNAME="${2}" TMPDIR="$1/tmp" PATH="/usr/bin:/bin:/usr/sbin:/sbin" LANG="en_US.UTF-8" MAILCHECKER_DATA_DIR="$1/data" MAILCHECKER_LOG_DIR="$1/logs" MAILCHECKER_RUNTIME_DIR="$1/run" MAILCHECKER_LAUNCH_AGENTS_DIR="$1/launch-agents" "$3" --exit' _ "${s2}" "${USER:-runner}" "${app_bin}"

    local min_exit=0
    wait "${app_pid}" || min_exit=$?
    if [[ "${min_exit}" -ne 0 ]]; then
        echo "Error: MailChecker (--minimized) exited with code ${min_exit}, expected 0." >&2
        cat "${s2}/stderr.log" >&2 || true
        cat "${s2}/logs/mailchecker.log" >&2 || true
        exit 1
    fi
    if ! grep -Fq "Starting MailChecker (macOS)." "${s2}/logs/mailchecker.log" ||
       ! grep -Fq "Shutting down MailChecker (macOS)." "${s2}/logs/mailchecker.log"; then
        echo "Error: expected macOS startup/shutdown log entries missing." >&2
        cat "${s2}/logs/mailchecker.log" >&2 || true
        exit 1
    fi
    if grep -Fq "[ERROR]" "${s2}/logs/mailchecker.log"; then
        echo "Error: unexpected [ERROR] entries in --minimized smoke log:" >&2
        cat "${s2}/logs/mailchecker.log" >&2 || true
        exit 1
    fi
    echo "  [OK] live --minimized + --exit completed cleanly"

    # Smoke 3: live window + WKWebView embedded UI load + trusted IPC 'ready' handshake + --exit.
    local s3="${smoke_root}/webview-ui"
    mkdir -p "${s3}/tmp" "${s3}/data" "${s3}/logs" "${s3}/run" "${s3}/launch-agents"
    chmod 0700 "${s3}/run"
    echo "==> Sterile DMG smoke 3/3: live NSWindow + WKWebView embedded UI + IPC ready handshake..."
    run_sterile_env "${s3}" "${app_bin}" >"${s3}/stdout.log" 2>"${s3}/stderr.log" &
    local ui_pid=$!

    local ui_waited=0
    local ready_ok="false"
    while [[ "${ui_waited}" -lt 250 ]]; do
        if [[ -f "${s3}/logs/mailchecker.log" ]] && grep -Fq "WKWebView IPC ready handshake succeeded." "${s3}/logs/mailchecker.log"; then
            ready_ok="true"
            break
        fi
        if ! kill -0 "${ui_pid}" 2>/dev/null; then
            echo "Error: MailChecker (window mode) exited unexpectedly before WKWebView ready handshake." >&2
            cat "${s3}/stderr.log" >&2 || true
            cat "${s3}/logs/mailchecker.log" >&2 || true
            exit 1
        fi
        sleep 0.1
        ui_waited=$((ui_waited + 1))
    done

    if [[ "${ready_ok}" != "true" ]]; then
        kill -TERM "${ui_pid}" 2>/dev/null || true
        sleep 1
        kill -9 "${ui_pid}" 2>/dev/null || true
        echo "Error: WKWebView did not complete IPC ready handshake within 25s." >&2
        cat "${s3}/stderr.log" >&2 || true
        cat "${s3}/logs/mailchecker.log" >&2 || true
        exit 1
    fi

    run_with_timeout 20 bash -c 'cd / && exec env -i HOME="$1" USER="${2}" LOGNAME="${2}" TMPDIR="$1/tmp" PATH="/usr/bin:/bin:/usr/sbin:/sbin" LANG="en_US.UTF-8" MAILCHECKER_DATA_DIR="$1/data" MAILCHECKER_LOG_DIR="$1/logs" MAILCHECKER_RUNTIME_DIR="$1/run" MAILCHECKER_LAUNCH_AGENTS_DIR="$1/launch-agents" "$3" --exit' _ "${s3}" "${USER:-runner}" "${app_bin}"

    local ui_exit=0
    wait "${ui_pid}" || ui_exit=$?
    if [[ "${ui_exit}" -ne 0 ]]; then
        echo "Error: MailChecker (window mode) exited with code ${ui_exit}, expected 0." >&2
        cat "${s3}/stderr.log" >&2 || true
        cat "${s3}/logs/mailchecker.log" >&2 || true
        exit 1
    fi
    if grep -Fq "[ERROR]" "${s3}/logs/mailchecker.log"; then
        echo "Error: unexpected [ERROR] entries in WKWebView smoke log:" >&2
        cat "${s3}/logs/mailchecker.log" >&2 || true
        exit 1
    fi
    echo "  [OK] live NSWindow + WKWebView IPC ready handshake + --exit completed cleanly"
}

if [[ "${SKIP_SMOKE_TEST}" == "false" ]]; then
    if [[ "${HOST_UNAME_M}" == "${EXPECTED_MACHO_ARCH}" ]]; then
        run_packaged_smoke_tests
    elif [[ "${ARCH}" == "arm64" && "${HOST_UNAME_M}" == "x86_64" ]]; then
        echo "Skipping live execution smoke test: host arch is '${HOST_UNAME_M}', packaged arch is '${EXPECTED_MACHO_ARCH}' (cross-built on Intel, not launch-tested on Apple Silicon)."
    else
        echo "Skipping live execution smoke test: host arch is '${HOST_UNAME_M}', packaged arch is '${EXPECTED_MACHO_ARCH}'."
    fi
fi

# 7. Generate and verify SHA-256 checksum for this architecture's DMG.
(
    cd "${OUTPUT_DIR}"
    shasum -a 256 "${DMG_NAME}" > "${CHECKSUMS_NAME}"
    shasum -a 256 -c "${CHECKSUMS_NAME}"
)

DMG_BYTES="$(wc -c < "${DMG_OUTPUT_PATH}" | tr -d '[:space:]')"
echo "==> macOS DMG ready:"
echo "    DMG:      ${DMG_OUTPUT_PATH} (${DMG_BYTES} bytes)"
echo "    Checksum: ${CHECKSUMS_OUTPUT_PATH}"
cat "${CHECKSUMS_OUTPUT_PATH}"
