#!/usr/bin/env bash
# Tests for packaging/update-signing.sh with throw-away keys (run by ci.yml, and so before every release).
# Usage: bash packaging/tests/update-signing-tests.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/update-signing.sh"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

failures=0
pass() { echo "ok   - $1"; }
fail() { echo "FAIL - $1"; failures=$((failures + 1)); }

# expect_ok <name> <command...> / expect_fail <name> <expected message> <command...>
expect_ok() {
  local name="$1"; shift
  if "$@" > "$WORK/out" 2>&1; then pass "$name"; else fail "$name: $(cat "$WORK/out")"; fi
}
expect_fail() {
  local name="$1" message="$2"; shift 2
  if "$@" > "$WORK/out" 2>&1; then
    fail "$name: succeeded"
  elif grep -q -- "$message" "$WORK/out"; then
    pass "$name"
  else
    fail "$name: unexpected output: $(cat "$WORK/out")"
  fi
}

# Keys
openssl ecparam -name prime256v1 -genkey -noout -out "$WORK/ec.key"
openssl pkey -in "$WORK/ec.key" -pubout -out "$WORK/ec.pub"
openssl pkey -in "$WORK/ec.key" -out "$WORK/ec.pk8"
openssl ecparam -name prime256v1 -genkey -noout -out "$WORK/other.key"
openssl pkey -in "$WORK/other.key" -pubout -out "$WORK/other.pub"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$WORK/rsa.key" 2> /dev/null
openssl pkey -in "$WORK/rsa.key" -pubout -out "$WORK/rsa.pub"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:1024 -out "$WORK/weak.key" 2> /dev/null
openssl pkey -in "$WORK/weak.key" -pubout -out "$WORK/weak.pub"
openssl genpkey -algorithm ED25519 -out "$WORK/ed.key"
openssl pkey -in "$WORK/ed.key" -pubout -out "$WORK/ed.pub"
openssl pkey -in "$WORK/ec.key" -aes256 -passout pass:secret -out "$WORK/encrypted.key"

with_keys() { # <private file> <public file> <command...>
  local private="$1" public="$2"; shift 2
  UPDATE_SIGNING_KEY="$(cat "$private")" UPDATE_PUBLIC_KEY="$(cat "$public")" "$@"
}

# ===== check =====
expect_ok "check: ECDSA pair (PEM)" with_keys "$WORK/ec.key" "$WORK/ec.pub" bash "$SCRIPT" check
expect_ok "check: RSA pair" with_keys "$WORK/rsa.key" "$WORK/rsa.pub" bash "$SCRIPT" check
expect_ok "check: base64-encoded secrets" env \
  UPDATE_SIGNING_KEY="$(openssl base64 -A -in "$WORK/ec.key")" \
  UPDATE_PUBLIC_KEY="$(openssl base64 -A -in "$WORK/ec.pub")" \
  bash "$SCRIPT" check
expect_ok "check: CRLF line endings" env \
  UPDATE_SIGNING_KEY="$(sed 's/$/\r/' "$WORK/ec.key")" \
  UPDATE_PUBLIC_KEY="$(sed 's/$/\r/' "$WORK/ec.pub")" \
  bash "$SCRIPT" check
expect_fail "check: keys of different pairs" "not a key pair" \
  with_keys "$WORK/ec.key" "$WORK/other.pub" bash "$SCRIPT" check
expect_fail "check: missing signing key" "Missing: UPDATE_SIGNING_KEY\." \
  env UPDATE_SIGNING_KEY= UPDATE_PUBLIC_KEY="$(cat "$WORK/ec.pub")" bash "$SCRIPT" check
expect_fail "check: both keys missing are reported together" "Missing: UPDATE_SIGNING_KEY UPDATE_PUBLIC_KEY" \
  env -u UPDATE_SIGNING_KEY -u UPDATE_PUBLIC_KEY bash "$SCRIPT" check
expect_fail "sign: missing keys" "Missing: UPDATE_SIGNING_KEY" \
  env -u UPDATE_SIGNING_KEY UPDATE_PUBLIC_KEY="$(cat "$WORK/ec.pub")" bash "$SCRIPT" sign "$WORK"
expect_fail "check: missing public key" "Missing: UPDATE_PUBLIC_KEY" \
  env -u UPDATE_PUBLIC_KEY UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" bash "$SCRIPT" check
expect_fail "check: garbage secret" "not a key OpenSSL can read" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY="not a key" bash "$SCRIPT" check
expect_fail "check: private key given as public key" "holds a private key" \
  with_keys "$WORK/ec.key" "$WORK/ec.key" bash "$SCRIPT" check
expect_fail "check: PKCS#8 private key given as public key" "holds a private key" \
  with_keys "$WORK/ec.key" "$WORK/ec.pk8" bash "$SCRIPT" check
