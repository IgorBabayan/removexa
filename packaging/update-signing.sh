#!/usr/bin/env bash
# Update signing for .github/workflows/release.yml, using the repository secrets
#   UPDATE_SIGNING_KEY  private key (PEM, or that PEM base64-encoded on one line), not password-protected
#   UPDATE_PUBLIC_KEY   the matching public key (same formats)
# Supported keys: ECDSA P-256 / P-384, or RSA with at least 2048 bits. For example:
#   openssl ecparam -name prime256v1 -genkey -noout | openssl pkey -out update-signing.pem
#   openssl pkey -in update-signing.pem -pubout -out update-public.pem
#
# Usage:
#   update-signing.sh check              both secrets are valid and form a key pair (fails the run early)
#   update-signing.sh public-key <file>  writes UPDATE_PUBLIC_KEY as a normalized PEM (to check a signature by hand)
#   update-signing.sh embed              prints UPDATE_PUBLIC_KEY as base64 DER on one line; the build compiles it into
#                                        the application, which then accepts only updates signed with the other half
#   update-signing.sh sign <dir>         writes <file>.sig next to every file in <dir> and verifies each one
#
# The format is the one App Launcher uses for its own releases (packaging/update-signing.sh in the game-dock
# repository), so one key pair and one verifier serve all of them. A .sig file holds the base64 `openssl dgst -sha256 -sign` signature of its file. Manual check:
#   openssl base64 -d -A -in file.sig -out file.sig.bin
#   openssl dgst -sha256 -verify update-public.pem -signature file.sig.bin file
set -euo pipefail

die() {
  echo "::error::$*" >&2
  exit 1
}

WORK="$(mktemp -d)"
chmod 700 "$WORK"
trap 'rm -rf "$WORK"' EXIT

# ===== Reading the secrets =====
# Accepted for both keys (whitespace, CRLF and literal "\n" escapes are tolerated):
#   - PEM text                                   -----BEGIN PUBLIC KEY----- / PRIVATE KEY / EC / RSA PRIVATE KEY
#   - PEM text encoded as base64                 LS0tLS1CRUdJTi...
#   - DER encoded as base64 (PEM without header) MFkwEwYHKoZIzj0CAQYI... / MIGHAgEAMBMGByqGSM49...
#   - OpenSSH keys                               ssh-rsa / ecdsa-sha2-nistp256 AAAA... , -----BEGIN OPENSSH PRIVATE KEY-----
# Anything else fails with a description of what the secret looks like (never its content).

# describe <file>: what the secret looks like, without revealing it.
describe() {
  local file="$1" length compact
  length="$(wc -c < "$file" | tr -d ' ')"
  compact="$(tr -d ' \r\n\t' < "$file")"
  if grep -q -- "-----BEGIN" "$file"; then
    echo "a PEM block '$(grep -o -- '-----BEGIN [A-Z0-9 ]*-----' "$file" | head -n1)' that OpenSSL cannot read ($length characters)"
  elif [[ "$compact" == "<"* ]]; then
    echo "XML ($length characters; .NET RSAKeyValue keys are not supported, export the key as PEM)"
  elif [[ "$compact" == "{"* ]]; then
    echo "JSON ($length characters; JWK keys are not supported, export the key as PEM)"
  elif [[ "$compact" =~ ^[0-9a-fA-F]+$ ]]; then
    echo "hex text of $(( ${#compact} / 2 )) bytes"
  elif printf '%s' "$compact" | openssl base64 -d -A > "$WORK/describe.bin" 2>/dev/null && [ -s "$WORK/describe.bin" ]; then
    local bytes
    bytes="$(wc -c < "$WORK/describe.bin" | tr -d ' ')"
    case "$bytes" in
      32 | 64) echo "base64 of $bytes raw bytes, i.e. most likely a raw Ed25519 key (NetSparkle / minisign style); Ed25519 is not supported" ;;
      *) echo "base64 of $bytes bytes that are not a DER key" ;;
    esac
  else
    echo "text of $length characters that is not PEM, base64 or an OpenSSH key"
  fi
}

