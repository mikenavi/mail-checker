#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd -- "${SCRIPT_DIR}/.." && pwd)"
WEB_DIR="${REPO_ROOT}/src/MailChecker.Web"
LINUX_CSPROJ="${REPO_ROOT}/src/MailChecker.Linux/MailChecker.Linux.csproj"

CONFIGURATION="Release"
RUNTIME="linux-x64"
OUTPUT_DIR="${REPO_ROOT}/publish/linux-x64"
SELF_CONTAINED="false"
SINGLE_FILE="false"
SKIP_WEB="false"
RUN_AFTER_BUILD="false"
CHECK_DEPS_ONLY="false"
INSTALL_USER="false"
APP_ARGS=()

usage() {
    cat <<'EOF'
Usage: ./scripts/linux-build.sh [options] [-- <app-args...>]

Reproducible build, publish, dependency check, and run script for MailChecker on Linux x64.
Does not install system packages and does not touch existing user config/secrets.

Options:
  --check-deps         Check build and Linux runtime dependencies without building.
  --skip-web           Skip building src/MailChecker.Web (requires existing dist/index.html).
  --debug              Build Debug configuration instead of Release.
  --self-contained     Publish a self-contained linux-x64 bundle (bundles .NET runtime).
  --single-file        Publish with -p:PublishSingleFile=true.
  --output <dir>       Output directory (default: publish/linux-x64).
  --install-user       Install published app into ~/.local/share/mailchecker/app,
                       create ~/.local/bin/mailchecker launcher and desktop menu entry.
  --run                Run the published mailchecker binary after building.
  -h, --help           Show this help message.

Examples:
  ./scripts/linux-build.sh --check-deps
  ./scripts/linux-build.sh
  ./scripts/linux-build.sh --single-file --run
  ./scripts/linux-build.sh --skip-web --run -- --minimized
  ./scripts/linux-build.sh --install-user
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --check-deps)
            CHECK_DEPS_ONLY="true"
            shift
            ;;
        --skip-web)
            SKIP_WEB="true"
            shift
            ;;
        --debug)
            CONFIGURATION="Debug"
            shift
            ;;
        --self-contained)
            SELF_CONTAINED="true"
            shift
            ;;
        --single-file)
            SINGLE_FILE="true"
            shift
            ;;
        --output)
            if [[ $# -lt 2 ]]; then
                echo "Error: --output requires a directory path." >&2
                exit 2
            fi
            OUTPUT_DIR="$2"
            shift 2
            ;;
        --install-user)
            INSTALL_USER="true"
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
        return 127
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

LDCONFIG_CACHE=""
if command -v ldconfig >/dev/null 2>&1; then
    LDCONFIG_CACHE="$(ldconfig -p 2>/dev/null || true)"
fi

check_shared_lib() {
    local soname="$1"
    if [[ -n "${LDCONFIG_CACHE}" ]] && grep -Fq -- "${soname}" <<< "${LDCONFIG_CACHE}"; then
        return 0
    fi
    return 1
}

check_dependencies() {
    local missing_build=0
    local missing_runtime=0

    echo "Checking build toolchain:"
    local dotnet_bin=""
    if dotnet_bin="$(resolve_dotnet)"; then
        echo "  [OK] dotnet: $("${dotnet_bin}" --version)"
    else
        echo "  [MISSING] dotnet (.NET 10 SDK required)"
        missing_build=1
    fi

    if command -v npm >/dev/null 2>&1; then
        echo "  [OK] npm: $(npm --version)"
    elif command -v mise >/dev/null 2>&1 || [[ -x "${HOME}/.local/bin/mise" ]]; then
        echo "  [OK] npm via mise"
    else
        echo "  [MISSING] npm (Node.js 22+ required to build src/MailChecker.Web)"
        missing_build=1
    fi

    echo "Checking Linux desktop runtime libraries:"
    if check_shared_lib "libgtk-3.so.0"; then
        echo "  [OK] GTK 3 (libgtk-3.so.0)"
    else
        echo "  [MISSING] GTK 3 (libgtk-3.so.0)"
        missing_runtime=1
    fi

    if check_shared_lib "libwebkit2gtk-4.1.so.0"; then
        echo "  [OK] WebKit2GTK 4.1 (libwebkit2gtk-4.1.so.0)"
    elif check_shared_lib "libwebkit2gtk-4.0.so.37"; then
        echo "  [OK] WebKit2GTK 4.0 fallback (libwebkit2gtk-4.0.so.37)"
    else
        echo "  [MISSING] WebKit2GTK (libwebkit2gtk-4.1.so.0 or libwebkit2gtk-4.0.so.37)"
        missing_runtime=1
    fi

    if check_shared_lib "libsecret-1.so.0"; then
        echo "  [OK] libsecret-1 (libsecret-1.so.0)"
    else
        echo "  [MISSING] libsecret-1 (libsecret-1.so.0) — required for Secret Service password storage"
        missing_runtime=1
    fi

    if command -v xdg-open >/dev/null 2>&1 || command -v gio >/dev/null 2>&1; then
        echo "  [OK] URL launcher (xdg-open / gio)"
    else
        echo "  [WARN] Neither xdg-open nor gio found (needed to open webmail URLs in browser)"
    fi

    if [[ "${missing_runtime}" -ne 0 ]]; then
        echo ""
        echo "Install missing runtime packages with your distribution package manager, for example:"
        echo "  Debian/Ubuntu: sudo apt install libgtk-3-0 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils"
        echo "  Fedora:        sudo dnf install gtk3 webkit2gtk4.1 libsecret xdg-utils"
        echo "  Arch Linux:    sudo pacman -S gtk3 webkit2gtk-4.1 libsecret xdg-utils"
    fi

    if [[ "${missing_build}" -ne 0 || "${missing_runtime}" -ne 0 ]]; then
        return 1
    fi
    return 0
}

if [[ "${CHECK_DEPS_ONLY}" == "true" ]]; then
    check_dependencies
    exit $?
fi

DOTNET_BIN=""
if ! DOTNET_BIN="$(resolve_dotnet)"; then
    echo "Error: dotnet (.NET 10 SDK) is not installed, not on PATH, and not found under DOTNET_ROOT." >&2
    exit 1
fi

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

echo "==> Publishing MailChecker.Linux (${CONFIGURATION}, ${RUNTIME}, self-contained=${SELF_CONTAINED}, single-file=${SINGLE_FILE})..."
mkdir -p "${OUTPUT_DIR}"

PUBLISH_ARGS=(
    publish "${LINUX_CSPROJ}"
    -c "${CONFIGURATION}"
    -r "${RUNTIME}"
    --self-contained "${SELF_CONTAINED}"
    -o "${OUTPUT_DIR}"
)

if [[ "${SINGLE_FILE}" == "true" ]]; then
    PUBLISH_ARGS+=(-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true)
    if [[ "${SELF_CONTAINED}" == "true" && "${CONFIGURATION}" == "Release" ]]; then
        PUBLISH_ARGS+=(-p:EnableCompressionInSingleFile=true)
    fi
fi

if [[ "${CONFIGURATION}" == "Release" ]]; then
    PUBLISH_ARGS+=(-p:DebugType=None -p:DebugSymbols=false)
fi

"${DOTNET_BIN}" "${PUBLISH_ARGS[@]}"

BIN_PATH="${OUTPUT_DIR}/mailchecker"
if [[ ! -x "${BIN_PATH}" ]]; then
    chmod +x "${BIN_PATH}" 2>/dev/null || true
fi

echo "==> Build complete: ${BIN_PATH}"

escape_desktop_exec() {
    local s="$1"
    s="${s//\\/\\\\}"
    s="${s//\"/\\\"}"
    s="${s//\`/\\\`}"
    s="${s//\$/\\\$}"
    s="${s//%/%%}"
    printf '%s' "${s}"
}

if [[ "${INSTALL_USER}" == "true" ]]; then
    if [[ -n "${XDG_DATA_HOME:-}" && "${XDG_DATA_HOME}" == /* ]]; then
        XDG_DATA="${XDG_DATA_HOME}"
    else
        XDG_DATA="${HOME}/.local/share"
    fi
    APP_INSTALL_DIR="${XDG_DATA}/mailchecker/app"
    USER_BIN_DIR="${HOME}/.local/bin"
    APPLICATIONS_DIR="${XDG_DATA}/applications"
    INSTALLED_BIN="${APP_INSTALL_DIR}/mailchecker"
    LAUNCHER_LINK="${USER_BIN_DIR}/mailchecker"
    DESKTOP_FILE="${APPLICATIONS_DIR}/mailchecker.desktop"

    RESOLVED_OUTPUT_DIR="$(cd -- "${OUTPUT_DIR}" && pwd -P)"
    RESOLVED_INSTALL_DIR=""
    if [[ -d "${APP_INSTALL_DIR}" ]]; then
        RESOLVED_INSTALL_DIR="$(cd -- "${APP_INSTALL_DIR}" && pwd -P)"
    fi
    if [[ -n "${RESOLVED_INSTALL_DIR}" && "${RESOLVED_OUTPUT_DIR}" == "${RESOLVED_INSTALL_DIR}" ]]; then
        echo "Error: --output (${RESOLVED_OUTPUT_DIR}) matches the user install directory (${APP_INSTALL_DIR}). Choose a separate output directory." >&2
        exit 1
    fi

    if [[ -x "${BIN_PATH}" ]]; then
        echo "==> Sending graceful --exit to any running instance..."
        if ! "${BIN_PATH}" --exit; then
            echo "Error: running MailChecker instance did not exit cleanly. Close it from the tray and retry." >&2
            exit 1
        fi
    fi

    echo "==> Installing to ${APP_INSTALL_DIR}..."
    mkdir -p "$(dirname -- "${APP_INSTALL_DIR}")" "${USER_BIN_DIR}" "${APPLICATIONS_DIR}"
    rm -rf "${APP_INSTALL_DIR}.new" "${APP_INSTALL_DIR}.old"
    mkdir -p "${APP_INSTALL_DIR}.new"
    cp -a "${OUTPUT_DIR}/." "${APP_INSTALL_DIR}.new/"
    if [[ -d "${APP_INSTALL_DIR}" ]]; then
        mv "${APP_INSTALL_DIR}" "${APP_INSTALL_DIR}.old"
    fi
    if ! mv "${APP_INSTALL_DIR}.new" "${APP_INSTALL_DIR}"; then
        if [[ -d "${APP_INSTALL_DIR}.old" && ! -d "${APP_INSTALL_DIR}" ]]; then
            mv "${APP_INSTALL_DIR}.old" "${APP_INSTALL_DIR}" || true
        fi
        rm -rf "${APP_INSTALL_DIR}.new" || true
        echo "Error: failed to install ${APP_INSTALL_DIR}." >&2
        exit 1
    fi
    rm -rf "${APP_INSTALL_DIR}.old"

    ln -sfn "${INSTALLED_BIN}" "${LAUNCHER_LINK}"

    ICONS_HICOLOR_DIR="${XDG_DATA}/icons/hicolor"
    if [[ -f "${REPO_ROOT}/scripts/export-linux-icons.mjs" ]] && run_node "${REPO_ROOT}/scripts/export-linux-icons.mjs" --output-dir "${ICONS_HICOLOR_DIR}" >/dev/null 2>&1; then
        ICON_NAME="mailchecker"
    elif [[ -f "${REPO_ROOT}/src/MailChecker.App/Assets/MailChecker.svg" ]]; then
        mkdir -p "${ICONS_HICOLOR_DIR}/scalable/apps"
        cp "${REPO_ROOT}/src/MailChecker.App/Assets/MailChecker.svg" "${ICONS_HICOLOR_DIR}/scalable/apps/mailchecker.svg"
        ICON_NAME="mailchecker"
    else
        ICON_NAME="mail-unread"
    fi

    ESCAPED_EXEC="$(escape_desktop_exec "${INSTALLED_BIN}")"
    cat > "${DESKTOP_FILE}" <<EOF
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
Icon=${ICON_NAME}
Terminal=false
Categories=Network;Email;
Keywords=mail;email;imap;gmail;yandex;tray;notifier;
StartupNotify=false
EOF

    if command -v update-desktop-database >/dev/null 2>&1; then
        update-desktop-database -q "${APPLICATIONS_DIR}" || true
    fi
    if command -v gtk-update-icon-cache >/dev/null 2>&1; then
        gtk-update-icon-cache -q -t -f "${ICONS_HICOLOR_DIR}" || true
    fi

    echo "==> Installed:"
    echo "    Binary:        ${INSTALLED_BIN}"
    echo "    CLI symlink:   ${LAUNCHER_LINK}"
    echo "    Desktop entry: ${DESKTOP_FILE}"
    echo "    Icons:         ${ICONS_HICOLOR_DIR}"
    echo "    User config:   ${XDG_CONFIG_HOME:-${HOME}/.config}/mailchecker/settings.json (unchanged)"
    echo "    Logs:          ${XDG_STATE_HOME:-${HOME}/.local/state}/mailchecker/logs/mailchecker.log"
fi

if [[ "${RUN_AFTER_BUILD}" == "true" ]]; then
    echo "==> Launching ${BIN_PATH} ${APP_ARGS[*]:-}..."
    exec "${BIN_PATH}" ${APP_ARGS[@]+"${APP_ARGS[@]}"}
fi
