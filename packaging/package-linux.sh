#!/usr/bin/env bash
# Packs the finished Linux programs.
#
#   package-linux.sh <folder with the published programs> <version> <output folder>
#
# The folder holds what `dotnet publish -r linux-x64` wrote for src/Removexa.App and src/Removexa.Helper: the two
# programs and the libraries that the application loads from its own folder. Debugging files are left out.
#
# Writes Removexa-<version>-linux-x64.{tar.gz,deb,rpm}, and .AppImage when APPIMAGETOOL names that program. rpmbuild and
# dpkg-deb have to be installed. The names are what App Launcher and the update check look for.
set -euo pipefail

programs="$(cd "${1:?folder with the programs required}" && pwd)"
version="${2:?version required}"
mkdir -p "${3:?output folder required}"
output="$(cd "$3" && pwd)"

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(dirname "$here")"
id=io.github.igorbabayan.removexa
name="Removexa-$version-linux-x64"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "package-linux: '$version' is not Major.Minor.Patch" >&2; exit 1; }
binaries="removexa removexa-helper libSkiaSharp.so libHarfBuzzSharp.so libe_sqlite3.so"
for binary in $binaries; do
  [ -f "$programs/$binary" ] || { echo "package-linux: $programs/$binary is missing" >&2; exit 1; }
done

# ----- Portable archive: everything at the top level, as App Launcher expects it -----
portable="$work/portable"
mkdir -p "$portable"
for binary in $binaries; do install -m 755 "$programs/$binary" "$portable/"; done
install -m 755 "$here/linux/install.sh" "$portable/"
install -m 644 "$here/linux/$id.desktop" "$here/linux/$id.policy" "$here/linux/$id.metainfo.xml" "$root/LICENSE" "$portable/"
install -m 644 "$root/assets/removexa.png" "$portable/$id.png"
install -m 644 "$root/assets/logo.svg" "$portable/$id.svg"
tar -C "$portable" --owner=0 --group=0 --numeric-owner --sort=name -czf "$output/$name.tar.gz" .

# ----- File tree of the packages, made by the same script that users run -----
staging="$work/staging"
DESTDIR="$staging" sh "$portable/install.sh" > /dev/null

# ----- DEB -----
deb="$work/deb"
cp -a "$staging" "$deb"
mkdir -p "$deb/DEBIAN" "$deb/usr/share/doc/removexa"
mv "$deb/usr/share/licenses/removexa/LICENSE" "$deb/usr/share/doc/removexa/copyright"
rm -r "$deb/usr/share/licenses"
cat > "$deb/DEBIAN/control" << CONTROL
Package: removexa
Version: $version
Architecture: amd64
Section: admin
Priority: optional
Maintainer: ${MAINTAINER:-Igor Babayan <IgorBabayan@users.noreply.github.com>}
Installed-Size: $(du -sk "$deb/usr" | cut -f1)
Depends: libc6 (>= 2.35), libfontconfig1, libx11-6, libice6, libsm6, libssl3 | libssl3t64, pkexec | policykit-1
Recommends: libgl1, libxi6, libxrandr2, libxcursor1, timeshift | snapper
Homepage: https://github.com/IgorBabayan/removexa
Description: Remove applications cleanly and stay in control
 Removexa uninstalls applications with the package manager that installed
 them, creates a verified recovery point first, and shows what stayed behind.
 Everything that is cleaned up can be restored from quarantine.
CONTROL
dpkg-deb --root-owner-group -Zxz --build "$deb" "$output/$name.deb" > /dev/null

# ----- RPM -----
rpmbuild -bb --quiet --target x86_64 --define "_topdir $work/rpm" --define "version_ $version" \
  --define "staging $staging" "$here/linux/removexa.spec"
cp "$work"/rpm/RPMS/x86_64/*.rpm "$output/$name.rpm"

# ----- AppImage: has no helper, so it can list applications, and remove them once the helper is installed -----
if [ -n "${APPIMAGETOOL:-}" ]; then
  app="$work/Removexa.AppDir"
  mkdir -p "$app"
  cp -a "$staging/usr" "$app/"
  rm -r "$app/usr/lib/removexa/removexa-helper" "$app/usr/share/polkit-1"
  cp "$here/linux/$id.desktop" "$root/assets/removexa.png" "$app/"
  mv "$app/removexa.png" "$app/$id.png"
  ln -s "$id.png" "$app/.DirIcon"
  ln -s usr/bin/removexa "$app/AppRun"
  APPIMAGE_EXTRACT_AND_RUN=1 ARCH=x86_64 "$APPIMAGETOOL" --no-appstream "$app" "$output/$name.AppImage" > /dev/null
fi

ls "$output"
