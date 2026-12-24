#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd -- "${SCRIPT_DIR}/.." && pwd)"
WEB_DIR="${REPO_ROOT}/src/MailChecker.Web"
MAC_DIR="${REPO_ROOT}/src/MailChecker.Mac"
MAC_CSPROJ="${MAC_DIR}/MailChecker.Mac.csproj"
NATIVE_SOURCE="${MAC_DIR}/Native/MacNativeHost.m"
ENTITLEMENTS_PATH="${MAC_DIR}/Assets/entitlements.plist"

CONFIGURATION="Release"
ARCH=""
OUTPUT_DIR=""
VERSION_OVERRIDE=""
SIGN_IDENTITY="${MACOS_SIGN_IDENTITY:--}"
NOTICES_FILE=""
SKIP_WEB="false"
CHECK_DEPS_ONLY="false"
RUN_AFTER_BUILD="false"
APP_ARGS=()

usage() {
    cat <<'EOF'
Usage: ./scripts/macos-build.sh [options] [-- <app-args...>]

Reproducible self-contained .app bundle build, native AppKit/WKWebView/Keychain
compilation, dependency audit, and code-signing script for Mail Checker on macOS
(Apple Silicon arm64 and Intel x64).

Defaults to local ad-hoc signing ('-') when no Developer ID identity is provided,
with no Gatekeeper bypasses.

Options:
  --arch <arm64|x64>      Target architecture (default: host macOS architecture).
  --output <dir>          Directory where 'Mail Checker.app' will be created
                          (default: publish/macos-<arch>).
  --version <ver>         Explicit semantic version (validated against Directory.Build.props).
  --skip-web              Skip rebuilding src/MailChecker.Web (requires dist/index.html).
  --debug                 Build Debug configuration instead of Release.
  --sign-identity <id>    codesign identity (default: $MACOS_SIGN_IDENTITY or '-' ad-hoc).
  --entitlements <path>   Entitlements plist for Developer ID Hardened Runtime signing.
  --notices-file <path>   Optional THIRD_PARTY_NOTICES.md to include inside .app Resources.
  --check-deps            Check macOS build and packaging toolchain without building.
  --run                   Launch the built .app binary after building.
  -h, --help              Show this help message.

Examples:
  ./scripts/macos-build.sh --check-deps
  ./scripts/macos-build.sh --arch arm64
  ./scripts/macos-build.sh --arch x64 --output publish/macos-x64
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
        --output)
            if [[ $# -lt 2 ]]; then
                echo "Error: --output requires a directory path." >&2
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
        --skip-web)
            SKIP_WEB="true"
            shift
            ;;
        --debug)
            CONFIGURATION="Debug"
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
        --entitlements)
            if [[ $# -lt 2 ]]; then
                echo "Error: --entitlements requires a file path." >&2
                exit 2
            fi
            ENTITLEMENTS_PATH="$2"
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
        --check-deps)
            CHECK_DEPS_ONLY="true"
            shift
            ;;
        --run)
            RUN_AFTER_BUILD="true"
            shift
            ;;
        --)
            shift
            APP_ARGS=("$@")
            break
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

resolve_dotnet() {
    if command -v dotnet >/dev/null 2>&1; then
        command -v dotnet
        return 0
    fi
    if [[ -n "${DOTNET_ROOT:-}" && -x "${DOTNET_ROOT}/dotnet" ]]; then
        printf '%s\n' "${DOTNET_ROOT}/dotnet"
        return 0
    fi
    return 1
}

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

run_npm() {
    if command -v npm >/dev/null 2>&1; then
        npm "$@"
    elif command -v mise >/dev/null 2>&1; then
        mise exec -- npm "$@"
    elif [[ -x "${HOME}/.local/bin/mise" ]]; then
        "${HOME}/.local/bin/mise" exec -- npm "$@"
    else
        echo "Error: npm (Node.js 22+) was not found on PATH or via mise." >&2
        exit 1
    fi
}

