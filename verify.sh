#!/usr/bin/env bash
# The only definition of "passing" (PRD: Testing and quality gates). CI runs this same script.
# Every stage either passes, fails the script, or is listed as SKIPPED in the summary with its reason.
# A SKIPPED stage is NOT a pass.
set -uo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"

PASSED=(); SKIPPED=()
red() { printf '\033[31m%s\033[0m\n' "$*"; }
stage() { printf '\n== %s ==\n' "$1"; }
pass() { PASSED+=("$1"); }
skip() { SKIPPED+=("$1 -- $2"); printf 'SKIPPED: %s\n' "$2"; }
fail() { red "FAILED: $1"; summary; exit 1; }
summary() {
  printf '\n---------------- verify.sh summary ----------------\n'
  for s in "${PASSED[@]:-}"; do [[ -n "$s" ]] && printf '  PASS     %s\n' "$s"; done
  for s in "${SKIPPED[@]:-}"; do [[ -n "$s" ]] && printf '  SKIPPED  %s\n' "$s"; done
}
need() { command -v "$1" >/dev/null 2>&1 || fail "required tool '$1' not found on PATH"; }

need zed; need spicedb; need bash

# --- Phase 1: the model, proven in isolation -------------------------------------------------
stage "Schema: zed validate (seed tuples + full access matrix)"
# schema.zed is the compiled output of root.zed, committed so that the app, the tests and deploy-schema all read one file.
compiled="$(mktemp -d)"
zed schema compile authz/root.zed --out "$compiled/schema.zed" || { rm -rf "${compiled:?}"; fail "authz/root.zed does not compile"; }
diff authz/schema.zed "$compiled/schema.zed"; stale=$?
rm -rf "${compiled:?}"
(( stale == 0 )) || fail "authz/schema.zed is not what authz/root.zed compiles to. Run: zed schema compile authz/root.zed --out authz/schema.zed"
# A schema file that root.zed does not import would be reviewed but never deployed.
while IFS= read -r part; do
  grep -qxF "import \"${part#authz/}\"" authz/root.zed || fail "authz/root.zed does not import $part"
done < <(find authz/core authz/teams -name '*.zed')
while IFS= read -r rules; do
  zed validate --fail-on-warn "$rules" || fail "$rules"
done < <(find authz -name '*validation.yaml' | sort)
zed validate --fail-on-warn authz/schema.zed || fail "authz/schema.zed"
# Guard against the matrix being silently thinned: each of the 10 users x 7 PRD columns must be asserted
# (true or false; zed checks the value against the schema). Presence is checked by name, not by count.
missing=0
for u in priya sam alice bob heidi carol dave erin grace frank; do
  for cell in customer:acme#view commerce/domain:acme-uk#admin commerce/wallet:uk-ops#spend \
              commerce/subscription:m365-e3#change_quantity commerce/subscription:m365-e3#cancel commerce/wallet:ie-ops#view \
              customer:globex#view; do
    grep -qxE "\s+- \"${cell}@user:${u}\"" authz/core/validation.yaml || { red "matrix cell not asserted: ${cell}@user:${u}"; missing=$((missing+1)); }
  done
done
(( missing == 0 )) || fail "$missing PRD matrix cell(s) missing from authz/core/validation.yaml"
pass "zed validate: schema.zed matches its sources + every *validation.yaml (all 70 PRD matrix cells present and passing)"

stage "Schema: loads into a live SpiceDB"
SMOKE_PORT="${VERIFY_SPICEDB_PORT:-50061}"; SMOKE_METRICS="${VERIFY_SPICEDB_METRICS_PORT:-9091}"
SMOKE_KEY="verify-smoke-key"; SMOKE_STATE="$(mktemp -d)"
SPICEDB_PRESHARED_KEY="$SMOKE_KEY" SPICEDB_GRPC_PORT="$SMOKE_PORT" SPICEDB_METRICS_PORT="$SMOKE_METRICS" \
  SPICEDB_STATE_DIR="$SMOKE_STATE" scripts/spicedb-local.sh start || fail "could not start native spicedb"
