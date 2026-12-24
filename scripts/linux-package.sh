#!/usr/bin/env bash
set -euo pipefail

export LC_ALL=C
export TZ=UTC
umask 022

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd -- "${SCRIPT_DIR}/.." && pwd)"

OUTPUT_DIR="${REPO_ROOT}/publish/linux-release"
VERSION_OVERRIDE=""
BINARY_PATH=""
SKIP_WEB="false"
SKIP_NOTICES="false"
NOTICES_FILE=""
DOTNET_ROOT_ARG=""
SOURCE_DATE_EPOCH_ARG=""
SKIP_SMOKE_TEST="false"
SKIP_RPM="false"

usage() {
    cat <<'EOF'
Usage: ./scripts/linux-package.sh [options]

Builds (or reuses) the self-contained single-file Linux x64 Mail Checker binary and
creates reproducible Linux release packages:
  - mailchecker-<version>-linux-x64.tar.gz       (portable self-contained archive)
  - mailchecker_<deb-version>_amd64.deb          (Debian/Ubuntu amd64 package)
  - mailchecker-<rpm-version>-1.x86_64.rpm       (Fedora/RHEL/openSUSE x86_64 package)
  - SHA256SUMS.linux                             (SHA-256 checksums for Linux packages)

Options:
  --output-dir <dir>         Directory for packaged release files (default: publish/linux-release).
  --version <ver>            Explicit semantic version (validated against Directory.Build.props).
  --binary <path>            Package an existing self-contained single-file linux-x64 mailchecker
                             binary instead of running scripts/linux-build.sh.
  --skip-web                 Skip rebuilding src/MailChecker.Web when running scripts/linux-build.sh.
  --notices-file <path>      Use an existing Linux THIRD_PARTY_NOTICES.md file.
  --skip-notices             Skip generating THIRD_PARTY_NOTICES.md (requires --notices-file).
  --dotnet-root <dir>        Explicit .NET 10 SDK root (for dotnet lookup and notice generation).
  --source-date-epoch <sec>  Unix timestamp for reproducible archive/package mtimes
                             (default: $SOURCE_DATE_EPOCH or HEAD git commit timestamp).
  --skip-rpm                 Skip building the .rpm package (for local dev machines without rpmbuild).
  --skip-smoke-test          Skip running headless 'mailchecker --exit' smoke checks.
  -h, --help                 Show this help message.

Examples:
  ./scripts/linux-package.sh
  ./scripts/linux-package.sh --output-dir publish/linux-release --source-date-epoch "$(git log -1 --format=%ct v1.3.0)"
  ./scripts/linux-package.sh --binary publish/linux-standalone/mailchecker --output-dir publish/linux-release
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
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
        --binary)
            if [[ $# -lt 2 ]]; then
                echo "Error: --binary requires a file path." >&2
                exit 2
            fi
            BINARY_PATH="$2"
            shift 2
            ;;
        --skip-web)
            SKIP_WEB="true"
            shift
            ;;
        --notices-file)
            if [[ $# -lt 2 ]]; then
                echo "Error: --notices-file requires a file path." >&2
                exit 2
            fi
            NOTICES_FILE="$2"
            shift 2
            ;;
        --skip-notices)
            SKIP_NOTICES="true"
            shift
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
        --skip-rpm)
            SKIP_RPM="true"
            shift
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

if [[ "${SKIP_NOTICES}" == "true" && -z "${NOTICES_FILE}" ]]; then
    echo "Error: --skip-notices requires --notices-file <path> so legal notices are never omitted." >&2
    exit 2
fi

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

for cmd in tar gzip dpkg-deb sha256sum md5sum ar; do
    if ! command -v "${cmd}" >/dev/null 2>&1; then
        echo "Error: required packaging tool '${cmd}' is not installed." >&2
        exit 1
    fi
done

if [[ "${SKIP_RPM}" == "false" ]]; then
    for cmd in rpmbuild rpm rpm2cpio cpio; do
        if ! command -v "${cmd}" >/dev/null 2>&1; then
            echo "Error: required RPM packaging tool '${cmd}' is not installed. Install 'rpm' (Debian/Ubuntu: sudo apt install rpm; Fedora: sudo dnf install rpm-build) or pass --skip-rpm for local .tar.gz/.deb-only builds." >&2
            exit 1
        fi
    done
fi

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

# Read and validate project versions from Directory.Build.props and src/MailChecker.Web/package.json.
VERSION_OUTPUT="$(
    run_node - "${REPO_ROOT}" "${VERSION_OVERRIDE}" <<'NODE'
const fs = require("node:fs");
const path = require("node:path");

const repoRoot = process.argv[2];
const override = (process.argv[3] || "").trim();

const propsPath = path.join(repoRoot, "Directory.Build.props");
const propsXml = fs.readFileSync(propsPath, "utf8");
const verMatch = propsXml.match(/<Version>([^<]+)<\/Version>/);
const infoMatch = propsXml.match(/<InformationalVersion>([^<]+)<\/InformationalVersion>/);
if (!verMatch || !infoMatch) {
  console.error("Error: Directory.Build.props must define <Version> and <InformationalVersion>.");
  process.exit(1);
}

const projectVersion = verMatch[1].trim();
const infoVersion = infoMatch[1].trim();
if (projectVersion !== infoVersion) {
  console.error(`Error: Directory.Build.props version mismatch: Version='${projectVersion}', InformationalVersion='${infoVersion}'.`);
  process.exit(1);
}

const webPkgPath = path.join(repoRoot, "src", "MailChecker.Web", "package.json");
const webPkg = JSON.parse(fs.readFileSync(webPkgPath, "utf8"));
const webVersion = String(webPkg.version || "").trim();
if (projectVersion !== webVersion) {
  console.error(`Error: Version mismatch between Directory.Build.props ('${projectVersion}') and src/MailChecker.Web/package.json ('${webVersion}').`);
  process.exit(1);
}

const semverRe = /^(\d+\.\d+\.\d+)(?:-([0-9A-Za-z.-]+))?$/;
const effectiveVersion = override || projectVersion;
const parsed = effectiveVersion.match(semverRe);
if (!parsed) {
  console.error(`Error: Invalid semantic version '${effectiveVersion}'. Expected X.Y.Z or X.Y.Z-prerelease.`);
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
    console.error(`Error: Version '${effectiveVersion}' does not match Directory.Build.props Version '${projectVersion}'.`);
    process.exit(1);
  }
}

// Debian policy (deb-version(5)): upstream version without a Debian revision must not contain '-',
// and '~' sorts before the final release (e.g., 1.3.0-rc.1 -> 1.3.0~rc.1).
let debVersion = parsed[1];
if (parsed[2]) {
  debVersion += "~" + parsed[2].replace(/-/g, ".");
}

console.log(effectiveVersion);
console.log(debVersion);
NODE
)"
mapfile -t VERSION_INFO <<< "${VERSION_OUTPUT}"

APP_VERSION="${VERSION_INFO[0]}"
DEB_VERSION="${VERSION_INFO[1]}"
RPM_VERSION="${DEB_VERSION}"
RPM_RELEASE="1"

TAR_ROOT_NAME="mailchecker-${APP_VERSION}-linux-x64"
TAR_NAME="${TAR_ROOT_NAME}.tar.gz"
DEB_NAME="mailchecker_${DEB_VERSION}_amd64.deb"
RPM_NAME="mailchecker-${RPM_VERSION}-${RPM_RELEASE}.x86_64.rpm"
CHECKSUMS_NAME="SHA256SUMS.linux"

mkdir -p "${OUTPUT_DIR}"
OUTPUT_DIR="$(cd -- "${OUTPUT_DIR}" && pwd)"
TAR_OUTPUT_PATH="${OUTPUT_DIR}/${TAR_NAME}"
DEB_OUTPUT_PATH="${OUTPUT_DIR}/${DEB_NAME}"
RPM_OUTPUT_PATH="${OUTPUT_DIR}/${RPM_NAME}"
CHECKSUMS_OUTPUT_PATH="${OUTPUT_DIR}/${CHECKSUMS_NAME}"

WORK_DIR="$(mktemp -d "${TMPDIR:-/tmp}/mailchecker-linux-package.XXXXXX")"
cleanup() {
    rm -rf "${WORK_DIR}"
}
trap cleanup EXIT