check_dependencies() {
    local missing=0
    echo "Checking macOS build toolchain:"

    if [[ "$(uname -s)" == "Darwin" ]]; then
        echo "  [OK] OS: macOS $(sw_vers -productVersion 2>/dev/null || true) ($(uname -m))"
    else
        echo "  [MISSING] macOS host required (current OS: $(uname -s))"
        missing=1
    fi

    local dotnet_bin=""
    if dotnet_bin="$(resolve_dotnet)"; then
        echo "  [OK] dotnet: $("${dotnet_bin}" --version)"
    else
        echo "  [MISSING] dotnet (.NET 10 SDK required)"
        missing=1
    fi

    if command -v npm >/dev/null 2>&1; then
        echo "  [OK] npm: $(npm --version)"
    elif command -v mise >/dev/null 2>&1 || [[ -x "${HOME}/.local/bin/mise" ]]; then
        echo "  [OK] npm via mise"
    else
        echo "  [MISSING] npm (Node.js 22+ required)"
        missing=1
    fi

    for tool in clang codesign lipo otool plutil hdiutil iconutil shasum ditto; do
        if command -v "${tool}" >/dev/null 2>&1; then
            echo "  [OK] ${tool}"
        else
            echo "  [MISSING] ${tool} (Xcode Command Line Tools / macOS system tool)"
            missing=1
        fi
    done

    return "${missing}"
}

if [[ "${CHECK_DEPS_ONLY}" == "true" ]]; then
    check_dependencies
    exit $?
fi

if [[ "$(uname -s)" != "Darwin" ]]; then
    echo "Error: scripts/macos-build.sh must be run on macOS (Darwin)." >&2
    exit 1
fi

if [[ -z "${ARCH}" ]]; then
    case "$(uname -m)" in
        arm64|aarch64) ARCH="arm64" ;;
        x86_64) ARCH="x64" ;;
        *)
            echo "Error: unsupported host architecture '$(uname -m)'. Pass --arch arm64 or --arch x64." >&2
            exit 1
            ;;
    esac
fi

case "${ARCH}" in
    arm64)
        RID="osx-arm64"
        CLANG_ARCH="arm64"
        ;;
    x64|x86_64)
        ARCH="x64"
        RID="osx-x64"
        CLANG_ARCH="x86_64"
        ;;
    *)
        echo "Error: unsupported --arch '${ARCH}'. Expected 'arm64' or 'x64'." >&2
        exit 2
        ;;
esac

if [[ -z "${OUTPUT_DIR}" ]]; then
    OUTPUT_DIR="${REPO_ROOT}/publish/macos-${ARCH}"
fi

DOTNET_BIN=""
if ! DOTNET_BIN="$(resolve_dotnet)"; then
    echo "Error: dotnet (.NET 10 SDK) is not installed, not on PATH, and not found under DOTNET_ROOT." >&2
    exit 1
fi

for tool in clang codesign lipo otool plutil; do
    if ! command -v "${tool}" >/dev/null 2>&1; then
        echo "Error: required macOS tool '${tool}' not found. Install Xcode Command Line Tools (xcode-select --install)." >&2
        exit 1
    fi
done

# Validate and resolve version metadata.
VERSION_LINES="$(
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

const shortVersion = parsed[1];
console.log(effectiveVersion);
console.log(shortVersion);
NODE
)"

APP_VERSION="$(printf '%s\n' "${VERSION_LINES}" | sed -n '1p')"
BUNDLE_SHORT_VERSION="$(printf '%s\n' "${VERSION_LINES}" | sed -n '2p')"

if [[ "${SKIP_WEB}" == "false" ]]; then
    echo "==> Building React/shadcn frontend (src/MailChecker.Web)..."
    pushd "${WEB_DIR}" >/dev/null
    if [[ ! -d node_modules ]]; then
        if [[ -f package-lock.json ]]; then
            run_npm ci
        else
            run_npm install
        fi
    fi
    run_npm run typecheck
    run_npm run build
    popd >/dev/null
elif [[ ! -f "${WEB_DIR}/dist/index.html" ]]; then
    echo "Error: --skip-web was passed, but ${WEB_DIR}/dist/index.html does not exist." >&2
    exit 1
fi

WORK_DIR="$(mktemp -d "${TMPDIR:-/tmp}/mailchecker-macos-build.XXXXXX")"
cleanup() {
    rm -rf "${WORK_DIR}"
}
trap cleanup EXIT

PUBLISH_STAGE="${WORK_DIR}/publish"
mkdir -p "${PUBLISH_STAGE}" "${OUTPUT_DIR}"
OUTPUT_DIR="$(cd -- "${OUTPUT_DIR}" && pwd)"

echo "==> Publishing self-contained single-file MailChecker.Mac (${CONFIGURATION}, ${RID})..."
PUBLISH_ARGS=(
    publish "${MAC_CSPROJ}"
    -c "${CONFIGURATION}"
    -r "${RID}"
    --self-contained true
    -p:PublishSingleFile=true
    -p:IncludeNativeLibrariesForSelfExtract=true
    -p:SkipMacNativeHostBuild=true
    -o "${PUBLISH_STAGE}"
)
if [[ "${CONFIGURATION}" == "Release" ]]; then
    PUBLISH_ARGS+=(-p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false)