smoke() { SPICEDB_GRPC_PORT="$SMOKE_PORT" SPICEDB_STATE_DIR="$SMOKE_STATE" scripts/spicedb-local.sh stop >/dev/null; rm -rf "$SMOKE_STATE"; }
trap smoke EXIT
Z=(zed --endpoint "localhost:$SMOKE_PORT" --token "$SMOKE_KEY" --insecure)
"${Z[@]}" schema write authz/schema.zed >/dev/null || fail "schema.zed rejected by live SpiceDB"
"${Z[@]}" schema read | grep -q "definition commerce/subscription" || fail "schema read-back missing 'commerce/subscription'"
pass "live SpiceDB accepts schema.zed and returns it"

stage "Compose file and Dockerfiles: static checks"
# Always runs: localhost-only ports, a pinned SpiceDB image, telemetry off, no baked secrets, non-root images, and that the API's
# authority matches the name tokens carry. Needs python3 with PyYAML.
command -v python3 >/dev/null 2>&1 || fail "python3 is required for the Compose checks"
python3 scripts/check-compose.py || fail "docker-compose.yml / Dockerfile checks"
pass "compose and Dockerfile static checks"

stage "Compose file: docker compose config"
if command -v docker >/dev/null 2>&1; then
  docker compose config -q || fail "docker-compose.yml"
  pass "docker compose config"
else
  skip "compose" "docker not installed (DECISIONS.md D2/D3): CI builds and runs the images; their runtime configuration is rehearsed by the published-build stage"
fi

# --- Phase 2+: .NET --------------------------------------------------------------------------
need dotnet
export PATH="$HOME/.local/bin:$PATH"   # native spicedb/zed install location (DECISIONS.md D2)

stage ".NET: restore and vulnerability audit"
# A plain restore is skipped when nothing changed, and NuGet's audit is skipped with it, so an advisory published since the
# last real restore would only show up in a clean clone. --force always audits. Without access to nuget.org this fails (NU1900).
dotnet restore Poc.sln --force || fail "dotnet restore (an NU190x error is the vulnerability audit: update the package it names)"
pass "dotnet restore --force (NuGet vulnerability audit, warnings as errors)"

stage ".NET: formatting"
dotnet format Poc.sln --verify-no-changes || fail "dotnet format (run 'dotnet format Poc.sln' to fix)"
pass "dotnet format --verify-no-changes"

stage ".NET: build (nullable on, warnings are errors)"
dotnet build Poc.sln -c Release --nologo -v quiet || fail "dotnet build"
pass "dotnet build (Release, warnings as errors)"

stage "Schema: the rules between teams (deploy-schema --check)"
# The same command that deploys, against the SpiceDB started above: the names, the contract for a team's type, and what one
# team's rules may reach in another's. It has no production schema to compare with here.
Poc__SpiceDb__Endpoint="http://localhost:$SMOKE_PORT" Poc__SpiceDb__PresharedKey="$SMOKE_KEY" Poc__SpiceDb__AllowInsecureTransport=true \
  dotnet src/Poc.Api/bin/Release/net10.0/Poc.Api.dll deploy-schema --schema "$PWD/authz/schema.zed" --check || fail "deploy-schema --check"
pass "deploy-schema --check: the schema keeps the rules between teams"

stage "Schema: the C# constants are current with authz/schema.zed"
# CLAUDE.md has the commands that write these files.
constants() { # <namespace> <file> <--shared | --team prefix>
  dotnet src/Poc.Api/bin/Release/net10.0/Poc.Api.dll schema-constants --schema authz/schema.zed "${@:3}" \
    --namespace "$1" --out "$2" --check || fail "schema-constants: $2"
}
constants Poc.Application.Authorization.Schema src/Poc.Application/Authorization/Schema/Shared.g.cs --shared
constants Poc.Application.Authorization.Schema src/Poc.Application/Authorization/Schema/Commerce.g.cs --team commerce
constants Poc.Shipping.Schema src/Poc.Shipping/Schema/Shared.g.cs --shared
constants Poc.Shipping.Schema src/Poc.Shipping/Schema/Shipping.g.cs --team shipping
pass "schema-constants --check: the generated constants match schema.zed"

# Runs one test project and fails if it ran no tests (a misconfigured project must not pass).
run_tests() { # <label> <project>
  local out; out="$(mktemp)"
  dotnet test "$2" -c Release --no-build --nologo 2>&1 | tee "$out"
  local rc=${PIPESTATUS[0]}
  local line; line="$(grep -E '^(Passed|Failed)!' "$out" | tail -1)"
  rm -f "$out"
  (( rc == 0 )) || fail "$1 tests"
  local count; count="$(sed -nE 's/.*Passed:[[:space:]]*([0-9]+).*/\1/p' <<<"$line")"
  [[ -n "$count" && "$count" -gt 0 ]] || fail "$1 tests ran no tests"
  pass "$1 tests ($count passed)"
}

