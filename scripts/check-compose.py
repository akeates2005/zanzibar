#!/usr/bin/env python3
"""Static checks on docker-compose.yml and the Dockerfiles. These invariants (the ones a reviewer would look for) are
enforced without running a container, so they hold where there is no Docker."""
import pathlib
import re
import sys

try:
    import yaml
except ImportError:
    print("SKIP: PyYAML is not installed")
    sys.exit(3)

root = pathlib.Path(__file__).resolve().parent.parent
compose = yaml.safe_load((root / "docker-compose.yml").read_text())
services = compose["services"]
errors: list[str] = []
DIGEST = r"@sha256:[0-9a-f]{64}"


def check(condition: bool, message: str) -> None:
    if not condition:
        errors.append(message)


check(set(services) == {"spicedb", "issuer", "authz", "api"}, f"unexpected services: {sorted(services)} (the API serves the client, so there is no web service)")

for name, service in services.items():
    for port in service.get("ports", []):
        check(str(port).startswith("127.0.0.1:"), f"{name}: port {port} is not bound to localhost (PRD: localhost only)")

    inner_ports = [str(port).split(":")[-1] for port in service["ports"]]
    probe = " ".join(service.get("healthcheck", {}).get("test", []))
    check(any(port in probe for port in inner_ports), f"{name}: needs a healthcheck on the port it serves ({inner_ports})")
    dependencies = service.get("depends_on", {})
    check(isinstance(dependencies, dict) and all(d.get("condition") == "service_healthy" for d in dependencies.values()), f"{name}: must wait until what it depends on is healthy")

spicedb = services["spicedb"]
check(re.fullmatch(r"authzed/spicedb:v\d+\.\d+\.\d+" + DIGEST, spicedb["image"]) is not None, f"spicedb image must be a release tag with its digest, got {spicedb['image']}")
ci = re.search(r"SPICEDB_VERSION: (\S+)", (root / ".github/workflows/ci.yml").read_text())
check(ci is not None and f":v{ci[1]}@" in spicedb["image"], "the spicedb image and SPICEDB_VERSION in .github/workflows/ci.yml must be the same version, or verify.sh tests another engine")
check("--datastore-engine=memory" in spicedb["command"], "spicedb must use the memory datastore")
check("--telemetry-endpoint=" in spicedb["command"], "spicedb telemetry must be off")

# The only credential allowed in the file is the documented development default, and only as an overridable default.
text = (root / "docker-compose.yml").read_text()
keys = re.findall(r"PresharedKey|PRESHARED_KEY", text)
check(len(keys) >= 2, "the preshared key should be wired into both spicedb and the api")
for line in text.splitlines():
    if re.search(r"(?i)(key|secret|password|token)\s*:", line) and not line.lstrip().startswith("#"):
        check("${SPICEDB_PRESHARED_KEY:-zanzibar-dev-only-key}" in line, f"credential-looking value is not the overridable development default: {line.strip()}")

for name in ("api", "authz"):
    env = services[name]["environment"]
    check(env["Poc__SpiceDb__Endpoint"].startswith("http://spicedb:"), f"{name} must reach spicedb by its service name")
    check("issuer:" in env.get("Authentication__MetadataAddress", ""), f"{name} must fetch keys from the issuer's service name")
    check(env["Authentication__Authority"] == services["issuer"]["environment"]["Issuer__Issuer"], f"{name}'s authority must equal the name tokens carry as their issuer")
    check(env.get("ASPNETCORE_ENVIRONMENT") != "Development", f"the {name} image should not run in Development")
check(services["authz"]["environment"]["Authentication__Audience"] != services["api"]["environment"]["Authentication__Audience"], "a person's token for the api must not be valid at the authz service")
check(services["issuer"]["environment"]["ASPNETCORE_ENVIRONMENT"] == "Development", "the stub issuer only runs in Development")

for dockerfile in ["src/Poc.Api/Dockerfile", "src/Poc.DevIssuer/Dockerfile", "src/Poc.AuthzService/Dockerfile"]:
    full = (root / dockerfile).read_text()
    body = "\n".join(line for line in full.splitlines() if not line.lstrip().startswith("#"))  # instructions, not comments
    froms = re.findall(r"^FROM\s+(\S+)", body, flags=re.M)
    check(bool(froms) and all(re.search(r":\d+\.\d+\.\d+[\w.-]*" + DIGEST + r"\Z", f) for f in froms), f"{dockerfile}: every base image needs an exact version and its digest ({froms})")
    check(re.search(r"^USER\s+(app|\d+)", body, flags=re.M) is not None, f"{dockerfile}: the final image must not run as root")
    check(not re.search(r"(?i)(PRESHARED|SECRET|PASSWORD)", body), f"{dockerfile}: no secret may be baked into an image")
    check("ENTRYPOINT" in body, f"{dockerfile}: missing ENTRYPOINT")

dockerignore = (root / ".dockerignore").read_text()
for must in [".env", "node_modules", "bin/", "obj/", ".git/"]:
    check(must in dockerignore, f".dockerignore must exclude {must}")

if errors:
    print("Compose/Dockerfile checks failed:")
    for e in errors:
        print(" -", e)
    sys.exit(1)
print(f"ok: {len(services)} services, localhost-only ports, images fixed by digest, healthchecks, no baked secrets, non-root images")