# decode <secret name> <public|private> <out file>: the secret as an OpenSSL-readable PEM file.
decode() {
  local name="$1" kind="$2" out="$3" value="${!1:-}" text="$WORK/$1.text" compact
  [ -n "$value" ] || die "The $name secret is empty in this run."

  printf '%s\n' "$value" | tr -d '\r' > "$text"
  # Pasted from JSON / a .env file: "-----BEGIN ...-----\nMIIB...\n-----END ...-----"
  if grep -q -- '-----BEGIN' "$text" && grep -q '\\n' "$text"; then
    sed -i.bak 's/\\n/\n/g' "$text"
  fi
  # Leading spaces (copied from an indented block) break PEM parsing.
  sed -i.bak 's/^[[:space:]]*//' "$text"
  compact="$(tr -d ' \n\t' < "$text")"

  if grep -q -- '-----BEGIN' "$text"; then
    cp "$text" "$out"
  elif grep -Eq '^ssh-ed25519 ' "$text"; then
    die "$name is an OpenSSH Ed25519 key; Ed25519 is not supported, use ECDSA or RSA."
  elif grep -Eq '^(ssh-rsa|ecdsa-sha2-nistp(256|384|521)) ' "$text"; then
    ssh_public_to_pem "$name" "$text" "$out"
    return
  elif printf '%s' "$compact" | openssl base64 -d -A > "$WORK/$name.bin" 2>/dev/null && [ -s "$WORK/$name.bin" ]; then
    if grep -aq -- '-----BEGIN' "$WORK/$name.bin"; then
      tr -d '\r' < "$WORK/$name.bin" > "$out"        # base64 of PEM text
    elif [ "$kind" = public ] && openssl pkey -inform DER -passin pass: -in "$WORK/$name.bin" -noout 2>/dev/null; then
      # base64 DER of a private key (checked first: some OpenSSL builds also read a private key for -pubin).
      die "$name holds a private key; it must be the public key."
    elif [ "$kind" = public ] && openssl pkey -inform DER -pubin -in "$WORK/$name.bin" -out "$out" 2>/dev/null; then
      return
    elif [ "$kind" = private ] && openssl pkey -inform DER -passin pass: -in "$WORK/$name.bin" -out "$out" 2>/dev/null; then
      return
    else
      die "$name is not a key OpenSSL can read: it looks like $(describe "$text")."
    fi
  else
    die "$name is not a key OpenSSL can read: it looks like $(describe "$text")."
  fi

  # OpenSSH private keys use their own container: convert to PKCS#8 with ssh-keygen.
  if grep -q -- '-----BEGIN OPENSSH PRIVATE KEY-----' "$out"; then
    [ "$kind" = private ] || die "$name holds a private key; it must be the public key."
    command -v ssh-keygen > /dev/null || die "$name is an OpenSSH key, but ssh-keygen is not available to convert it."
    chmod 600 "$out"
    ssh-keygen -p -q -P "" -N "" -m PKCS8 -f "$out" > /dev/null 2>&1 ||
      die "$name is an OpenSSH private key that could not be converted (password-protected?)."
    if grep -q -- '-----BEGIN OPENSSH PRIVATE KEY-----' "$out"; then
      die "$name is an OpenSSH Ed25519 key; Ed25519 is not supported, use ECDSA or RSA."
    fi
  fi
}

# ssh_public_to_pem <name> <in> <out>: "ssh-rsa AAAA..." / "ecdsa-sha2-nistp256 AAAA..." -> PKCS#8 PEM.
ssh_public_to_pem() {
  local name="$1" in="$2" out="$3"
  command -v ssh-keygen > /dev/null || die "$name is an OpenSSH key, but ssh-keygen is not available to convert it."
  head -n1 "$in" > "$WORK/$name.ssh.pub"
  ssh-keygen -e -m PKCS8 -f "$WORK/$name.ssh.pub" > "$out" 2>/dev/null ||
    die "$name looks like an OpenSSH public key but could not be converted."
}

