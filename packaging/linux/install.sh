#!/bin/sh
# Installs the portable archive for all users: the application, and the helper with its Polkit policy that removals
# need. Without this step Removexa only lists applications. Remove it again with: sudo ./install.sh --uninstall
set -eu

id=io.github.igorbabayan.removexa
root="${DESTDIR:-}"
# The programs and the libraries that they load from their own folder.
lib=/usr/lib/removexa
files="
$lib/removexa
$lib/removexa-helper
$lib/libSkiaSharp.so
$lib/libHarfBuzzSharp.so
$lib/libe_sqlite3.so
/usr/share/polkit-1/actions/$id.policy
/usr/share/applications/$id.desktop
/usr/share/metainfo/$id.metainfo.xml
/usr/share/icons/hicolor/256x256/apps/$id.png
/usr/share/icons/hicolor/scalable/apps/$id.svg
/usr/share/licenses/removexa/LICENSE
"
command=/usr/bin/removexa

if [ -z "$root" ] && [ "$(id -u)" -ne 0 ]; then
  echo "Run it with administrator rights: sudo $0 $*" >&2
  exit 1
fi

if [ "${1:-}" = "--uninstall" ]; then
  for file in $files $command; do rm -f "$root$file"; done
  rmdir "$root$lib" "$root/usr/share/licenses/removexa" 2> /dev/null || true
  echo "Removexa was removed. Backups of system files stay in /var/lib/removexa until you delete them."
  exit 0
fi

here="$(cd "$(dirname "$0")" && pwd)"
for file in $files; do
  mode=644
  case "$file" in "$lib"/*) mode=755 ;; esac
  install -D -m "$mode" "$here/${file##*/}" "$root$file"
done
# Relative, so it also points to the right place inside a package tree and an AppImage.
mkdir -p "$root/usr/bin"
ln -sf "../lib/removexa/removexa" "$root$command"
echo "Removexa is installed. Start it from the application menu or with: removexa"
