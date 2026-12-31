#!/usr/bin/env bash
# Removes ByteHop as install.sh set it up: the files in this folder, the entry in the application menu and
# the shortcut on the desktop. Settings, log and trash stay unless the answer to the last question is yes.
#
#   sh uninstall.sh      asks first
#   sh uninstall.sh -y   removes the app without asking and keeps the settings
if [ -z "${BASH_VERSION:-}" ]; then exec bash "$0" "$@"; fi
set -eu

dir=$(cd "$(dirname "$0")" && pwd)
app_name="ByteHop.AppImage"
yes=0
[ "${1:-}" = "-y" ] && yes=1

lang=en
menu_entry=""
desktop_file=""
if [ -f "$dir/.install-info" ]; then
    while IFS='=' read -r key value; do
        case "$key" in
            lang) lang="$value" ;;
            menu_entry) menu_entry="$value" ;;
            desktop_file) desktop_file="$value" ;;
        esac
    done < "$dir/.install-info"
fi

t() { if [ "$lang" = de ]; then printf '%s' "$1"; else printf '%s' "$2"; fi; }

ask() {
    local answer hint
    if [ "$2" = y ]; then hint=$(t "[J/n]" "[Y/n]"); else hint=$(t "[j/N]" "[y/N]"); fi
    if [ "$yes" = 1 ]; then [ "$2" = y ]; return; fi
    read -r -p "$1 $hint " answer || answer=""
    case "${answer:-$2}" in
        [JjYy]*) return 0 ;;
        *) return 1 ;;
    esac
}

[ -f "$dir/$app_name" ] || { t "Hier ist kein ByteHop installiert." "ByteHop is not installed here."; echo; exit 1; }

ask "$(t "ByteHop aus $dir deinstallieren?" "Uninstall ByteHop from $dir?")" y || exit 0
remove_data=0
ask "$(t "Auch Einstellungen, Protokoll und Papierkorb löschen?" "Also delete settings, log and trash?")" n && remove_data=1

pkill -f "$dir/$app_name" 2>/dev/null || true

# Only entries that point to this installation.
for file in "$menu_entry" "$desktop_file"; do
    if [ -n "$file" ] && [ -f "$file" ] && grep -qF "$dir/$app_name" "$file"; then
        rm -f "$file"
    fi
done
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$apps" >/dev/null 2>&1 || true

# Only the files install.sh put here; the folder goes if nothing else is left in it.
rm -f "$dir/$app_name" "$dir/bytehop.png" "$dir/.install-info" "$dir/uninstall.sh"
rmdir "$dir" 2>/dev/null || true

# Downloaded updates of Velopack.
rm -rf "/var/tmp/velopack/ByteHop.Desktop" 2>/dev/null || true

if [ "$remove_data" = 1 ]; then
    rm -rf "${XDG_CONFIG_HOME:-$HOME/.config}/ByteHop" "${XDG_DATA_HOME:-$HOME/.local/share}/ByteHop"
fi

t "ByteHop ist deinstalliert." "ByteHop is uninstalled."; echo