echo "==> Packaging Mail Checker ${APP_VERSION} (Debian ${DEB_VERSION}, RPM ${RPM_VERSION}-${RPM_RELEASE}, SOURCE_DATE_EPOCH=${SOURCE_DATE_EPOCH})"

# 1. Build or validate the self-contained single-file linux-x64 binary.
if [[ -n "${BINARY_PATH}" ]]; then
    if [[ ! -f "${BINARY_PATH}" ]]; then
        echo "Error: --binary path does not exist: ${BINARY_PATH}" >&2
        exit 1
    fi
    RESOLVED_BIN="$(cd -- "$(dirname -- "${BINARY_PATH}")" && pwd)/$(basename -- "${BINARY_PATH}")"
    echo "==> Using existing binary: ${RESOLVED_BIN}"
else
    BUILD_DIR="${WORK_DIR}/build"
    BUILD_ARGS=(
        --self-contained
        --single-file
        --output "${BUILD_DIR}"
    )
    if [[ "${SKIP_WEB}" == "true" ]]; then
        BUILD_ARGS+=(--skip-web)
    fi

    echo "==> Building self-contained single-file linux-x64 binary via scripts/linux-build.sh..."
    "${REPO_ROOT}/scripts/linux-build.sh" "${BUILD_ARGS[@]}"

    mapfile -t PUBLISHED_FILES < <(find "${BUILD_DIR}" -type f ! -name '*.xml' | sort)
    if [[ "${#PUBLISHED_FILES[@]}" -ne 1 || "$(basename -- "${PUBLISHED_FILES[0]}")" != "mailchecker" ]]; then
        echo "Error: single-file Linux publish must produce only 'mailchecker', found: ${PUBLISHED_FILES[*]:-(none)}" >&2
        exit 1
    fi
    RESOLVED_BIN="${PUBLISHED_FILES[0]}"
fi

# Verify ELF64 x86-64 binary and sanity-check size (self-contained single-file must exceed 10 MiB).
run_node - "${RESOLVED_BIN}" <<'NODE'
const fs = require("node:fs");
const binPath = process.argv[2];
const st = fs.statSync(binPath);
if (!st.isFile() || st.size < 10 * 1024 * 1024) {
  console.error(
    `Error: Expected a self-contained single-file linux-x64 binary (>10 MiB), got ${st.size} bytes at ${binPath}.`,
  );
  process.exit(1);
}
const fd = fs.openSync(binPath, "r");
const hdr = Buffer.alloc(20);
try {
  const bytesRead = fs.readSync(fd, hdr, 0, 20, 0);
  if (bytesRead < 20) {
    console.error(`Error: Binary too small to be an ELF executable: ${binPath}`);
    process.exit(1);
  }
} finally {
  fs.closeSync(fd);
}
const isElf = hdr[0] === 0x7f && hdr[1] === 0x45 && hdr[2] === 0x4c && hdr[3] === 0x46;
const elfClass = hdr[4]; // 2 = ELFCLASS64
const elfData = hdr[5];  // 1 = ELFDATA2LSB
const machine = hdr.readUInt16LE(18); // 0x3e = EM_X86_64
if (!isElf || elfClass !== 2 || elfData !== 1 || machine !== 0x3e) {
  console.error(
    `Error: Expected a 64-bit little-endian x86-64 ELF executable at ${binPath} (class=${elfClass}, data=${elfData}, machine=0x${machine.toString(16)}).`,
  );
  process.exit(1);
}
console.log(`Verified ELF64 x86-64 binary (${(st.size / (1024 * 1024)).toFixed(2)} MiB): ${binPath}`);
NODE

SOURCE_BIN_SHA256="$(sha256sum "${RESOLVED_BIN}" | awk '{print $1}')"
echo "Source single-file binary SHA-256: ${SOURCE_BIN_SHA256}"

# 2. Headless smoke-test (--exit) in isolated XDG runtime dirs so active user instances are untouched.
run_smoke_test() {
    local target_bin="$1"
    local label="$2"
    local smoke_home="${WORK_DIR}/smoke-${label}"
    mkdir -p "${smoke_home}/run" "${smoke_home}/config" "${smoke_home}/state" "${smoke_home}/cache" "${smoke_home}/data"
    chmod 0700 "${smoke_home}/run"

    local exit_code=0
    local timeout_prefix=()
    if command -v timeout >/dev/null 2>&1; then
        timeout_prefix=(timeout 30)
    fi

    "${timeout_prefix[@]}" env -u DISPLAY -u WAYLAND_DISPLAY \
        HOME="${smoke_home}" \
        XDG_RUNTIME_DIR="${smoke_home}/run" \
        XDG_CONFIG_HOME="${smoke_home}/config" \
        XDG_STATE_HOME="${smoke_home}/state" \
        XDG_CACHE_HOME="${smoke_home}/cache" \
        XDG_DATA_HOME="${smoke_home}/data" \
        "${target_bin}" --exit || exit_code=$?

    if [[ "${exit_code}" -ne 0 ]]; then
        echo "Error: smoke test '${target_bin} --exit' failed with exit code ${exit_code}." >&2
        exit 1
    fi
    echo "Smoke test passed (--exit returned 0): ${label}"
}

if [[ "${SKIP_SMOKE_TEST}" == "false" ]]; then
    echo "==> Running headless --exit smoke tests..."
    SMOKE_COPY="${WORK_DIR}/mailchecker-smoke"
    SMOKE_ALT="${WORK_DIR}/mailchecker-altname"
    cp "${RESOLVED_BIN}" "${SMOKE_COPY}"
    cp "${RESOLVED_BIN}" "${SMOKE_ALT}"
    chmod 0755 "${SMOKE_COPY}" "${SMOKE_ALT}"
    run_smoke_test "${SMOKE_COPY}" "primary"
    run_smoke_test "${SMOKE_ALT}" "alternate-name"
fi

# 3. Generate (or stage) Linux THIRD_PARTY_NOTICES.md.
STAGED_NOTICES="${WORK_DIR}/THIRD_PARTY_NOTICES.md"
if [[ -n "${NOTICES_FILE}" ]]; then
    if [[ ! -f "${NOTICES_FILE}" ]]; then
        echo "Error: --notices-file does not exist: ${NOTICES_FILE}" >&2
        exit 1
    fi
    cp "${NOTICES_FILE}" "${STAGED_NOTICES}"
else
    echo "==> Generating Linux THIRD_PARTY_NOTICES.md from restored packages..."
    NOTICE_ARGS=(
        "${REPO_ROOT}/scripts/generate-third-party-notices.mjs"
        --target linux
        --rid linux-x64
        --output "${STAGED_NOTICES}"
    )
    if [[ -n "${DOTNET_ROOT:-}" ]]; then
        NOTICE_ARGS+=(--dotnet-root "${DOTNET_ROOT}")
    fi
    run_node "${NOTICE_ARGS[@]}"
fi

NOTICES_BYTES="$(wc -c < "${STAGED_NOTICES}")"
if [[ "${NOTICES_BYTES}" -lt 10000 ]]; then
    echo "Error: Linux THIRD_PARTY_NOTICES.md is unexpectedly small (${NOTICES_BYTES} bytes)." >&2
    exit 1
fi

if [[ ! -f "${REPO_ROOT}/LICENSE" ]]; then
    echo "Error: Repository LICENSE file not found at ${REPO_ROOT}/LICENSE." >&2
    exit 1
fi

# 4. Export deterministic Freedesktop hicolor icons (SVG + PNG sizes).
echo "==> Exporting Freedesktop hicolor icons..."
ICONS_DIR="${WORK_DIR}/icons/hicolor"
run_node "${REPO_ROOT}/scripts/export-linux-icons.mjs" \
    --repo-root "${REPO_ROOT}" \
    --output-dir "${ICONS_DIR}"

# 5. Prepare shared content templates (desktop files, usage docs, install-user.sh, Debian metadata).
PORTABLE_README="${WORK_DIR}/README-portable.txt"
cat > "${PORTABLE_README}" <<EOF
Mail Checker ${APP_VERSION} — Portable Linux x64 Build
====================================================

Mail Checker monitors multiple IMAP accounts (Gmail, Yandex Mail, Mail.ru,
Rambler, and custom IMAP servers) from the Linux system tray over IMAP TLS/IDLE
without keeping a browser open.

