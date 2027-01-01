#!/bin/sh
# Verifies the built .deb and AppImage packages.
# For CI use only — installs and removes the .deb system-wide using sudo.
#
# Usage: linux/packaging/check.sh <dir>
set -eu

if [ "$#" -ne 1 ]; then
  echo "Usage: $0 <dir>" >&2
  exit 1
fi

dir="$1"
id=io.github.igorsyrbu.OpenBoard

set -- "$dir"/*.deb
[ "$#" -eq 1 ] && [ -f "$1" ] || { echo "Expected exactly one .deb in $dir" >&2; exit 1; }
deb="$(realpath "$1")"

set -- "$dir"/*.AppImage
[ "$#" -eq 1 ] && [ -f "$1" ] || { echo "Expected exactly one .AppImage in $dir" >&2; exit 1; }
appimage="$(realpath "$1")"

echo "Installing $deb"
sudo apt-get install -y "$deb"

guide="$(openboard help 2>&1)"
echo "$guide" | grep -q 'Working with OpenBoard tasks' || {
  echo "Unexpected 'openboard help' output:" >&2
  echo "$guide" >&2
  exit 1
}

desktop_file="/usr/share/applications/$id.desktop"
icon_file="/usr/share/icons/hicolor/256x256/apps/$id.png"
desktop-file-validate "$desktop_file"
[ -f "$icon_file" ] || { echo "Missing icon: $icon_file" >&2; exit 1; }

# Smoke-test launching the GUI under Xvfb (timeout exit code 124 means it stayed up).
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
status=0
OPENBOARD_STORE="$tmp/OpenBoard.sqlite" \
  XDG_DATA_HOME="$tmp/data" \
  XDG_CONFIG_HOME="$tmp/config" \
  xvfb-run -a timeout 5 openboard || status=$?
if [ "$status" -ne 124 ]; then
  echo "Expected openboard GUI to stay running until timeout (124), got $status" >&2
  exit 1
fi

sudo apt-get remove -y openboard
hash -r
if command -v openboard >/dev/null 2>&1; then
  echo "openboard is still on PATH after removal: $(command -v openboard)" >&2
  exit 1
fi

chmod +x "$appimage"
appimage_guide="$(APPIMAGE_EXTRACT_AND_RUN=1 "$appimage" help 2>&1)"
echo "$appimage_guide" | grep -q 'Working with OpenBoard tasks' || {
  echo "Unexpected AppImage help output:" >&2
  echo "$appimage_guide" >&2
  exit 1
}

echo "Package checks passed."