fi

"${DOTNET_BIN}" "${PUBLISH_ARGS[@]}"

PUBLISHED_EXE="${PUBLISH_STAGE}/MailChecker.Mac"
if [[ ! -f "${PUBLISHED_EXE}" ]]; then
    echo "Error: expected published binary not found at ${PUBLISHED_EXE}" >&2
    exit 1
fi

PUBLISHED_BYTES="$(wc -c < "${PUBLISHED_EXE}" | tr -d '[:space:]')"
if [[ "${PUBLISHED_BYTES}" -lt 10485760 ]]; then
    echo "Error: expected self-contained single-file binary (>=10 MiB), got ${PUBLISHED_BYTES} bytes at ${PUBLISHED_EXE}." >&2
    exit 1
fi

# Ensure no unexpected sidecar managed binaries leaked out of single-file publish.
UNEXPECTED_FILES="$(find "${PUBLISH_STAGE}" -maxdepth 1 -type f ! -name 'MailChecker.Mac' ! -name '*.xml' ! -name '*.pdb' ! -name '*.dsym')"
if [[ -n "${UNEXPECTED_FILES}" ]]; then
    echo "Error: self-contained single-file publish produced unexpected extra files:" >&2
    printf '%s\n' "${UNEXPECTED_FILES}" >&2
    exit 1
fi

echo "==> Compiling native Objective-C AppKit/WKWebView/Keychain host (${CLANG_ARCH}, macOS 14.0+)..."
DYLIB_STAGE="${WORK_DIR}/libMailCheckerMacNative.dylib"
clang \
    -fobjc-arc \
    -shared \
    -O2 \
    -Wall \
    -Wextra \
    -Werror \
    -mmacosx-version-min=14.0 \
    -arch "${CLANG_ARCH}" \
    -install_name "@loader_path/libMailCheckerMacNative.dylib" \
    -framework Cocoa \
    -framework WebKit \
    -framework Security \
    -framework UserNotifications \
    -framework UniformTypeIdentifiers \
    -framework CoreGraphics \
    "${NATIVE_SOURCE}" \
    -o "${DYLIB_STAGE}"

echo "==> Generating macOS .icns app icon..."
ICNS_STAGE="${WORK_DIR}/MailChecker.icns"
run_node "${REPO_ROOT}/scripts/export-macos-icns.mjs" \
    --repo-root "${REPO_ROOT}" \
    --output "${ICNS_STAGE}"

echo "==> Assembling self-contained Mail Checker.app (${RID})..."
APP_PATH="${OUTPUT_DIR}/Mail Checker.app"
rm -rf "${APP_PATH}"
mkdir -p "${APP_PATH}/Contents/MacOS" "${APP_PATH}/Contents/Resources"

install -m 0755 "${PUBLISHED_EXE}" "${APP_PATH}/Contents/MacOS/MailChecker"
install -m 0755 "${DYLIB_STAGE}" "${APP_PATH}/Contents/MacOS/libMailCheckerMacNative.dylib"
install -m 0644 "${ICNS_STAGE}" "${APP_PATH}/Contents/Resources/MailChecker.icns"
install -m 0644 "${REPO_ROOT}/LICENSE" "${APP_PATH}/Contents/Resources/LICENSE"
if [[ -n "${NOTICES_FILE}" ]]; then
    if [[ ! -f "${NOTICES_FILE}" ]]; then
        echo "Error: --notices-file not found: ${NOTICES_FILE}" >&2
        exit 1
    fi
    install -m 0644 "${NOTICES_FILE}" "${APP_PATH}/Contents/Resources/THIRD_PARTY_NOTICES.md"
fi

printf 'APPL????' > "${APP_PATH}/Contents/PkgInfo"

