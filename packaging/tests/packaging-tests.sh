#!/usr/bin/env bash
# Tests of the release packaging: versions, the projects, the Linux packages, and the file names that App Launcher and
# the update check look for. Run from anywhere: bash packaging/tests/packaging-tests.sh
set -uo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0

check() { # check <name> <expected> <actual>
  if [ "$2" = "$3" ]; then
    echo "ok   $1"
  else
    echo "FAIL $1: expected '$2', got '$3'"
    failed=1
  fi
}

holds() { # holds <name> <command...>
  local name="$1"; shift
  if "$@" > "$work/out" 2>&1; then echo "ok   $name"; else echo "FAIL $name: $(cat "$work/out")"; failed=1; fi
}

next() { # next <configured version> <released tags...>
  printf '<Project>\n  <PropertyGroup>\n    <!-- <Version>9.9.9</Version> in a comment does not count -->\n    <Version>%s</Version>\n    <FileVersion>8.8.8</FileVersion>\n  </PropertyGroup>\n</Project>\n' "$1" > "$work/Directory.Build.props"
  shift
  printf '%s\n' "$@" | bash "$root/packaging/next-version.sh" "$work/Directory.Build.props" 2> /dev/null
}

# --- next-version.sh ---
check "first release uses the configured version"     "0.1.0"  "$(next 0.1.0)"
check "a released version gives the next patch"       "0.1.1"  "$(next 0.1.0 v0.1.0)"
check "the next patch follows the highest release"    "0.1.11" "$(next 0.1.0 v0.1.2 v0.1.10 v0.1.9)"
check "a raised version wins over the releases"       "0.2.0"  "$(next 0.2.0 v0.1.7)"
check "tags without v and with CRLF are understood"   "0.1.3"  "$(next 0.1.0 $'0.1.2\r')"
check "tags that are not versions are ignored"        "0.1.1"  "$(next 0.1.0 v0.1.0 v0.2.0-beta nightly)"
check "a version that is not Major.Minor.Patch fails" "1"      "$(next 0.1 > /dev/null; echo $?)"
holds "the version of this repository is readable"    bash -c "bash '$root/packaging/next-version.sh' '$root/Directory.Build.props' < /dev/null"

# --- set-version.sh ---
mkdir "$work/repo"
cp "$root/Directory.Build.props" "$work/repo/"
bash "$root/packaging/set-version.sh" 7.8.9 "$work/repo"
check "the build properties get the version"          "1" "$(grep -c '<Version>7.8.9</Version>' "$work/repo/Directory.Build.props")"
check "nothing else in the file changes"              "2" "$(diff "$root/Directory.Build.props" "$work/repo/Directory.Build.props" | grep -c '^[<>]')"
check "the next release reads it back"                "7.8.9" "$(bash "$root/packaging/next-version.sh" "$work/repo/Directory.Build.props" < /dev/null)"
check "an invalid version is refused"                 "1" "$(bash "$root/packaging/set-version.sh" '1.0"' "$work/repo" 2> /dev/null; echo $?)"
check "and leaves the file alone"                     "1" "$(grep -c '<Version>7.8.9</Version>' "$work/repo/Directory.Build.props")"

# --- the projects ---
# One version for everything: a project with its own would show another number than the package it is in.
check "no project sets a version of its own"          "0" "$(cat "$root"/src/*/*.csproj "$root"/tests/*/*.csproj | grep -c '<Version>')"
for project in Removexa.App Removexa.Helper; do
  holds "$project is compiled to native code" grep -q '<PublishAot>true</PublishAot>' "$root/src/$project/$project.csproj"
done
holds "the application is called removexa"            grep -q '<AssemblyName>removexa</AssemblyName>' "$root/src/Removexa.App/Removexa.App.csproj"
holds "the helper is called removexa-helper"          grep -q '<AssemblyName>removexa-helper</AssemblyName>' "$root/src/Removexa.Helper/Removexa.Helper.csproj"
for project in "$root"/src/*/*.csproj "$root"/tests/*/*.csproj; do
  holds "the solution has $(basename "$project")" grep -q "/$(basename "$project")\"" "$root/Removexa.slnx"
done

