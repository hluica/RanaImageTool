#!/usr/bin/env bash
# Verifies the expiry date of the committed Six Labors license without printing its secret key.
set -euo pipefail

license_path="${1:-sixlabors.lic}"
warning_window_days=180

fail() {
  printf '::error::%s\n' "$*" >&2
  exit 1
}

warn() {
  printf '::warning::%s\n' "$*" >&2
}

[[ -f "$license_path" ]] || fail "Six Labors license file was not found: $license_path"

# Remove line endings, then extract only the expiry field. Never echo the complete file.
expiry="$(tr -d '\r\n' < "$license_path" | sed -n 's/.*ExpiryDateUtc=\([^;]*\).*/\1/p')"
[[ -n "$expiry" ]] || fail "ExpiryDateUtc could not be read from $license_path."

if [[ "$expiry" =~ ^([0-9]{4})-([0-9]{2})-([0-9]{2})T([0-9]{2}):([0-9]{2}):([0-9]{2})(\.[0-9]+)?Z$ ]]; then
  seconds_expiry="${BASH_REMATCH[1]}-${BASH_REMATCH[2]}-${BASH_REMATCH[3]}T${BASH_REMATCH[4]}:${BASH_REMATCH[5]}:${BASH_REMATCH[6]}Z"
else
  fail "ExpiryDateUtc is not a valid UTC timestamp: $expiry"
fi

to_epoch() {
  # Try GNU date first, then BSD/macOS date. Both receive the seconds-normalized timestamp.
  local value="$1"
  date -u -d "$value" +%s 2>/dev/null || date -u -j -f '%Y-%m-%dT%H:%M:%SZ' "$value" +%s 2>/dev/null
}

expiry_epoch="$(to_epoch "$seconds_expiry" || true)"
[[ -n "$expiry_epoch" ]] || fail "Could not convert expiry '$expiry' to an epoch timestamp on this platform."

now_epoch="$(date -u +%s)"
if (( expiry_epoch <= now_epoch )); then
  fail "Six Labors license expired at $seconds_expiry UTC (threshold $seconds_expiry)."
fi

remaining=$(( expiry_epoch - now_epoch ))
warning_seconds=$(( warning_window_days * 86400 ))
if (( remaining < warning_seconds )); then
  warn "Six Labors license expires on $expiry (UTC threshold $seconds_expiry); renew before that date."
fi

printf 'Six Labors license is valid through %s UTC.\n' "$seconds_expiry"