expect_fail "check: base64 private key given as public key" "holds a private key" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY="$(openssl base64 -A -in "$WORK/ec.key")" \
  bash "$SCRIPT" check
expect_fail "check: certificate-like garbage as public key" "PEM block '-----BEGIN PUBLIC KEY-----' that OpenSSL cannot read" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" \
  UPDATE_PUBLIC_KEY="$(printf -- '-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----')" bash "$SCRIPT" check
expect_fail "check: Ed25519" "Ed25519 is not supported" \
  with_keys "$WORK/ed.key" "$WORK/ed.pub" bash "$SCRIPT" check
expect_fail "check: RSA-1024" "at least 2048" \
  with_keys "$WORK/weak.key" "$WORK/weak.pub" bash "$SCRIPT" check
expect_fail "check: password-protected key" "password-protected" \
  with_keys "$WORK/encrypted.key" "$WORK/ec.pub" bash "$SCRIPT" check

# ===== other key formats =====
der_b64() { openssl "$@" -outform DER | openssl base64 -A; } # der_b64 <pkey/ec args...>
EC_PUB_DER="$(der_b64 pkey -pubin -in "$WORK/ec.pub")"
EC_PK8_DER="$(der_b64 pkey -in "$WORK/ec.key")"
EC_SEC1_DER="$(der_b64 ec -in "$WORK/ec.key" 2> /dev/null)"

expect_ok "format: base64 DER public + PKCS#8 private (PEM without headers)" \
  env UPDATE_SIGNING_KEY="$EC_PK8_DER" UPDATE_PUBLIC_KEY="$EC_PUB_DER" bash "$SCRIPT" check
expect_ok "format: base64 DER SEC1 private key" \
  env UPDATE_SIGNING_KEY="$EC_SEC1_DER" UPDATE_PUBLIC_KEY="$EC_PUB_DER" bash "$SCRIPT" check
expect_ok "format: base64 DER split over lines" \
  env UPDATE_SIGNING_KEY="$EC_PK8_DER" UPDATE_PUBLIC_KEY="$(fold -w 20 <<< "$EC_PUB_DER")" bash "$SCRIPT" check
expect_fail "format: base64 DER private key as public key" "holds a private key" \
  env UPDATE_SIGNING_KEY="$EC_PK8_DER" UPDATE_PUBLIC_KEY="$EC_PK8_DER" bash "$SCRIPT" check
expect_ok "format: PEM with literal \\n escapes" env \
  UPDATE_SIGNING_KEY="$(awk '{printf "%s\\n", $0}' "$WORK/ec.key")" \
  UPDATE_PUBLIC_KEY="$(awk '{printf "%s\\n", $0}' "$WORK/ec.pub")" \
  bash "$SCRIPT" check
expect_ok "format: indented PEM" env \
  UPDATE_SIGNING_KEY="$(sed 's/^/    /' "$WORK/ec.key")" UPDATE_PUBLIC_KEY="$(sed 's/^/  /' "$WORK/ec.pub")" \
  bash "$SCRIPT" check
expect_ok "format: PKCS#1 RSA public key" env \
  UPDATE_SIGNING_KEY="$(cat "$WORK/rsa.key")" \
  UPDATE_PUBLIC_KEY="$(openssl rsa -in "$WORK/rsa.key" -RSAPublicKey_out 2> /dev/null)" \
  bash "$SCRIPT" check

if command -v ssh-keygen > /dev/null; then
  ssh-keygen -q -t ecdsa -b 256 -N "" -C test -f "$WORK/id_ecdsa"
  ssh-keygen -q -t ed25519 -N "" -C test -f "$WORK/id_ed25519"
  expect_ok "format: OpenSSH ECDSA key pair" with_keys "$WORK/id_ecdsa" "$WORK/id_ecdsa.pub" bash "$SCRIPT" check
  expect_fail "format: OpenSSH Ed25519 public key" "Ed25519 is not supported" \
    with_keys "$WORK/id_ecdsa" "$WORK/id_ed25519.pub" bash "$SCRIPT" check
  expect_fail "format: OpenSSH Ed25519 private key" "Ed25519 is not supported" \
    with_keys "$WORK/id_ed25519" "$WORK/id_ecdsa.pub" bash "$SCRIPT" check
  expect_fail "format: OpenSSH private key as public key" "holds a private key" \
    with_keys "$WORK/id_ecdsa" "$WORK/id_ecdsa" bash "$SCRIPT" check
fi

expect_fail "format: raw Ed25519 key (base64 of 32 bytes)" "raw Ed25519 key" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY="$(head -c 32 /dev/urandom | openssl base64 -A)" \
  bash "$SCRIPT" check
expect_fail "format: .NET XML key" "XML" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY="<RSAKeyValue><Modulus>AQAB</Modulus></RSAKeyValue>" \
  bash "$SCRIPT" check
