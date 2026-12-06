#!/bin/sh
# Builds OpenBoard for Linux and installs it for this user: the `openboard` executable (the app, and
# the agent command when given arguments), a desktop entry, and the icon. Nothing needs root.
#
# Needs: Rust (rustup) and the GTK 4 headers: sudo apt install build-essential libgtk-4-dev
set -eu
cd "$(dirname "$0")"

cargo build --release

bin="${XDG_BIN_HOME:-$HOME/.local/bin}"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
id=io.github.igorsyrbu.OpenBoard

install -Dm755 target/release/openboard "$bin/openboard"
# Every app icon goes beside the data for Settings to choose from; an icon already chosen stays.
mkdir -p "$data/OpenBoard/icons"
cp ../site/shared/icons/*.png "$data/OpenBoard/icons/"
[ -f "$data/icons/hicolor/256x256/apps/$id.png" ] ||
  install -Dm644 ../site/shared/icons/columns-dark.png "$data/icons/hicolor/256x256/apps/$id.png"
mkdir -p "$data/applications"
# The full path: launchers don't always have ~/.local/bin on their PATH.
cat > "$data/applications/$id.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=OpenBoard
Comment=Plan. Organize. Execute.
Exec=$bin/openboard
Icon=$id
Categories=Office;ProjectManagement;
StartupWMClass=$id
DESKTOP

echo "installed $bin/openboard"
