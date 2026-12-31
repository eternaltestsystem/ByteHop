#!/usr/bin/env bash
# Installs ByteHop for the current user: asks for language, folder, desktop shortcut and start, copies the
# AppImage, adds ByteHop to the application menu and puts uninstall.sh next to it. No root rights needed.
# Updates come later through ByteHop itself: Velopack replaces the AppImage in this folder.
#
#   sh install.sh        asks the questions
#   sh install.sh -y     takes the defaults without asking
# Started with sh, it goes on in bash.
if [ -z "${BASH_VERSION:-}" ]; then exec bash "$0" "$@"; fi
set -eu

here=$(cd "$(dirname "$0")" && pwd)
app_name="ByteHop.AppImage"
yes=0
[ "${1:-}" = "-y" ] && yes=1

case "${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}" in
    de*) lang=de ;;
    *) lang=en ;;
esac

t() { if [ "$lang" = de ]; then printf '%s' "$1"; else printf '%s' "$2"; fi; }

# ask "question" default(y/n) -> returns 0 for yes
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

fail() { printf '%s\n' "$1" >&2; exit 1; }

[ -f "$here/$app_name" ] || fail "$(t "$app_name fehlt neben install.sh." "$app_name is missing next to install.sh.")"
[ "$(id -u)" != 0 ] || fail "$(t "Bitte ohne sudo starten: ByteHop wird nur für Dich installiert." \
    "Please run without sudo: ByteHop is installed for you only.")"

# Language
if [ "$yes" = 0 ]; then
    default_choice=1; [ "$lang" = en ] && default_choice=2
    read -r -p "Sprache / Language: 1 = Deutsch, 2 = English [$default_choice] " choice || choice=""
    case "${choice:-$default_choice}" in
        1) lang=de ;;
        2) lang=en ;;
    esac
fi

echo
t "ByteHop installieren" "Install ByteHop"; echo
echo "------------------"

# Folder: empty, new, or one that already holds ByteHop (then it is replaced, settings stay).
default_dir="$HOME/Applications/ByteHop"
while :; do
    if [ "$yes" = 1 ]; then
        dir="$default_dir"
    else
        read -r -p "$(t "Ordner" "Folder") [$default_dir] " dir || dir=""
        dir="${dir:-$default_dir}"
    fi
    # shellcheck disable=SC2088 # a typed ~ arrives as text and is expanded here
    case "$dir" in
        "~") dir="$HOME" ;;
        "~/"*) dir="$HOME/${dir#\~/}" ;;
    esac
    case "$dir" in
        /*) ;;
        *) dir="$PWD/$dir" ;;
    esac

    if [ -d "$dir" ] && [ -n "$(ls -A "$dir" 2>/dev/null)" ] && [ ! -f "$dir/$app_name" ]; then
        t "Der Ordner ist nicht leer. Bitte einen leeren oder neuen Ordner wählen." \
          "The folder is not empty. Please choose an empty or a new folder."; echo
    elif ! mkdir -p "$dir" 2>/dev/null || [ ! -w "$dir" ]; then
        t "In diesen Ordner kann nicht geschrieben werden." "This folder cannot be written to."; echo
    else
        break
    fi
    [ "$yes" = 0 ] || exit 1
done

desktop_shortcut=0
ask "$(t "Verknüpfung auf dem Desktop?" "Shortcut on the desktop?")" y && desktop_shortcut=1
start_now=0
ask "$(t "ByteHop danach starten?" "Launch ByteHop afterwards?")" y && start_now=1

# Copy: a running ByteHop from this folder would keep the old file busy.
pkill -f "$dir/$app_name" 2>/dev/null || true
cp -f "$here/$app_name" "$dir/$app_name.new"
chmod 755 "$dir/$app_name.new"
mv -f "$dir/$app_name.new" "$dir/$app_name"
cp -f "$here/bytehop.png" "$dir/bytehop.png"
cp -f "$here/uninstall.sh" "$dir/uninstall.sh"
chmod 755 "$dir/uninstall.sh"

# Application menu
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
mkdir -p "$apps"
menu_entry="$apps/bytehop.desktop"
cat > "$menu_entry" <<EOF
[Desktop Entry]
Type=Application
Name=ByteHop
Comment=$(t "Dateien zwischen Geräten übertragen" "Move files between devices")
Exec="$dir/$app_name"
Icon=$dir/bytehop.png
Terminal=false
Categories=Network;FileTransfer;
StartupWMClass=ByteHop
EOF
chmod 644 "$menu_entry"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$apps" >/dev/null 2>&1 || true

# Desktop shortcut
desktop_file=""
if [ "$desktop_shortcut" = 1 ]; then
    desktop_dir=$(xdg-user-dir DESKTOP 2>/dev/null || true)
    [ -n "$desktop_dir" ] && [ "$desktop_dir" != "$HOME" ] || desktop_dir="$HOME/Desktop"
    mkdir -p "$desktop_dir"
    desktop_file="$desktop_dir/bytehop.desktop"
    cp -f "$menu_entry" "$desktop_file"
    chmod 755 "$desktop_file"
    # GNOME starts a .desktop file on the desktop only once it is marked as trusted.
    command -v gio >/dev/null 2>&1 && gio set "$desktop_file" metadata::trusted true 2>/dev/null || true
fi

# What uninstall.sh removes besides this folder.
cat > "$dir/.install-info" <<EOF
lang=$lang
menu_entry=$menu_entry
desktop_file=$desktop_file
EOF

echo
t "ByteHop ist installiert in $dir." "ByteHop is installed in $dir."; echo
t "Deinstallieren: $dir/uninstall.sh" "Uninstall: $dir/uninstall.sh"; echo

if [ "$start_now" = 1 ]; then
    nohup "$dir/$app_name" >/dev/null 2>&1 &
fi