What Is Included
----------------
- mailchecker                 Self-contained .NET 10 single-file executable (linux-x64)
- install-user.sh             Optional user-level installer and uninstaller (~/.local)
- share/applications/         Desktop entry template (mailchecker.desktop)
- share/icons/hicolor/        Application icons (scalable SVG and 16..256 px PNG)
- README.txt                  This usage guide
- LICENSE                     Mail Checker license (MIT)
- THIRD_PARTY_NOTICES.md      Third-party licenses and upstream notices

Quick Start (Run Directly)
--------------------------
  ./mailchecker

Optional User Desktop Integration (~/.local)
--------------------------------------------
To install into ~/.local/share/mailchecker/app with a ~/.local/bin/mailchecker
symlink, application menu entry, and Freedesktop icons:

  ./install-user.sh

To remove the user installation later (keeps settings, logs, and passwords):

  ./install-user.sh --uninstall

System Runtime Dependencies
---------------------------
This build bundles the .NET 10 runtime, so you do not need to install .NET.
The following host desktop libraries are loaded dynamically at runtime:

- GTK 3 (libgtk-3.so.0)
- WebKit2GTK 4.1 (libwebkit2gtk-4.1.so.0) or 4.0 fallback (libwebkit2gtk-4.0.so.37)
- libsecret (libsecret-1.so.0) + a running Freedesktop Secret Service daemon
  (such as GNOME Keyring or KWallet)
- xdg-utils (xdg-open) or gio (to open webmail links in your browser)
- OpenSSL 3/1.1, ICU, zlib, and system CA certificates (standard on desktop Linux)
- Optional sound playback: canberra-gtk-play, pw-play, paplay, or aplay

Install runtime packages on common distributions:
  Debian / Ubuntu 24.04+:
    sudo apt install libgtk-3-0t64 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils gnome-keyring
  Debian 12 / Ubuntu 22.04:
    sudo apt install libgtk-3-0 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils gnome-keyring
  Fedora:
    sudo dnf install gtk3 webkit2gtk4.1 libsecret xdg-utils
  openSUSE:
    sudo zypper install libgtk-3-0 libwebkit2gtk-4_1-0 libsecret-1-0 xdg-utils
  Arch Linux:
    sudo pacman -S gtk3 webkit2gtk-4.1 libsecret xdg-utils

Command-Line Options
--------------------
  --minimized    Start in the background without opening the settings window.
  --exit         Gracefully shut down a running Mail Checker instance.

Data, Security, and System Tray Notes
-------------------------------------
- Settings (no passwords): \${XDG_CONFIG_HOME:-~/.config}/mailchecker/settings.json
- Logs (scrubbed):         \${XDG_STATE_HOME:-~/.local/state}/mailchecker/logs/mailchecker.log
- Autostart entry:         \${XDG_CONFIG_HOME:-~/.config}/autostart/mailchecker.desktop
- App passwords are stored only in Freedesktop Secret Service (libsecret-1) with
  no plaintext fallback.
- On stock GNOME without an AppIndicator/StatusNotifier extension, Mail Checker
  automatically falls back to windowed mode with an in-window Quit button.

Documentation & Source
----------------------
https://github.com/mikenavi/mail-checker
EOF

DEB_README="${WORK_DIR}/README-deb.txt"
cat > "${DEB_README}" <<EOF
Mail Checker ${APP_VERSION} — Debian/Ubuntu amd64 Package
========================================================

Mail Checker monitors multiple IMAP accounts (Gmail, Yandex Mail, Mail.ru,
Rambler, and custom IMAP servers) from the Linux system tray over IMAP TLS/IDLE
without keeping a browser open.

Launching Mail Checker
----------------------
- Open "Mail Checker" from your desktop application menu, or
- Run "mailchecker" from a terminal.

Command-Line Options
--------------------
  mailchecker --minimized    Start in the background without opening the settings window.
  mailchecker --exit         Gracefully shut down a running Mail Checker instance.

Installed Files
---------------
- /usr/bin/mailchecker
- /usr/share/applications/mailchecker.desktop
- /usr/share/icons/hicolor/{scalable,16x16..256x256}/apps/mailchecker.{svg,png}
- /usr/share/doc/mailchecker/{copyright,LICENSE,THIRD_PARTY_NOTICES.md,README.txt}

Data, Security, and System Tray Notes
-------------------------------------
- Settings (no passwords): \${XDG_CONFIG_HOME:-~/.config}/mailchecker/settings.json
- Logs (scrubbed):         \${XDG_STATE_HOME:-~/.local/state}/mailchecker/logs/mailchecker.log
- Autostart entry:         \${XDG_CONFIG_HOME:-~/.config}/autostart/mailchecker.desktop
- App passwords are stored only in Freedesktop Secret Service (libsecret-1, e.g.
  GNOME Keyring or KWallet) with no plaintext fallback.
- On stock GNOME without an AppIndicator extension (such as
  gnome-shell-extension-appindicator), Mail Checker automatically switches to
  windowed mode with an in-window Quit button.

Updating and Removing
---------------------
- Upgrade with a newer .deb package:
    sudo apt install ./mailchecker_<version>_amd64.deb
- Remove the package (user settings, logs, and keyring passwords are preserved):
    sudo apt remove mailchecker

Legal Notices & Source
----------------------
- Mail Checker license: /usr/share/doc/mailchecker/LICENSE (MIT)
- Debian copyright:     /usr/share/doc/mailchecker/copyright
- Third-party notices:  /usr/share/doc/mailchecker/THIRD_PARTY_NOTICES.md
- Repository & guide:   https://github.com/mikenavi/mail-checker
EOF

RPM_README="${WORK_DIR}/README-rpm.txt"
cat > "${RPM_README}" <<EOF
Mail Checker ${APP_VERSION} — Fedora / RPM x86_64 Package
========================================================

Mail Checker monitors multiple IMAP accounts (Gmail, Yandex Mail, Mail.ru,
Rambler, and custom IMAP servers) from the Linux system tray over IMAP TLS/IDLE
without keeping a browser open.

Launching Mail Checker
----------------------
- Open "Mail Checker" from your desktop application menu, or
- Run "mailchecker" from a terminal.

Command-Line Options
--------------------
  mailchecker --minimized    Start in the background without opening the settings window.
  mailchecker --exit         Gracefully shut down a running Mail Checker instance.

Installed Files
---------------
- /usr/bin/mailchecker
- /usr/share/applications/mailchecker.desktop
- /usr/share/icons/hicolor/{scalable,16x16..256x256}/apps/mailchecker.{svg,png}
- /usr/share/doc/mailchecker/{LICENSE,THIRD_PARTY_NOTICES.md,README.txt}

Data, Security, and System Tray Notes
-------------------------------------
- Settings (no passwords): \${XDG_CONFIG_HOME:-~/.config}/mailchecker/settings.json
- Logs (scrubbed):         \${XDG_STATE_HOME:-~/.local/state}/mailchecker/logs/mailchecker.log
- Autostart entry:         \${XDG_CONFIG_HOME:-~/.config}/autostart/mailchecker.desktop
- App passwords are stored only in Freedesktop Secret Service (libsecret-1, e.g.
  GNOME Keyring or KWallet) with no plaintext fallback.
- On stock GNOME without an AppIndicator extension, Mail Checker automatically
  switches to windowed mode with an in-window Quit button.

Updating and Removing
---------------------
- Upgrade with a newer .rpm package:
    sudo dnf install ./mailchecker-<version>-1.x86_64.rpm
- Remove the package (user settings, logs, and keyring passwords are preserved):
    sudo dnf remove mailchecker

Legal Notices & Source
----------------------
- Mail Checker license: /usr/share/doc/mailchecker/LICENSE (MIT)
- Third-party notices:  /usr/share/doc/mailchecker/THIRD_PARTY_NOTICES.md
- Repository & guide:   https://github.com/mikenavi/mail-checker
EOF

INSTALL_USER_SH="${WORK_DIR}/install-user.sh"
cat > "${INSTALL_USER_SH}" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
ACTION="install"

