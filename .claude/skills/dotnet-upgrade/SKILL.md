---
name: dotnet-upgrade
description: Assess or carry out a move of the Zanzibar PoC to a new .NET major version (SDK, target framework, Microsoft packages, OpenAPI, Dockerfiles, docs). Use when asked about the impact of a new .NET version, to install or pin an SDK, or to do the upgrade.
---

# .NET major-version upgrade

Written from the .NET 9 to 10 upgrade (commit `0ed7165`, 2026-11-20) and the .NET 11 assessment the same day. Follow
`CLAUDE.md` for the gate and the commit; this skill covers only what is specific to an upgrade.

## 1. Assess before touching anything

- **Support first.** Check the dates on the
  [releases and support page](https://learn.microsoft.com/dotnet/core/releases-and-support). Even releases are LTS
  and odd releases are STS (24 months). If the new release ends support no later than the current one, say so up
  front: the upgrade buys features, not support time.
- Read the breaking-changes pages through the Microsoft Learn MCP: `/dotnet/core/compatibility/<N>`, ASP.NET Core's
  `/aspnet/core/breaking-changes/<N>/overview` and EF Core's `/ef/core/what-is-new/ef-core-<N>.0/breaking-changes`.
  For each entry, grep the code before calling it harmless, and cite the `file:line` that shows it.
- These parts of the stack have broken or nearly broken before:
  - analyzers under `TreatWarningsAsErrors` and `AnalysisLevel latest-recommended`;
  - the OpenAPI object model (Microsoft.OpenApi major versions) and the committed `web/openapi.json`;
  - JSON number handling;
  - `BackgroundService` behaviour;
  - the generated `Program` class;
  - OpenTelemetry instrumentation.
- Package versions and dependency ranges come from NuGet (`v3-flatcontainer`; see `CLAUDE.md`, "Claims"). Never
  recall them. Check that `Authzed.Net` still targets a framework the new TFM can consume (1.6.0 targets `net8.0`).
- Check advisories for the pinned versions as well as the target ones, in the NuGet vulnerability feed **and** each
  project's changelog. On 2026-11-30 the feed search did not show GHSA-6xq4-gr25-qg2x (`DECISIONS.md`, "OpenTelemetry 1.20").
- Report what was read but not built. A docs-only assessment proves nothing about the analyzers or the OpenAPI output.

## 2. Install and pin the SDK

- `sudo` needs a password here, so ask Andrew to run `! sudo apt-get install -y dotnet-sdk-<N>.0`.
- With no `global.json`, the new SDK builds the old target at once, with its own analyzers (SDK 10 broke net9 with
  12 CA1873 errors). To keep the current target until the upgrade, pin the current band:
  `{"sdk": {"version": "<old>.0.<band>", "rollForward": "latestFeature"}}`. Delete the pin in the upgrade commit.

## 3. Upgrade checklist

1. `Directory.Build.props`: `<TargetFramework>`.
2. Microsoft package references (EF Core Sqlite, JwtBearer, AspNetCore.OpenApi, Mvc.Testing, any
   `Microsoft.Extensions.*`) moved to the new GA version. Drop references that the shared framework now provides (NU1510).
3. Analyzer errors fixed at the cause (`CLAUDE.md` lists the recurring ones).
4. OpenAPI: rebuild the transformer in `src/Poc.Api/Program.cs` against the new Microsoft.OpenApi. Keep
   `OpenApiVersion = OpenApi3_0` unless Andrew decides otherwise. Regenerate `web/openapi.json` and `schema.ts`
   (see `CLAUDE.md`, "Commands"), then review the document diff: the meaning must not change.
5. Dockerfiles: the `sdk:<N>.0` and `aspnet:<N>.0` tags. These can't be tested here (D2, D3, D7), so say so.
6. Stale references: `git grep -n -E "net<old>|\.NET <old>|<old>\.0\." -- '*.md' .claude scripts`. Fix them **before**
   the final `verify.sh`. In the .NET 10 upgrade they were missed and needed a second commit.
7. `DECISIONS.md`: a section for the upgrade, listing each behaviour change accepted and what was not verified.
8. The full `CLAUDE.md` closing checklist (repeat runs, a run under load, a clean clone). Run the clean clone in the
   background, and don't start the app until it finishes (see the run-app skill).

## 4. .NET 11 findings (assessed 2026-11-20, rechecked 2026-11-30; not built)

Versions and line numbers are as of 2026-11-30. Check them again before using them.

- Support: .NET 11 (STS, released) and 10 (LTS) are both supported until November 2028
  ([releases page](https://learn.microsoft.com/dotnet/core/releases-and-support)), so there's no support gain. The
  recommendation is to stay on 10. The next LTS is .NET 12.
- SDK: `dotnet-sdk-11.0` (11.0.100) is available from the `dotnet/backports` PPA already configured here. It was not
  installed. Pin the 10.0.1xx band first (section 2).
- Changes needed:
  - `Directory.Build.props`: `net11.0`.
  - EF Core Sqlite, JwtBearer, AspNetCore.OpenApi and Mvc.Testing to 11.0.0. JwtBearer needs
    `IdentityModel.Protocols.OpenIdConnect` 8.19.2 or later; the pinned 8.23.0 satisfies that.
  - `Poc.Infrastructure.csproj:6-8`: drop the DependencyInjection/Hosting/Logging `.Abstractions` references, which
    are now in the
    [shared framework](https://learn.microsoft.com/dotnet/core/compatibility/extensions/11/extensions-in-shared-framework)
    (NU1510, expected to fail under `TreatWarningsAsErrors`; not tested).
  - `Program.cs:170`: `Dictionary<string, OpenApiMediaType>` should become a dictionary of `IOpenApiMediaType`
    (AspNetCore.OpenApi 11.0.0 needs Microsoft.OpenApi `[3.11.0, 4.0.0)`; the edit itself is not re-sourced or tested).
  - Dockerfile tags: `src/Poc.Api/Dockerfile:17,24` and `src/Poc.DevIssuer/Dockerfile:5,11` (untestable, D3 and D7).
- Recommended: OpenTelemetry 1.20.x to 1.21.0. For the ASP.NET Core instrumentation, 1.21.0 is the first stable version
  with a `net11.0` target
  ([changelog](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/blob/main/src/OpenTelemetry.Instrumentation.AspNetCore/CHANGELOG.md)).
  It needs core 1.21.0. Don't take it while on .NET 10: `OpenTelemetry.Api` 1.21.0 requires
  `System.Diagnostics.DiagnosticSource` 11.0.0 even for `net10.0`
  ([nuspec](https://api.nuget.org/v3-flatcontainer/opentelemetry.api/1.21.0/opentelemetry.api.nuspec)). Its 1.21.0-rc.1
  also moved provider start-up earlier in host start (`OpenTelemetry.Extensions.Hosting` changelog).
- Optional, separate change: Authzed.Net 1.7.2 no longer depends on `Grpc.Core`. 1.6.0 targets `net8.0` and can stay.
- Risks that only a build and repeated suite runs can settle:
  - Runtime-async: ASP.NET Core's shared-framework libraries use it, and the
    [release notes](https://learn.microsoft.com/aspnet/core/release-notes/aspnetcore-11) ask people to report
    `ExecutionContext`/`AsyncLocal` flow problems. Trace ids depend on that flow (`Program.cs:101`,
    `SpiceDbAuthorizer.cs:230`). Whether our own code gets runtime-async by default was not established.
  - SQLitePCLRaw (transitive through EF Core Sqlite) goes from 2.1.13 to 3.0.5 according to the nuspecs. The EF Core 11
    [breaking-changes page](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes) mentions
    2.1.12. No direct use was found in `src/` or `tests/`.
  - A failed `BackgroundService` now makes
    [host run and stop throw](https://learn.microsoft.com/dotnet/core/compatibility/extensions/11/ihost-runasync-stopasync-throw-backgroundservice-failure).
    All four services catch errors from their work. Shutdown during the retry delay in
    `StartupHostedService.cs:27` lets a cancellation escape; that the host ignores it is from memory, so test it.
- Checked, no effect found: the OpenAPI 3.2 default (`Program.cs:115` sets 3.0), the server URL trailing slash (no
  `servers` in `web/openapi.json`), repeated response types per status (none seen in the `.Produces` lines), and empty
  strings in chained configuration (no `AddConfiguration` calls).
- From the 2026-11-20 assessment, not rechecked: VSTest dropping Newtonsoft.Json and the x86-64-v2 baseline (this CPU
  has AVX2) don't affect us.
- Advisories: on 2026-11-30 the NuGet vulnerability feed listed none against Microsoft.OpenApi 3.11.0, OpenTelemetry
  1.21.0 or SQLitePCLRaw 3.0.5. Other transitive dependencies were not all checked.