expect_fail "format: JWK" "JSON" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY='{"kty":"EC","crv":"P-256"}' bash "$SCRIPT" check
expect_fail "format: hex" "hex text of 4 bytes" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY="deadbeef" bash "$SCRIPT" check
expect_fail "format: base64 that is not a key" "not a DER key" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY="$(printf 'hello world, no key' | openssl base64 -A)" \
  bash "$SCRIPT" check
if UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY="deadbeef" bash "$SCRIPT" check 2>&1 | grep -q deadbeef; then
  fail "format: error messages never echo the secret"
else
  pass "format: error messages never echo the secret"
fi

# ===== public-key =====
expect_ok "public-key: writes the key" \
  env UPDATE_PUBLIC_KEY="$(openssl base64 -A -in "$WORK/ec.pub")" bash "$SCRIPT" public-key "$WORK/embedded/key.pem"
if cmp -s "$WORK/embedded/key.pem" "$WORK/ec.pub"; then pass "public-key: normalized SPKI PEM"; else fail "public-key: content differs"; fi

# ===== embed =====
embedded="$(UPDATE_PUBLIC_KEY="$(cat "$WORK/ec.pub")" bash "$SCRIPT" embed)"
if [ "$embedded" = "$(openssl pkey -pubin -in "$WORK/ec.pub" -outform DER | openssl base64 -A)" ]; then
  pass "embed: base64 DER on one line"
else
  fail "embed: $embedded"
fi
expect_fail "embed: never prints a private key" "holds a private key" \
  env UPDATE_PUBLIC_KEY="$(cat "$WORK/ec.key")" bash "$SCRIPT" embed
openssl ecparam -name secp521r1 -genkey -noout -out "$WORK/p521.key"
openssl pkey -in "$WORK/p521.key" -pubout -out "$WORK/p521.pub"
expect_fail "check: P-521, which the application cannot verify" "Unsupported update key type" \
  with_keys "$WORK/p521.key" "$WORK/p521.pub" bash "$SCRIPT" check

# ===== sign =====
mkdir -p "$WORK/dist"
printf 'installer' > "$WORK/dist/Removexa-1.0.0-win-x64-setup.exe"
head -c 2000000 /dev/urandom > "$WORK/dist/Removexa-1.0.0-linux-x64.tar.gz"

expect_ok "sign: signs every file" with_keys "$WORK/ec.key" "$WORK/ec.pub" bash "$SCRIPT" sign "$WORK/dist"
for file in "$WORK/dist/Removexa-1.0.0-win-x64-setup.exe" "$WORK/dist/Removexa-1.0.0-linux-x64.tar.gz"; do
  name="$(basename "$file")"
  if [ -s "$file.sig" ] && [ "$(wc -l < "$file.sig")" -eq 0 ]; then pass "sign: $name.sig is one base64 line"; else fail "sign: $name.sig"; fi
  openssl base64 -d -A -in "$file.sig" -out "$WORK/sig.bin"
  expect_ok "sign: $name.sig verifies" openssl dgst -sha256 -verify "$WORK/ec.pub" -signature "$WORK/sig.bin" "$file"
done
if [ ! -e "$WORK/dist/Removexa-1.0.0-win-x64-setup.exe.sig.sig" ]; then pass "sign: .sig files are not signed again"; else fail "sign: signed a .sig"; fi

expect_ok "sign: re-running replaces signatures" with_keys "$WORK/ec.key" "$WORK/ec.pub" bash "$SCRIPT" sign "$WORK/dist"
if [ "$(find "$WORK/dist" -name '*.sig' | wc -l)" -eq 2 ]; then pass "sign: still one .sig per file"; else fail "sign: .sig count"; fi

printf 'tampered' >> "$WORK/dist/Removexa-1.0.0-win-x64-setup.exe"
openssl base64 -d -A -in "$WORK/dist/Removexa-1.0.0-win-x64-setup.exe.sig" -out "$WORK/sig.bin"
expect_fail "sign: tampered file no longer verifies" "Verification failure" \
  openssl dgst -sha256 -verify "$WORK/ec.pub" -signature "$WORK/sig.bin" "$WORK/dist/Removexa-1.0.0-win-x64-setup.exe"

mkdir -p "$WORK/empty"
expect_fail "sign: empty folder" "Nothing to sign" with_keys "$WORK/ec.key" "$WORK/ec.pub" bash "$SCRIPT" sign "$WORK/empty"
expect_fail "sign: mismatched keys" "not a key pair" with_keys "$WORK/other.key" "$WORK/ec.pub" bash "$SCRIPT" sign "$WORK/dist"

# ===== usage =====
expect_fail "unknown command" "Usage" bash "$SCRIPT" nope

echo
if [ "$failures" -eq 0 ]; then echo "All update signing tests passed."; else echo "$failures update signing test(s) failed."; exit 1; fi