cat > "${APP_PATH}/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleDevelopmentRegion</key>
	<string>en</string>
	<key>CFBundleDisplayName</key>
	<string>Mail Checker</string>
	<key>CFBundleExecutable</key>
	<string>MailChecker</string>
	<key>CFBundleIconFile</key>
	<string>MailChecker</string>
	<key>CFBundleIdentifier</key>
	<string>org.mailchecker.app</string>
	<key>CFBundleInfoDictionaryVersion</key>
	<string>6.0</string>
	<key>CFBundleName</key>
	<string>Mail Checker</string>
	<key>CFBundlePackageType</key>
	<string>APPL</string>
	<key>CFBundleShortVersionString</key>
	<string>${BUNDLE_SHORT_VERSION}</string>
	<key>CFBundleVersion</key>
	<string>${BUNDLE_SHORT_VERSION}</string>
	<key>MailCheckerReleaseVersion</key>
	<string>${APP_VERSION}</string>
	<key>LSApplicationCategoryType</key>
	<string>public.app-category.productivity</string>
	<key>LSMinimumSystemVersion</key>
	<string>14.0</string>
	<key>NSHighResolutionCapable</key>
	<true/>
	<key>NSHumanReadableCopyright</key>
	<string>Copyright © Mail Checker Contributors (MIT License)</string>
	<key>NSPrincipalClass</key>
	<string>NSApplication</string>
	<key>NSSupportsAutomaticGraphicsSwitching</key>
	<true/>
</dict>
</plist>
EOF

plutil -lint "${APP_PATH}/Contents/Info.plist"

verify_macho_arch() {
    local bin="$1"
    local expected="$2"
    local actual=""
    actual="$(lipo -archs "${bin}")"
    if [[ "${actual}" != "${expected}" ]]; then
        echo "Error: expected architecture '${expected}' for ${bin}, got '${actual}'." >&2
        exit 1
    fi
    local file_desc=""
    if command -v file >/dev/null 2>&1; then
        file_desc=" ($(file -b "${bin}"))"
    fi
    echo "  [OK] arch=${actual}: $(basename -- "${bin}")${file_desc}"
}

verify_no_external_dylibs() {
    local bin="$1"
    local bad=""
    while IFS= read -r dep; do
        dep="${dep#"${dep%%[![:space:]]*}"}"
        dep="${dep%% (*}"
        if [[ -z "${dep}" ]]; then
            continue
        fi
        case "${dep}" in
            /System/Library/*|/usr/lib/*|@loader_path/*|@executable_path/*|@rpath/*)
                ;;
            *)
                bad="${bad}${dep}\n"
                ;;
        esac
    done < <(otool -L "${bin}" | tail -n +2)

    if [[ -n "${bad}" ]]; then
        echo "Error: ${bin} links against non-system external libraries (Homebrew/SDK leak):" >&2
        printf '%b' "${bad}" >&2
        exit 1
    fi
    echo "  [OK] system-only dylibs: $(basename -- "${bin}")"
}

echo "==> Verifying Mach-O architecture and system-only library linkage..."
verify_macho_arch "${APP_PATH}/Contents/MacOS/MailChecker" "${CLANG_ARCH}"
verify_macho_arch "${APP_PATH}/Contents/MacOS/libMailCheckerMacNative.dylib" "${CLANG_ARCH}"
verify_no_external_dylibs "${APP_PATH}/Contents/MacOS/MailChecker"
verify_no_external_dylibs "${APP_PATH}/Contents/MacOS/libMailCheckerMacNative.dylib"

echo "==> Signing Mail Checker.app (identity: ${SIGN_IDENTITY})..."
if [[ "${SIGN_IDENTITY}" == "-" ]]; then
    codesign --force --sign - "${APP_PATH}/Contents/MacOS/libMailCheckerMacNative.dylib"
    codesign --force --sign - "${APP_PATH}/Contents/MacOS/MailChecker"
    codesign --force --sign - "${APP_PATH}"
else
    codesign --force --options runtime --timestamp --sign "${SIGN_IDENTITY}" \
        "${APP_PATH}/Contents/MacOS/libMailCheckerMacNative.dylib"
    codesign --force --options runtime --timestamp --entitlements "${ENTITLEMENTS_PATH}" --sign "${SIGN_IDENTITY}" \
        "${APP_PATH}/Contents/MacOS/MailChecker"
    codesign --force --options runtime --timestamp --entitlements "${ENTITLEMENTS_PATH}" --sign "${SIGN_IDENTITY}" \
        "${APP_PATH}"
fi

codesign --verify --deep --strict --verbose=2 "${APP_PATH}"
echo "==> Build complete: ${APP_PATH}"

if [[ "${RUN_AFTER_BUILD}" == "true" ]]; then
    echo "==> Launching ${APP_PATH}/Contents/MacOS/MailChecker ${APP_ARGS[*]:-}..."
    exec "${APP_PATH}/Contents/MacOS/MailChecker" ${APP_ARGS[@]+"${APP_ARGS[@]}"}
fi