# --- package-linux.sh ---
if command -v rpmbuild > /dev/null && command -v dpkg-deb > /dev/null; then
  mkdir "$work/programs"
  for binary in removexa removexa-helper libSkiaSharp.so libHarfBuzzSharp.so libe_sqlite3.so; do
    printf '#!/bin/sh\n' > "$work/programs/$binary"   # not executable on purpose
  done
  touch "$work/programs/removexa.dbg" "$work/programs/Removexa.Core.pdb"
  holds "the packages are built" bash "$root/packaging/package-linux.sh" "$work/programs" 0.1.5 "$work/dist"
  name="$work/dist/Removexa-0.1.5-linux-x64"
  id=io.github.igorbabayan.removexa

  mkdir "$work/unpacked"
  tar -xzf "$name.tar.gz" -C "$work/unpacked"
  holds "App Launcher finds the program at the top level" test -x "$work/unpacked/removexa"
  check "debugging files are left out"   "0" "$(find "$work/unpacked" -name '*.dbg' -o -name '*.pdb' | wc -l)"
  holds "the archive can be installed"   env DESTDIR="$work/system" sh "$work/unpacked/install.sh"
  holds "with the helper"                test -x "$work/system/usr/lib/removexa/removexa-helper"
  holds "with the libraries next to the application" test -x "$work/system/usr/lib/removexa/libSkiaSharp.so"
  check "the command leads to the application" "$work/system/usr/lib/removexa/removexa" "$(readlink -f "$work/system/usr/bin/removexa")"
  check "by a relative link"             "../lib/removexa/removexa" "$(readlink "$work/system/usr/bin/removexa")"
  holds "and removed again"              env DESTDIR="$work/system" sh "$work/unpacked/install.sh" --uninstall
  check "without leaving files"          "0" "$(find "$work/system" ! -type d | wc -l)"

  contents="$(dpkg-deb --contents "$name.deb")"
  check "the DEB has the helper, owned by root and closed for others" "-rwxr-xr-x root/root" \
    "$(awk '$6 == "./usr/lib/removexa/removexa-helper" { print $1, $2 }' <<< "$contents")"
  check "the DEB has the application and its libraries" "4" "$(grep -cE '\./usr/lib/removexa/(removexa|lib[A-Za-z_0-9]+\.so)$' <<< "$contents")"
  check "the DEB has the command"        "1" "$(grep -c '\./usr/bin/removexa -> \.\./lib/removexa/removexa$' <<< "$contents")"
  check "the DEB has the policy"         "1" "$(grep -c "actions/$id.policy" <<< "$contents")"
  check "the DEB has the version"        "0.1.5" "$(dpkg-deb --field "$name.deb" Version)"
  files="$(rpm -qpl "$name.rpm" 2> /dev/null)"
  check "the RPM has the helper"         "1" "$(grep -c '^/usr/lib/removexa/removexa-helper$' <<< "$files")"
  check "the RPM has the application, its libraries and the command" "5" "$(grep -cE '^/usr/(bin/removexa|lib/removexa/(removexa|lib[A-Za-z_0-9]+\.so))$' <<< "$files")"
  check "the RPM has the policy"         "1" "$(grep -c "actions/$id.policy" <<< "$files")"
  check "missing programs are an error"  "1" "$(bash "$root/packaging/package-linux.sh" "$work/dist" 0.1.5 "$work/x" > /dev/null 2>&1; echo $?)"
else
  echo "skip package-linux.sh: rpmbuild or dpkg-deb is missing"
fi

# --- the parts agree with each other ---
policy_path="$(sed -n 's:.*exec.path">\([^<]*\)<.*:\1:p' "$root/packaging/linux/io.github.igorbabayan.removexa.policy")"
holds "the policy names the path that the application starts" grep -q "Helper = \"$policy_path\"" "$root/src/Removexa.Core/Platform/ElevateLinux.cs"
holds "the installer puts the helper there" grep -q "^${policy_path%/*}/removexa-helper\$\|^\$lib/removexa-helper\$" "$root/packaging/linux/install.sh"
class="$(sed -n 's/^StartupWMClass=//p' "$root/packaging/linux/io.github.igorbabayan.removexa.desktop")"
holds "the desktop entry fits the window" grep -q "AppId = \"$class\"" "$root/src/Removexa.App/Program.cs"
for suffix in win-x64-setup.exe linux-x64.deb linux-x64.rpm linux-x64.AppImage linux-x64.tar.gz; do
  holds "the update check asks for $suffix" grep -q "\"$suffix\"" "$root/src/Removexa.App/Updates.cs"
done
if command -v desktop-file-validate > /dev/null; then
  holds "the desktop entry is valid" desktop-file-validate "$root/packaging/linux/io.github.igorbabayan.removexa.desktop"
fi

# --- the workflows ---
release="$root/.github/workflows/release.yml"
ci="$root/.github/workflows/ci.yml"
holds "a release starts with a closed pull request into release" grep -Eq 'types: \[closed\]' "$release"
holds "and only when it was merged" grep -q 'if: github.event.pull_request.merged' "$release"
check "the private key is used in two steps only" "2" "$(grep -cF 'secrets.UPDATE_SIGNING_KEY' "$release")"
check "both packages are compiled to native code, the application and the helper" "4" \
  "$(grep -cE 'dotnet publish src/Removexa\.(App|Helper) .*-r (win|linux)-x64' "$release")"
check "the public update key is compiled into both applications" "2" "$(grep -cF -- '-p:UpdatePublicKey=' "$release")"
check "every push compiles to native code as well" "2" "$(grep -cE 'dotnet publish src/Removexa\.(App|Helper) ' "$ci")"
holds "the SDK comes from global.json" grep -q 'global-json-file: global.json' "$ci"
check "and in every release job too" "2" "$(grep -c 'global-json-file: global.json' "$release")"

echo
if [ "$failed" -eq 0 ]; then echo "All packaging tests passed."; else echo "Some packaging tests failed."; exit 1; fi