usage() {
    cat <<'USAGE'
Usage: ./install-user.sh [--install | --uninstall]

Installs or removes the portable Mail Checker build for the current user under:
  Binary:        ${XDG_DATA_HOME:-~/.local/share}/mailchecker/app/mailchecker
  CLI symlink:   ~/.local/bin/mailchecker
  Desktop entry: ${XDG_DATA_HOME:-~/.local/share}/applications/mailchecker.desktop
  Icons:         ${XDG_DATA_HOME:-~/.local/share}/icons/hicolor/*/apps/mailchecker.{svg,png}

User settings (~/.config/mailchecker), logs (~/.local/state/mailchecker),
autostart entries, and Secret Service passwords are never modified or deleted.

Options:
  --install      Install or update Mail Checker for the current user (default).
  --uninstall    Remove the user installation.
  -h, --help     Show this help message.
USAGE
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --install)
            ACTION="install"
            shift
            ;;
        --uninstall)
            ACTION="uninstall"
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

if [[ -n "${XDG_DATA_HOME:-}" && "${XDG_DATA_HOME}" == /* ]]; then
    XDG_DATA="${XDG_DATA_HOME}"
else
    XDG_DATA="${HOME}/.local/share"
fi
APP_INSTALL_DIR="${XDG_DATA}/mailchecker/app"
USER_BIN_DIR="${HOME}/.local/bin"
APPLICATIONS_DIR="${XDG_DATA}/applications"
ICONS_DIR="${XDG_DATA}/icons/hicolor"
INSTALLED_BIN="${APP_INSTALL_DIR}/mailchecker"
LAUNCHER_LINK="${USER_BIN_DIR}/mailchecker"
DESKTOP_FILE="${APPLICATIONS_DIR}/mailchecker.desktop"

escape_desktop_exec() {
    local s="$1"
    s="${s//\\/\\\\}"
    s="${s//\"/\\\"}"
    s="${s//\`/\\\`}"
    s="${s//\$/\\\$}"
    s="${s//%/%%}"
    printf '%s' "${s}"
}

refresh_desktop_caches() {
    if command -v update-desktop-database >/dev/null 2>&1 && [[ -d "${APPLICATIONS_DIR}" ]]; then
        update-desktop-database -q "${APPLICATIONS_DIR}" || true
    fi
    if command -v gtk-update-icon-cache >/dev/null 2>&1 && [[ -d "${ICONS_DIR}" ]]; then
        gtk-update-icon-cache -q -t -f "${ICONS_DIR}" || true
    fi
}

stop_running_instance() {
    local helper_bin="$1"
    if [[ -x "${helper_bin}" ]]; then
        echo "==> Sending graceful --exit to any running Mail Checker instance..."
        if ! "${helper_bin}" --exit; then
            echo "Error: running Mail Checker instance did not exit cleanly. Close it from the tray and retry." >&2
            exit 1
        fi
    fi
}

if [[ "${ACTION}" == "uninstall" ]]; then
    if [[ -x "${INSTALLED_BIN}" ]]; then
        stop_running_instance "${INSTALLED_BIN}"
    elif [[ -x "${SCRIPT_DIR}/mailchecker" ]]; then
        stop_running_instance "${SCRIPT_DIR}/mailchecker"
    fi

    if [[ -L "${LAUNCHER_LINK}" ]]; then
        link_target="$(readlink "${LAUNCHER_LINK}" || true)"
        if [[ "${link_target}" == "${INSTALLED_BIN}" ]]; then
            rm -f "${LAUNCHER_LINK}"
        fi
    fi

    rm -rf "${APP_INSTALL_DIR}"
    rmdir "${XDG_DATA}/mailchecker" 2>/dev/null || true
    rm -f "${DESKTOP_FILE}"
    rm -f "${ICONS_DIR}/scalable/apps/mailchecker.svg"
    for sz in 16 24 32 48 64 96 128 256; do
        rm -f "${ICONS_DIR}/${sz}x${sz}/apps/mailchecker.png"
    done
    refresh_desktop_caches

    echo "==> Mail Checker user installation removed."
    echo "    Preserved config: ${XDG_CONFIG_HOME:-${HOME}/.config}/mailchecker"
    echo "    Preserved logs:   ${XDG_STATE_HOME:-${HOME}/.local/state}/mailchecker"
    exit 0
fi

SOURCE_BIN="${SCRIPT_DIR}/mailchecker"
if [[ ! -f "${SOURCE_BIN}" ]]; then
    echo "Error: mailchecker binary not found next to install-user.sh (${SOURCE_BIN})." >&2
    exit 1
fi
chmod 0755 "${SOURCE_BIN}" 2>/dev/null || true

RESOLVED_SCRIPT_DIR="$(cd -- "${SCRIPT_DIR}" && pwd -P)"
if [[ -d "${APP_INSTALL_DIR}" ]]; then
    RESOLVED_INSTALL_DIR="$(cd -- "${APP_INSTALL_DIR}" && pwd -P)"
    if [[ "${RESOLVED_SCRIPT_DIR}" == "${RESOLVED_INSTALL_DIR}" || "${RESOLVED_SCRIPT_DIR}" == "${RESOLVED_INSTALL_DIR}/"* ]]; then
        echo "Error: extract the portable archive to a separate directory before running ./install-user.sh (source is inside ${APP_INSTALL_DIR})." >&2
        exit 1
    fi
fi

stop_running_instance "${SOURCE_BIN}"

echo "==> Installing Mail Checker to ${APP_INSTALL_DIR}..."
mkdir -p "$(dirname -- "${APP_INSTALL_DIR}")" "${USER_BIN_DIR}" "${APPLICATIONS_DIR}"
rm -rf "${APP_INSTALL_DIR}.new" "${APP_INSTALL_DIR}.old"
mkdir -p "${APP_INSTALL_DIR}.new"

install -m 0755 "${SOURCE_BIN}" "${APP_INSTALL_DIR}.new/mailchecker"
for doc in README.txt LICENSE THIRD_PARTY_NOTICES.md; do
    if [[ -f "${SCRIPT_DIR}/${doc}" ]]; then
        install -m 0644 "${SCRIPT_DIR}/${doc}" "${APP_INSTALL_DIR}.new/${doc}"
    fi
done

if [[ -d "${APP_INSTALL_DIR}" ]]; then
    mv "${APP_INSTALL_DIR}" "${APP_INSTALL_DIR}.old"
fi
if ! mv "${APP_INSTALL_DIR}.new" "${APP_INSTALL_DIR}"; then
    if [[ -d "${APP_INSTALL_DIR}.old" && ! -d "${APP_INSTALL_DIR}" ]]; then
        mv "${APP_INSTALL_DIR}.old" "${APP_INSTALL_DIR}" || true
    fi
    rm -rf "${APP_INSTALL_DIR}.new" || true
    echo "Error: failed to install into ${APP_INSTALL_DIR}." >&2
    exit 1
fi
rm -rf "${APP_INSTALL_DIR}.old"

ln -sfn "${INSTALLED_BIN}" "${LAUNCHER_LINK}"

if [[ -d "${SCRIPT_DIR}/share/icons/hicolor" ]]; then
    if [[ -f "${SCRIPT_DIR}/share/icons/hicolor/scalable/apps/mailchecker.svg" ]]; then
        mkdir -p "${ICONS_DIR}/scalable/apps"
        install -m 0644 "${SCRIPT_DIR}/share/icons/hicolor/scalable/apps/mailchecker.svg" "${ICONS_DIR}/scalable/apps/mailchecker.svg"
    fi
    for sz in 16 24 32 48 64 96 128 256; do
        src_png="${SCRIPT_DIR}/share/icons/hicolor/${sz}x${sz}/apps/mailchecker.png"
        if [[ -f "${src_png}" ]]; then
            mkdir -p "${ICONS_DIR}/${sz}x${sz}/apps"
            install -m 0644 "${src_png}" "${ICONS_DIR}/${sz}x${sz}/apps/mailchecker.png"
        fi
    done
fi

ESCAPED_EXEC="$(escape_desktop_exec "${INSTALLED_BIN}")"
cat > "${DESKTOP_FILE}" <<DESKTOP
[Desktop Entry]
Type=Application
Version=1.0
Name=Mail Checker
Name[ru]=Почтовая чекалка
GenericName=IMAP Mail Notifier
GenericName[ru]=Проверка почты IMAP
Comment=Monitor multiple IMAP mail accounts from the system tray
Comment[ru]=Фоновая проверка почтовых ящиков IMAP в системном трее
Exec="${ESCAPED_EXEC}"
TryExec=${INSTALLED_BIN}
Icon=mailchecker
Terminal=false
Categories=Network;Email;
Keywords=mail;email;imap;gmail;yandex;tray;notifier;
StartupNotify=false
DESKTOP
chmod 0644 "${DESKTOP_FILE}"

refresh_desktop_caches

echo "==> Mail Checker installed:"
echo "    Binary:        ${INSTALLED_BIN}"
echo "    CLI symlink:   ${LAUNCHER_LINK}"
echo "    Desktop entry: ${DESKTOP_FILE}"
echo "    Icons:         ${ICONS_DIR}"
echo "    User config:   ${XDG_CONFIG_HOME:-${HOME}/.config}/mailchecker/settings.json (unchanged)"
echo "    Logs:          ${XDG_STATE_HOME:-${HOME}/.local/state}/mailchecker/logs/mailchecker.log"
if [[ ":${PATH}:" != *":${USER_BIN_DIR}:"* ]]; then
    echo "    Note: add ${USER_BIN_DIR} to PATH to run 'mailchecker' directly from a shell."
fi

if command -v ldconfig >/dev/null 2>&1; then
    ld_cache="$(ldconfig -p 2>/dev/null || true)"
    missing_libs=()
    grep -Fq -- "libgtk-3.so.0" <<< "${ld_cache}" || missing_libs+=("libgtk-3.so.0")
    if ! grep -Fq -- "libwebkit2gtk-4.1.so.0" <<< "${ld_cache}" && ! grep -Fq -- "libwebkit2gtk-4.0.so.37" <<< "${ld_cache}"; then
        missing_libs+=("libwebkit2gtk-4.1.so.0 / libwebkit2gtk-4.0.so.37")
    fi
    grep -Fq -- "libsecret-1.so.0" <<< "${ld_cache}" || missing_libs+=("libsecret-1.so.0")
    if [[ "${#missing_libs[@]}" -gt 0 ]]; then
        echo ""
        echo "Warning: some Linux desktop runtime libraries were not detected: ${missing_libs[*]}"
        echo "Install them with your distribution package manager if Mail Checker cannot open:"
        echo "  Debian/Ubuntu (24.04+): sudo apt install libgtk-3-0t64 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils"
        echo "  Debian/Ubuntu (22.04):  sudo apt install libgtk-3-0 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils"
        echo "  Fedora:                 sudo dnf install gtk3 webkit2gtk4.1 libsecret xdg-utils"
        echo "  openSUSE:               sudo zypper install libgtk-3-0 libwebkit2gtk-4_1-0 libsecret-1-0 xdg-utils"
        echo "  Arch Linux:             sudo pacman -S gtk3 webkit2gtk-4.1 libsecret xdg-utils"
    fi
fi
EOF

# 6. Build reproducible portable .tar.gz archive.
echo "==> Building reproducible portable archive: ${TAR_NAME}"
TAR_STAGE_PARENT="${WORK_DIR}/tar-stage"
TAR_STAGE_ROOT="${TAR_STAGE_PARENT}/${TAR_ROOT_NAME}"
mkdir -p "${TAR_STAGE_ROOT}/share/applications" "${TAR_STAGE_ROOT}/share/icons/hicolor"

install -m 0755 "${RESOLVED_BIN}" "${TAR_STAGE_ROOT}/mailchecker"
install -m 0755 "${INSTALL_USER_SH}" "${TAR_STAGE_ROOT}/install-user.sh"
install -m 0644 "${PORTABLE_README}" "${TAR_STAGE_ROOT}/README.txt"
install -m 0644 "${REPO_ROOT}/LICENSE" "${TAR_STAGE_ROOT}/LICENSE"
install -m 0644 "${STAGED_NOTICES}" "${TAR_STAGE_ROOT}/THIRD_PARTY_NOTICES.md"

cat > "${TAR_STAGE_ROOT}/share/applications/mailchecker.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Version=1.0
Name=Mail Checker
Name[ru]=Почтовая чекалка
GenericName=IMAP Mail Notifier
GenericName[ru]=Проверка почты IMAP
Comment=Monitor multiple IMAP mail accounts from the system tray
Comment[ru]=Фоновая проверка почтовых ящиков IMAP в системном трее
Exec=mailchecker
Icon=mailchecker
Terminal=false
Categories=Network;Email;
Keywords=mail;email;imap;gmail;yandex;tray;notifier;
StartupNotify=false
EOF

cp -R "${ICONS_DIR}/." "${TAR_STAGE_ROOT}/share/icons/hicolor/"

# Normalize all directory/file modes and timestamps inside the portable staging tree.
find "${TAR_STAGE_ROOT}" -type d -exec chmod 0755 {} +
find "${TAR_STAGE_ROOT}" -type f -exec chmod 0644 {} +
chmod 0755 "${TAR_STAGE_ROOT}/mailchecker" "${TAR_STAGE_ROOT}/install-user.sh"
find "${TAR_STAGE_ROOT}" -exec touch -h -d "@${SOURCE_DATE_EPOCH}" {} +

tar \
    --sort=name \
    --format=gnu \
    --mtime="@${SOURCE_DATE_EPOCH}" \
    --owner=0 \
    --group=0 \
    --numeric-owner \
    -cf - -C "${TAR_STAGE_PARENT}" "${TAR_ROOT_NAME}" \
    | gzip -n -9 > "${TAR_OUTPUT_PATH}"

# 7. Build reproducible Debian/Ubuntu amd64 .deb package.
echo "==> Building reproducible Debian/Ubuntu package: ${DEB_NAME}"
DEB_ROOT="${WORK_DIR}/deb-root"
mkdir -p \
    "${DEB_ROOT}/DEBIAN" \
    "${DEB_ROOT}/usr/bin" \
    "${DEB_ROOT}/usr/share/applications" \
    "${DEB_ROOT}/usr/share/icons/hicolor" \
    "${DEB_ROOT}/usr/share/doc/mailchecker"

install -m 0755 "${RESOLVED_BIN}" "${DEB_ROOT}/usr/bin/mailchecker"
install -m 0644 "${DEB_README}" "${DEB_ROOT}/usr/share/doc/mailchecker/README.txt"
install -m 0644 "${REPO_ROOT}/LICENSE" "${DEB_ROOT}/usr/share/doc/mailchecker/LICENSE"
install -m 0644 "${STAGED_NOTICES}" "${DEB_ROOT}/usr/share/doc/mailchecker/THIRD_PARTY_NOTICES.md"

cat > "${DEB_ROOT}/usr/share/applications/mailchecker.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Version=1.0
Name=Mail Checker
Name[ru]=Почтовая чекалка
GenericName=IMAP Mail Notifier
GenericName[ru]=Проверка почты IMAP
Comment=Monitor multiple IMAP mail accounts from the system tray
Comment[ru]=Фоновая проверка почтовых ящиков IMAP в системном трее
Exec=/usr/bin/mailchecker
TryExec=/usr/bin/mailchecker
Icon=mailchecker
Terminal=false
Categories=Network;Email;
Keywords=mail;email;imap;gmail;yandex;tray;notifier;
StartupNotify=false
EOF

cp -R "${ICONS_DIR}/." "${DEB_ROOT}/usr/share/icons/hicolor/"

# Build DEP-5 /usr/share/doc/mailchecker/copyright from repository LICENSE.
run_node - "${REPO_ROOT}/LICENSE" "${DEB_ROOT}/usr/share/doc/mailchecker/copyright" <<'NODE'
const fs = require("node:fs");
const licensePath = process.argv[2];
const outPath = process.argv[3];

const raw = fs.readFileSync(licensePath, "utf8").replace(/\r\n/g, "\n").trim();
const bodyStart = raw.indexOf("Permission is hereby granted");
if (bodyStart < 0) {
  console.error(`Error: Could not find MIT license body in ${licensePath}.`);
  process.exit(1);
}
const mitBody = raw.slice(bodyStart).trim();
const indentedMit = mitBody
  .split("\n")
  .map((line) => (line.length === 0 ? " ." : ` ${line}`))
  .join("\n");

const content = [
  "Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/",
  "Upstream-Name: Mail Checker",
  "Source: https://github.com/mikenavi/mail-checker",
  "",
  "Files: *",
  "Copyright: 2026 mikenavi",
  "License: MIT",
  "Comment:",
  " Original Mail Checker source code is licensed under the MIT License.",
  " Full licenses and copyright notices for all redistributed third-party",
  " components (npm, NuGet, and .NET 10 runtime) are provided in",
  " /usr/share/doc/mailchecker/THIRD_PARTY_NOTICES.md.",
  "",
  "License: MIT",
  indentedMit,
  "",
].join("\n");

fs.writeFileSync(outPath, content, "utf8");
NODE

# Compute deterministic Installed-Size (KiB) from apparent file bytes (independent of filesystem block size).
INSTALLED_SIZE_KIB="$(
    run_node - "${DEB_ROOT}" <<'NODE'
const fs = require("node:fs");
const path = require("node:path");

const root = process.argv[2];
let totalBytes = 0;

function walk(dir) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    if (dir === root && entry.name === "DEBIAN") {
      continue;
    }
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      walk(full);
    } else if (entry.isFile()) {
      totalBytes += fs.statSync(full).size;
    }
  }
}

walk(root);
console.log(Math.max(1, Math.ceil(totalBytes / 1024)));
NODE
)"

cat > "${DEB_ROOT}/DEBIAN/control" <<EOF
Package: mailchecker
Version: ${DEB_VERSION}
Section: mail
Priority: optional
Architecture: amd64
Installed-Size: ${INSTALLED_SIZE_KIB}
Maintainer: mikenavi <4928270+mikenavi@users.noreply.github.com>
Homepage: https://github.com/mikenavi/mail-checker
Depends: libc6 (>= 2.27), libgcc-s1 | libgcc1, libstdc++6, zlib1g, libssl3t64 | libssl3 | libssl1.1, ca-certificates, libglib2.0-0t64 | libglib2.0-0, libgdk-pixbuf-2.0-0 | libgdk-pixbuf2.0-0, libgtk-3-0t64 | libgtk-3-0, libwebkit2gtk-4.1-0 | libwebkit2gtk-4.0-37, libsecret-1-0, xdg-utils, hicolor-icon-theme
Recommends: dbus-user-session | default-dbus-session-bus | dbus-session-bus, gnome-keyring | libkf6wallet-bin | libkf5wallet-bin | kwalletmanager | keepassxc
Suggests: gnome-session-canberra | pipewire-bin | pulseaudio-utils | alsa-utils, gnome-shell-extension-appindicator
Description: System tray IMAP mail checker for Gmail, Yandex, Mail.ru, and custom servers
 Mail Checker monitors multiple IMAP accounts over TLS (IMAP IDLE with polling
 fallback) from the Linux system tray without needing a browser open.
 .
 Features a native GTK 3 + WebKit2GTK settings window, StatusNotifierItem /
 DBusMenu tray integration (with X11 fallback and trayless windowed fallback),
 Freedesktop Secret Service credential storage (no plaintext password fallback),
 and English / Russian localization.
EOF

cat > "${DEB_ROOT}/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e

if [ "$1" = "configure" ]; then
    if command -v update-desktop-database >/dev/null 2>&1; then
        update-desktop-database -q /usr/share/applications || true
    fi
    if command -v gtk-update-icon-cache >/dev/null 2>&1; then
        gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
    fi
fi

exit 0
EOF

cat > "${DEB_ROOT}/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e

if [ "$1" = "remove" ] || [ "$1" = "purge" ]; then
    if command -v update-desktop-database >/dev/null 2>&1; then
        update-desktop-database -q /usr/share/applications || true
    fi
    if command -v gtk-update-icon-cache >/dev/null 2>&1; then
        gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
    fi
fi

exit 0
EOF

# Generate sorted DEBIAN/md5sums for dpkg --verify.
(
    cd "${DEB_ROOT}"
    find usr -type f -print0 | LC_ALL=C sort -z | xargs -0 md5sum > DEBIAN/md5sums
)

# Normalize permissions and mtimes inside the .deb staging tree.
find "${DEB_ROOT}" -type d -exec chmod 0755 {} +
find "${DEB_ROOT}" -type f -exec chmod 0644 {} +
chmod 0755 "${DEB_ROOT}/usr/bin/mailchecker" "${DEB_ROOT}/DEBIAN/postinst" "${DEB_ROOT}/DEBIAN/postrm"
find "${DEB_ROOT}" -exec touch -h -d "@${SOURCE_DATE_EPOCH}" {} +

dpkg-deb \
    --root-owner-group \
    --uniform-compression \
    -Zxz \
    --build "${DEB_ROOT}" "${DEB_OUTPUT_PATH}"

# 7b. Build reproducible RPM x86_64 package without stripping the .NET single-file bundle.
if [[ "${SKIP_RPM}" == "false" ]]; then
    echo "==> Building reproducible RPM package: ${RPM_NAME}"
    RPM_TOPDIR="${WORK_DIR}/rpmbuild"
    RPM_STAGE_ROOT="${WORK_DIR}/rpm-stage"
    mkdir -p \
        "${RPM_TOPDIR}/BUILD" \
        "${RPM_TOPDIR}/BUILDROOT" \
        "${RPM_TOPDIR}/RPMS" \
        "${RPM_TOPDIR}/SOURCES" \
        "${RPM_TOPDIR}/SPECS" \
        "${RPM_TOPDIR}/SRPMS" \
        "${RPM_STAGE_ROOT}/usr/bin" \
        "${RPM_STAGE_ROOT}/usr/share/applications" \
        "${RPM_STAGE_ROOT}/usr/share/icons/hicolor" \
        "${RPM_STAGE_ROOT}/usr/share/doc/mailchecker"

    install -m 0755 "${RESOLVED_BIN}" "${RPM_STAGE_ROOT}/usr/bin/mailchecker"
    install -m 0644 "${RPM_README}" "${RPM_STAGE_ROOT}/usr/share/doc/mailchecker/README.txt"
    install -m 0644 "${REPO_ROOT}/LICENSE" "${RPM_STAGE_ROOT}/usr/share/doc/mailchecker/LICENSE"
    install -m 0644 "${STAGED_NOTICES}" "${RPM_STAGE_ROOT}/usr/share/doc/mailchecker/THIRD_PARTY_NOTICES.md"
    install -m 0644 "${DEB_ROOT}/usr/share/applications/mailchecker.desktop" "${RPM_STAGE_ROOT}/usr/share/applications/mailchecker.desktop"
    cp -R "${ICONS_DIR}/." "${RPM_STAGE_ROOT}/usr/share/icons/hicolor/"

    find "${RPM_STAGE_ROOT}" -type d -exec chmod 0755 {} +
    find "${RPM_STAGE_ROOT}" -type f -exec chmod 0644 {} +
    chmod 0755 "${RPM_STAGE_ROOT}/usr/bin/mailchecker"
    find "${RPM_STAGE_ROOT}" -exec touch -h -d "@${SOURCE_DATE_EPOCH}" {} +

    RPM_SPEC="${RPM_TOPDIR}/SPECS/mailchecker.spec"
    cat > "${RPM_SPEC}" <<EOF
# Disable debuginfo and ALL binary strip/brp post-processing hooks so rpmbuild
# never strips or truncates the appended .NET PublishSingleFile bundle.
%global debug_package %{nil}
%global _enable_debug_packages 0
%global __os_install_post %{nil}
%global __strip /bin/true
%global __objdump /bin/true
%global __brp_strip %{nil}
%global __brp_strip_comment_note %{nil}
%global __brp_strip_static_archive %{nil}
%global __brp_check_rpaths %{nil}
%global _build_id_links none
%global _binary_payload w2.xzdio

Name: mailchecker
Version: ${RPM_VERSION}
Release: ${RPM_RELEASE}
Summary: System tray IMAP mail checker for Gmail, Yandex, Mail.ru, and custom servers
License: MIT
URL: https://github.com/mikenavi/mail-checker
AutoReqProv: no
Requires: libc.so.6()(64bit)
Requires: libc.so.6(GLIBC_2.27)(64bit)
Requires: libgcc_s.so.1()(64bit)
Requires: libstdc++.so.6()(64bit)
Requires: libz.so.1()(64bit)
Requires: (libssl.so.3()(64bit) or libssl.so.1.1()(64bit))
Requires: ca-certificates
Requires: libglib-2.0.so.0()(64bit)
Requires: libgobject-2.0.so.0()(64bit)
Requires: libgio-2.0.so.0()(64bit)
Requires: libgdk_pixbuf-2.0.so.0()(64bit)
Requires: libgtk-3.so.0()(64bit)
Requires: libgdk-3.so.0()(64bit)
Requires: (libwebkit2gtk-4.1.so.0()(64bit) or libwebkit2gtk-4.0.so.37()(64bit))
Requires: (libjavascriptcoregtk-4.1.so.0()(64bit) or libjavascriptcoregtk-4.0.so.18()(64bit))
Requires: libsecret-1.so.0()(64bit)
Requires: xdg-utils
Requires: hicolor-icon-theme
Recommends: (gnome-keyring or kf6-kwallet or kf5-kwallet or keepassxc)
Suggests: (libcanberra-gtk3 or pipewire-utils or pulseaudio-utils or alsa-utils)

%description
Mail Checker monitors multiple IMAP accounts over TLS (IMAP IDLE with polling
fallback) from the Linux system tray without needing a browser open.

Features a native GTK 3 + WebKit2GTK settings window, StatusNotifierItem /
DBusMenu tray integration (with X11 fallback and trayless windowed fallback),
Freedesktop Secret Service credential storage (no plaintext password fallback),
and English / Russian localization.

%install
rm -rf %{buildroot}
mkdir -p %{buildroot}
cp -a "${RPM_STAGE_ROOT}/." %{buildroot}/
find %{buildroot} -exec touch -h -d "@${SOURCE_DATE_EPOCH}" {} +

%post
if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database -q /usr/share/applications || :
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
    gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || :
fi

%postun
if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database -q /usr/share/applications || :
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
    gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || :
fi

%files
%attr(0755,root,root) /usr/bin/mailchecker
%attr(0644,root,root) /usr/share/applications/mailchecker.desktop
%attr(0644,root,root) /usr/share/icons/hicolor/scalable/apps/mailchecker.svg
%attr(0644,root,root) /usr/share/icons/hicolor/16x16/apps/mailchecker.png
%attr(0644,root,root) /usr/share/icons/hicolor/24x24/apps/mailchecker.png
%attr(0644,root,root) /usr/share/icons/hicolor/32x32/apps/mailchecker.png
%attr(0644,root,root) /usr/share/icons/hicolor/48x48/apps/mailchecker.png
%attr(0644,root,root) /usr/share/icons/hicolor/64x64/apps/mailchecker.png
%attr(0644,root,root) /usr/share/icons/hicolor/96x96/apps/mailchecker.png
%attr(0644,root,root) /usr/share/icons/hicolor/128x128/apps/mailchecker.png
%attr(0644,root,root) /usr/share/icons/hicolor/256x256/apps/mailchecker.png
%dir %attr(0755,root,root) /usr/share/doc/mailchecker
%attr(0644,root,root) /usr/share/doc/mailchecker/README.txt
%attr(0644,root,root) /usr/share/doc/mailchecker/LICENSE
%attr(0644,root,root) /usr/share/doc/mailchecker/THIRD_PARTY_NOTICES.md
EOF

    rpmbuild -bb \
        --target x86_64 \
        --define "_topdir ${RPM_TOPDIR}" \
        --define "_rpmdir ${RPM_TOPDIR}/RPMS" \
        --define "_rpmfilename %%{NAME}-%%{VERSION}-%%{RELEASE}.%%{ARCH}.rpm" \
        --define "_buildhost reproducible" \
        --define "clamp_mtime_to_source_date_epoch 1" \
        --define "use_source_date_epoch_as_buildtime 1" \
        "${RPM_SPEC}"

    BUILT_RPM="${RPM_TOPDIR}/RPMS/${RPM_NAME}"
    if [[ ! -f "${BUILT_RPM}" && -f "${RPM_TOPDIR}/RPMS/x86_64/${RPM_NAME}" ]]; then
        BUILT_RPM="${RPM_TOPDIR}/RPMS/x86_64/${RPM_NAME}"
    fi
    if [[ ! -f "${BUILT_RPM}" ]]; then
        echo "Error: expected RPM package was not produced at ${BUILT_RPM}." >&2
        exit 1
    fi
    cp "${BUILT_RPM}" "${RPM_OUTPUT_PATH}"
fi

# 8. Verify produced packages thoroughly (metadata, permissions, byte-for-byte binary integrity, smoke tests).
echo "==> Verifying produced packages..."

TAR_LISTING="$(tar --numeric-owner -tvzf "${TAR_OUTPUT_PATH}")"
for expected_path in \
    "${TAR_ROOT_NAME}/mailchecker" \
    "${TAR_ROOT_NAME}/install-user.sh" \
    "${TAR_ROOT_NAME}/README.txt" \
    "${TAR_ROOT_NAME}/LICENSE" \
    "${TAR_ROOT_NAME}/THIRD_PARTY_NOTICES.md" \
    "${TAR_ROOT_NAME}/share/applications/mailchecker.desktop" \
    "${TAR_ROOT_NAME}/share/icons/hicolor/scalable/apps/mailchecker.svg" \
    "${TAR_ROOT_NAME}/share/icons/hicolor/48x48/apps/mailchecker.png" \
    "${TAR_ROOT_NAME}/share/icons/hicolor/128x128/apps/mailchecker.png" \
    "${TAR_ROOT_NAME}/share/icons/hicolor/256x256/apps/mailchecker.png"
do
    if ! grep -Fq -- " ${expected_path}" <<< "${TAR_LISTING}"; then
        echo "Error: expected entry '${expected_path}' missing from ${TAR_NAME}." >&2
        exit 1
    fi
done

for exec_path in "${TAR_ROOT_NAME}/mailchecker" "${TAR_ROOT_NAME}/install-user.sh"; do
    if ! grep -Eq -- "^-rwxr-xr-x 0/0 .* ${exec_path}$" <<< "${TAR_LISTING}"; then
        echo "Error: expected executable 0755 root/root (0/0) entry for '${exec_path}' in ${TAR_NAME}." >&2
        exit 1
    fi
done

TAR_VERIFY_DIR="${WORK_DIR}/tar-verify"
mkdir -p "${TAR_VERIFY_DIR}"
tar -xzf "${TAR_OUTPUT_PATH}" -C "${TAR_VERIFY_DIR}" "${TAR_ROOT_NAME}/mailchecker"
TAR_BIN_SHA256="$(sha256sum "${TAR_VERIFY_DIR}/${TAR_ROOT_NAME}/mailchecker" | awk '{print $1}')"
if [[ "${TAR_BIN_SHA256}" != "${SOURCE_BIN_SHA256}" ]]; then
    echo "Error: tar.gz binary SHA-256 mismatch (${TAR_BIN_SHA256} != ${SOURCE_BIN_SHA256})." >&2
    exit 1
fi

AR_MEMBERS="$(ar t "${DEB_OUTPUT_PATH}")"
for member in debian-binary control.tar.xz data.tar.xz; do
    if ! grep -Fxq -- "${member}" <<< "${AR_MEMBERS}"; then
        echo "Error: expected ar member '${member}' in ${DEB_NAME}, found: ${AR_MEMBERS}" >&2
        exit 1
    fi
done

DEB_PKG_NAME="$(dpkg-deb --field "${DEB_OUTPUT_PATH}" Package)"
DEB_PKG_VER="$(dpkg-deb --field "${DEB_OUTPUT_PATH}" Version)"
DEB_PKG_ARCH="$(dpkg-deb --field "${DEB_OUTPUT_PATH}" Architecture)"
DEB_PKG_DEPS="$(dpkg-deb --field "${DEB_OUTPUT_PATH}" Depends)"

if [[ "${DEB_PKG_NAME}" != "mailchecker" || "${DEB_PKG_VER}" != "${DEB_VERSION}" || "${DEB_PKG_ARCH}" != "amd64" ]]; then
    echo "Error: unexpected .deb metadata: Package='${DEB_PKG_NAME}', Version='${DEB_PKG_VER}', Architecture='${DEB_PKG_ARCH}'." >&2
    exit 1
fi
for dep_token in \
    "libc6 (>= 2.27)" \
    "libssl3t64 | libssl3 | libssl1.1" \
    "ca-certificates" \
    "libglib2.0-0t64 | libglib2.0-0" \
    "libgdk-pixbuf-2.0-0 | libgdk-pixbuf2.0-0" \
    "libgtk-3-0t64 | libgtk-3-0" \
    "libwebkit2gtk-4.1-0 | libwebkit2gtk-4.0-37" \
    "libsecret-1-0" \
    "xdg-utils" \
    "hicolor-icon-theme"
do
    if ! grep -Fq -- "${dep_token}" <<< "${DEB_PKG_DEPS}"; then
        echo "Error: expected dependency '${dep_token}' missing from .deb Depends: ${DEB_PKG_DEPS}" >&2
        exit 1
    fi
done

DEB_CONTENTS="$(dpkg-deb --contents "${DEB_OUTPUT_PATH}")"
for expected_deb_path in \
    "./usr/bin/mailchecker" \
    "./usr/share/applications/mailchecker.desktop" \
    "./usr/share/icons/hicolor/scalable/apps/mailchecker.svg" \
    "./usr/share/icons/hicolor/48x48/apps/mailchecker.png" \
    "./usr/share/icons/hicolor/128x128/apps/mailchecker.png" \
    "./usr/share/icons/hicolor/256x256/apps/mailchecker.png" \
    "./usr/share/doc/mailchecker/copyright" \
    "./usr/share/doc/mailchecker/LICENSE" \
    "./usr/share/doc/mailchecker/THIRD_PARTY_NOTICES.md" \
    "./usr/share/doc/mailchecker/README.txt"
do
    if ! grep -Fq -- " ${expected_deb_path}" <<< "${DEB_CONTENTS}"; then
        echo "Error: expected path '${expected_deb_path}' missing from ${DEB_NAME}." >&2
        exit 1
    fi
done

if ! grep -Eq -- "^-rwxr-xr-x root/root .* \./usr/bin/mailchecker$" <<< "${DEB_CONTENTS}"; then
    echo "Error: /usr/bin/mailchecker in ${DEB_NAME} does not have mode 0755 and root/root ownership." >&2
    exit 1
fi

DEB_VERIFY_DIR="${WORK_DIR}/deb-verify"
mkdir -p "${DEB_VERIFY_DIR}"
dpkg-deb -x "${DEB_OUTPUT_PATH}" "${DEB_VERIFY_DIR}"

DEB_BIN_SHA256="$(sha256sum "${DEB_VERIFY_DIR}/usr/bin/mailchecker" | awk '{print $1}')"
if [[ "${DEB_BIN_SHA256}" != "${SOURCE_BIN_SHA256}" ]]; then
    echo "Error: .deb /usr/bin/mailchecker SHA-256 mismatch (${DEB_BIN_SHA256} != ${SOURCE_BIN_SHA256})." >&2
    exit 1
fi

if command -v desktop-file-validate >/dev/null 2>&1; then
    desktop-file-validate "${DEB_VERIFY_DIR}/usr/share/applications/mailchecker.desktop"
    desktop-file-validate "${TAR_STAGE_ROOT}/share/applications/mailchecker.desktop"
fi

if [[ "${SKIP_SMOKE_TEST}" == "false" ]]; then
    run_smoke_test "${DEB_VERIFY_DIR}/usr/bin/mailchecker" "deb-extracted"
fi

if [[ "${SKIP_RPM}" == "false" ]]; then
    RPM_META="$(rpm -qp --qf '%{NAME}|%{VERSION}|%{RELEASE}|%{ARCH}' "${RPM_OUTPUT_PATH}")"
    if [[ "${RPM_META}" != "mailchecker|${RPM_VERSION}|${RPM_RELEASE}|x86_64" ]]; then
        echo "Error: unexpected .rpm metadata: '${RPM_META}', expected 'mailchecker|${RPM_VERSION}|${RPM_RELEASE}|x86_64'." >&2
        exit 1
    fi

    RPM_REQUIRES="$(rpm -qp --requires "${RPM_OUTPUT_PATH}")"
    for req_token in \
        "libc.so.6(GLIBC_2.27)(64bit)" \
        "libstdc++.so.6()(64bit)" \
        "libz.so.1()(64bit)" \
        "ca-certificates" \
        "libglib-2.0.so.0()(64bit)" \
        "libgdk_pixbuf-2.0.so.0()(64bit)" \
        "libgtk-3.so.0()(64bit)" \
        "libwebkit2gtk-4.1.so.0()(64bit)" \
        "libsecret-1.so.0()(64bit)" \
        "xdg-utils" \
        "hicolor-icon-theme"
    do
        if ! grep -Fq -- "${req_token}" <<< "${RPM_REQUIRES}"; then
            echo "Error: expected dependency '${req_token}' missing from .rpm Requires:\n${RPM_REQUIRES}" >&2
            exit 1
        fi
    done

    RPM_FILES="$(rpm -qpl "${RPM_OUTPUT_PATH}")"
    for expected_rpm_path in \
        "/usr/bin/mailchecker" \
        "/usr/share/applications/mailchecker.desktop" \
        "/usr/share/icons/hicolor/scalable/apps/mailchecker.svg" \
        "/usr/share/icons/hicolor/48x48/apps/mailchecker.png" \
        "/usr/share/icons/hicolor/128x128/apps/mailchecker.png" \
        "/usr/share/icons/hicolor/256x256/apps/mailchecker.png" \
        "/usr/share/doc/mailchecker/README.txt" \
        "/usr/share/doc/mailchecker/LICENSE" \
        "/usr/share/doc/mailchecker/THIRD_PARTY_NOTICES.md"
    do
        if ! grep -Fxq -- "${expected_rpm_path}" <<< "${RPM_FILES}"; then
            echo "Error: expected path '${expected_rpm_path}' missing from ${RPM_NAME}." >&2
            exit 1
        fi
    done

    for forbidden_dir in "/usr/bin" "/usr/share" "/usr/share/applications" "/usr/share/icons/hicolor"; do
        if grep -Fxq -- "${forbidden_dir}" <<< "${RPM_FILES}"; then
            echo "Error: ${RPM_NAME} must not claim ownership of system directory '${forbidden_dir}'." >&2
            exit 1
        fi
    done

    RPM_PERMS="$(rpm -qp --qf '[%{FILEMODES:perms} %{FILEUSERNAME}/%{FILEGROUPNAME} %{FILENAMES}\n]' "${RPM_OUTPUT_PATH}")"
    if ! grep -Eq -- "^-rwxr-xr-x root/root /usr/bin/mailchecker$" <<< "${RPM_PERMS}"; then
        echo "Error: /usr/bin/mailchecker in ${RPM_NAME} does not have mode 0755 and root/root ownership." >&2
        exit 1
    fi

    RPM_VERIFY_DIR="${WORK_DIR}/rpm-verify"
    mkdir -p "${RPM_VERIFY_DIR}"
    (
        cd "${RPM_VERIFY_DIR}"
        rpm2cpio "${RPM_OUTPUT_PATH}" | cpio -idm --quiet
    )

    RPM_BIN_SHA256="$(sha256sum "${RPM_VERIFY_DIR}/usr/bin/mailchecker" | awk '{print $1}')"
    if [[ "${RPM_BIN_SHA256}" != "${SOURCE_BIN_SHA256}" ]]; then
        echo "Error: .rpm /usr/bin/mailchecker SHA-256 mismatch (${RPM_BIN_SHA256} != ${SOURCE_BIN_SHA256}) — single-file bundle may have been corrupted by strip!" >&2
        exit 1
    fi
    echo "Verified byte-for-byte unstripped single-file binary inside ${RPM_NAME} (${RPM_BIN_SHA256})."

    if command -v desktop-file-validate >/dev/null 2>&1; then
        desktop-file-validate "${RPM_VERIFY_DIR}/usr/share/applications/mailchecker.desktop"
    fi

    if [[ "${SKIP_SMOKE_TEST}" == "false" ]]; then
        run_smoke_test "${RPM_VERIFY_DIR}/usr/bin/mailchecker" "rpm-extracted"
    fi
fi

# 9. Write and verify SHA256SUMS.linux.
CHECKSUM_FILES=("${TAR_NAME}" "${DEB_NAME}")
if [[ "${SKIP_RPM}" == "false" ]]; then
    CHECKSUM_FILES+=("${RPM_NAME}")
fi

(
    cd "${OUTPUT_DIR}"
    sha256sum "${CHECKSUM_FILES[@]}" > "${CHECKSUMS_NAME}"
    sha256sum -c "${CHECKSUMS_NAME}"
)

echo ""
echo "==> Linux release packaging complete:"
echo "    Portable archive: ${TAR_OUTPUT_PATH}"
echo "    Debian package:   ${DEB_OUTPUT_PATH}"
if [[ "${SKIP_RPM}" == "false" ]]; then
    echo "    RPM package:      ${RPM_OUTPUT_PATH}"
fi
echo "    Checksums:        ${CHECKSUMS_OUTPUT_PATH}"
echo ""
cat "${CHECKSUMS_OUTPUT_PATH}"