# public_key <out>: UPDATE_PUBLIC_KEY as SubjectPublicKeyInfo PEM ("BEGIN PUBLIC KEY"), after checking its type.
public_key() {
  local out="$1" text bits
  decode UPDATE_PUBLIC_KEY public "$WORK/public.in"
  # Some OpenSSL 3 builds accept a private key for -pubin and silently use its public half: refuse it explicitly,
  # so the signing key can never end up embedded in (or confused with) the public one.
  if grep -q -- "PRIVATE KEY-----" "$WORK/public.in"; then
    die "UPDATE_PUBLIC_KEY holds a private key; it must be the public key ('BEGIN PUBLIC KEY')."
  fi
  openssl pkey -pubin -in "$WORK/public.in" -out "$out" 2>/dev/null ||
    die "UPDATE_PUBLIC_KEY is not a key OpenSSL can read: it looks like $(describe "$WORK/public.in")."

  text="$(openssl pkey -pubin -in "$out" -noout -text)"
  if grep -q '^Modulus:' <<< "$text"; then
    bits="$(sed -n 's/^Public-Key: (\([0-9]*\) bit).*/\1/p' <<< "$text" | head -n1)"
    [ "${bits:-0}" -ge 2048 ] || die "The RSA update key has ${bits:-?} bits; use at least 2048."
  elif ! grep -Eq 'ASN1 OID: (prime256v1|secp384r1)' <<< "$text"; then
    # P-521 would sign as well, but the application could not verify it.
    die "Unsupported update key type: use ECDSA (P-256, P-384) or RSA (2048+ bits). Ed25519 is not supported."
  fi
}

# private_key <out>: UPDATE_SIGNING_KEY as an unencrypted PKCS#8 PEM.
private_key() {
  local out="$1"
  (umask 077 && decode UPDATE_SIGNING_KEY private "$WORK/private.in") || exit 1
  (umask 077 && openssl pkey -in "$WORK/private.in" -passin pass: -out "$out" 2>/dev/null) ||
    die "UPDATE_SIGNING_KEY is not a private key, or it is password-protected (not supported)."
}

# check_pair <private> <public>
check_pair() {
  openssl pkey -in "$1" -pubout -out "$WORK/derived.pem"
  cmp -s "$WORK/derived.pem" "$2" || die "UPDATE_SIGNING_KEY and UPDATE_PUBLIC_KEY are not a key pair."
}

# require_secrets <name...>: reports every missing one at once, not just the first.
require_secrets() {
  local name missing=()
  for name in "$@"; do
    [ -n "${!name:-}" ] || missing+=("$name")
  done
  [ "${#missing[@]}" -eq 0 ] && return 0
  for name in "${missing[@]}"; do
    echo "::error::The $name secret is empty in this run." >&2
  done
  die "Missing: ${missing[*]}. Add them under Settings > Secrets and variables > Actions > Secrets > Repository secrets" \
    "(names are case-sensitive; not Environment, Dependabot or Codespaces secrets; UPDATE_PUBLIC_KEY may also be a repository variable)."
}

case "${1:-}" in
  check)
    require_secrets UPDATE_SIGNING_KEY UPDATE_PUBLIC_KEY
    public_key "$WORK/public.pem"
    private_key "$WORK/private.pem"
    check_pair "$WORK/private.pem" "$WORK/public.pem"
    echo "Update signing keys are valid and match."
    ;;

  public-key)
    target="${2:?output file required}"
    public_key "$WORK/public.pem"
    mkdir -p "$(dirname "$target")"
    cp "$WORK/public.pem" "$target"
    echo "Wrote update public key to $target"
    ;;

  embed)
    public_key "$WORK/public.pem"
    openssl pkey -pubin -in "$WORK/public.pem" -outform DER | openssl base64 -A
    echo
    ;;

  sign)
    dir="${2:?directory required}"
    [ -d "$dir" ] || die "$dir is not a directory."
    require_secrets UPDATE_SIGNING_KEY UPDATE_PUBLIC_KEY
    public_key "$WORK/public.pem"
    private_key "$WORK/private.pem"
    check_pair "$WORK/private.pem" "$WORK/public.pem"

    count=0
    shopt -s nullglob
    for file in "$dir"/*; do
      [ -f "$file" ] || continue
      [[ "$file" == *.sig ]] && continue

      openssl dgst -sha256 -sign "$WORK/private.pem" -out "$WORK/signature.bin" "$file"
      # Self-check with the public key, so a release can never ship a signature that does not verify.
      openssl dgst -sha256 -verify "$WORK/public.pem" -signature "$WORK/signature.bin" "$file" > /dev/null ||
        die "Signature of $(basename "$file") does not verify."
      openssl base64 -A -in "$WORK/signature.bin" -out "$file.sig"
      echo "Signed $(basename "$file")"
      count=$((count + 1))
    done

    [ "$count" -gt 0 ] || die "Nothing to sign in $dir."
    ;;

  *)
    echo "Usage: $0 check | public-key <file> | embed | sign <dir>" >&2
    exit 2
    ;;
esac
