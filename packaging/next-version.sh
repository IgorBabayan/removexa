#!/usr/bin/env bash
# Prints the version of the next release.
#
#   next-version.sh <Directory.Build.props>  < released tags, one per line (v0.1.0, v0.1.1, ...)
#
# The <Version> in Directory.Build.props is the lowest version the release may have (raise it for a minor or major
# release). When it is already released, the next patch after the highest release is used instead, so merging into
# release never fails on a version that was released before.
set -euo pipefail

properties="${1:?usage: next-version.sh <Directory.Build.props> < released-tags}"
pattern='^[0-9]+\.[0-9]+\.[0-9]+$'

configured="$(sed -n 's:^[[:space:]]*<Version>\([^<]*\)</Version>.*:\1:p' "$properties" | head -n 1)"
if [[ ! "$configured" =~ $pattern ]]; then
  echo "next-version: <Version> in $properties must be Major.Minor.Patch (found '$configured')." >&2
  exit 1
fi

# Tags that are not plain versions (pre-releases, anything made by hand) do not count.
highest="$(sed -e 's/\r$//' -e 's/^[vV]//' | { grep -E "$pattern" || true; } | sort -V | tail -n 1)"

if [ -z "$highest" ] || [ "$(printf '%s\n%s\n' "$configured" "$highest" | sort -V | tail -n 1)" != "$highest" ]; then
  echo "$configured"
else
  IFS=. read -r major minor patch <<< "$highest"
  echo "$major.$minor.$((patch + 1))"
fi
