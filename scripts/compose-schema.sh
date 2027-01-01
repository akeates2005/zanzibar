#!/usr/bin/env bash
# Writes the platform schema followed by every team's file to the path given. The result is what the platform is pointed at
# (Poc__SchemaPath) when other teams' types are wanted. Plain concatenation: composable `use import` belongs with the
# multi-team schema gate (DECISIONS.md, "Second team slice").
set -euo pipefail
out="${1:?usage: compose-schema.sh <output file>}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cat "$root/authz/schema.zed" "$root"/authz/teams/*/*.zed > "$out"
