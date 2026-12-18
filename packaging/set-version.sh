#!/usr/bin/env bash
# Writes the release version into Directory.Build.props, so the programs, the Windows file properties and the packages
# all show the same one.
#
#   set-version.sh <version> [repository root]
set -euo pipefail

version="${1:?usage: set-version.sh <version> [root]}"
root="${2:-$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)}"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "set-version: '$version' is not Major.Minor.Patch" >&2; exit 1; }

properties="$root/Directory.Build.props"
grep -q '<Version>[^<]*</Version>' "$properties" || { echo "set-version: $properties has no <Version>" >&2; exit 1; }
# Into a second file first, so a failure keeps the original.
sed "s:<Version>[^<]*</Version>:<Version>$version</Version>:" "$properties" > "$properties.tmp"
mv "$properties.tmp" "$properties"
