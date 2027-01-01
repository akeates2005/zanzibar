#!/usr/bin/env bash
# Reproduces the problem twice: with `zed validate`, then on a live in-memory SpiceDB, to show that the engine accepts the
# reference. Exits 0 when the problem is still there. Needs spicedb and zed on PATH. See README.md.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
fail() { echo "NOT REPRODUCED: $*" >&2; exit 1; }

zed validate --fail-on-warn validation.yaml || fail "zed validate"

export SPICEDB_GRPC_PORT="${SPIKE_SPICEDB_PORT:-50071}" SPICEDB_METRICS_PORT="${SPIKE_SPICEDB_METRICS_PORT:-9093}"
export SPICEDB_PRESHARED_KEY=spike-only-key
SPICEDB_STATE_DIR="$(mktemp -d)"; export SPICEDB_STATE_DIR
local_engine=../../scripts/spicedb-local.sh
trap '"$local_engine" stop >/dev/null; rm -rf "${SPICEDB_STATE_DIR:?}"' EXIT
"$local_engine" start
z() { zed --endpoint "localhost:$SPICEDB_GRPC_PORT" --token "$SPICEDB_PRESHARED_KEY" --insecure "$@"; }
expect() { # <true|false> <user>
  local got; got="$(z permission check shipping/parcel:p view "user:$2" --consistency-full)"
  [[ "$got" == "$1" ]] || fail "$2 views the parcel: expected $1, got $got"
  echo "  $2 can view the parcel: $got"
}

z schema write schema.zed >/dev/null
z relationship create customer:c1 administrator user:c1-admin >/dev/null
z relationship create billing/wallet:w parent customer:c1 >/dev/null
z relationship create shipping/parcel:p parent customer:c2 >/dev/null
echo "Parcel of customer c2, no payer:"
expect false c1-admin
z relationship create shipping/parcel:p payer billing/wallet:w >/dev/null || fail "the engine refused the reference"
echo "Same parcel, paid from a wallet of customer c1 (the engine accepted the reference):"
expect true c1-admin
echo "REPRODUCED"