stage "Unit + architecture tests (schema constants, layering)"
run_tests "unit" tests/Poc.UnitTests

stage "Integration tests (adapter against a real SpiceDB)"
run_tests "integration" tests/Poc.IntegrationTests

# --- Phase 5: the React client ---------------------------------------------------------------
need node; need npm
if [[ -d web/node_modules ]]; then :; else
  stage "Web: install dependencies"
  (cd web && npm ci) || fail "npm ci"
fi

stage "Web: API types are current with web/openapi.json"
# The generated types are checked in. Regenerate to a temporary file and compare, so this works before and after a commit.
(cd web && npx --no-install openapi-typescript openapi.json -o src/api/.schema.check.ts >/dev/null) || fail "openapi-typescript"
if ! diff -q web/src/api/schema.ts web/src/api/.schema.check.ts >/dev/null; then
  rm -f web/src/api/.schema.check.ts
  fail "web/src/api/schema.ts is out of date: run 'npm run gen:api' in web/"
fi
rm -f web/src/api/.schema.check.ts
pass "generated API types match web/openapi.json"

stage "Web: TypeScript strict, ESLint, unit tests, production build"
(cd web && npm run typecheck --silent) || fail "tsc --noEmit (strict)"
(cd web && npm run lint --silent) || fail "eslint"
(cd web && npm test --silent 2>&1 | tail -6) ; [[ ${PIPESTATUS[0]} -eq 0 ]] || fail "client unit tests"
(cd web && npm run build --silent >/dev/null) || fail "vite build"
pass "client: tsc strict, eslint (0 warnings), vitest, vite build"

stage "Web: Playwright journeys against the native stack (SpiceDB, issuer, API, client) in Chrome"
# Playwright starts the native processes itself, so this needs no Docker. CI also runs the journeys against Compose. Chrome must be installed.
command -v google-chrome >/dev/null 2>&1 || fail "google-chrome is required for the end-to-end journeys"
(cd web && npx --no-install playwright test 2>&1 | grep -vE 'WebServer|chunk|dynamic import|codeSplitting|chunkSize' | tail -12) ; [[ ${PIPESTATUS[0]} -eq 0 ]] || fail "Playwright journeys"
pass "10 Playwright journeys (the PRD's five, plus the README demonstration)"

stage "Web: the same journeys against the published API serving the client (rehearses the container images)"
# `dotnet publish` output in the Production environment with the built client in wwwroot, every setting from the environment,
# and the issuer reached by a different name than its tokens carry: everything about `docker compose up` but the runtime.
(cd web && npm run e2e:published --silent 2>&1 | grep -vE 'WebServer|chunk|dynamic import|codeSplitting|chunkSize' | tail -12) ; [[ ${PIPESTATUS[0]} -eq 0 ]] || fail "published-build rehearsal"
pass "the same 10 journeys, and the page's security policy, against the published API serving the built client"

stage "Test hygiene: no engine, API or issuer processes left behind"
# Test engines are started with --metrics-enabled=false (the dev helper keeps metrics on), so any survivor is a test leak.
# The end-to-end stack is identified by its fixed ports and project names.
# Anchored to the executable (the command line must start with it), so a shell whose text merely mentions these names never matches.
leaks="$(pgrep -af '^[^ ]*spicedb serve .*(--metrics-enabled=false|--metrics-addr=127\.0\.0\.1:9092)|^[^ ]*dotnet .*(Poc\.Api|Poc\.DevIssuer|Poc\.AuthzService|Poc\.Shipping)\.dll' || true)"
if [[ -n "$leaks" ]]; then
  printf '%s\n' "$leaks" | cut -c1-160
  fail "the test run left SpiceDB, API or issuer processes running"
fi
pass "no test processes left running"

summary
# Record which working tree passed; the commit gate in .claude/hooks/bash-guard.py compares against it.
mkdir -p .verify && scripts/worktree-fingerprint.sh > .verify/last-pass
printf '\nverify.sh: OK (%d passed, %d skipped)\n' "${#PASSED[@]}" "${#SKIPPED[@]}"
