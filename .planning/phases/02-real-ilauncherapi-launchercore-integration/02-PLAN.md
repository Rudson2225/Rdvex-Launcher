# Phase 02: Real ILauncherApi + LauncherCore Integration - Plan

**Phase:** 02-real-ilauncherapi-launchercore-integration  
**Goal:** Launcher.Core can fetch catalogue and manifests from backend via real HTTP implementation (HttpLauncherApi), with LauncherCore.Options.Api wired to real implementation instead of NullLauncherApi  
**Depends on:** Phase 1 (API Catalogue Endpoints - complete, 3/3 plans executed)  
**Requirements:** CORE-01, CORE-02, CORE-03, CORE-04  
**Status:** Ready for implementation

## Plans

### 02-01: Implement HttpLauncherApi with typed HTTP client calling backend endpoints

**Task:** Create `HttpLauncherApi` class implementing `ILauncherApi` with typed HttpClient calling the 4 backend endpoints:
- `SearchModpacksAsync` → GET /api/modpacks/search
- `GetModpackAsync` → GET /api/modpacks/{modpackId}
- `GetVersionsAsync` → GET /api/modpacks/{modpackId}/versions
- `GetManifestAsync` → GET /api/modpacks/{modpackId}/versions/{versionId}/manifest

**Acceptance Criteria:**
- HttpLauncherApi is constructor-injected with HttpClient + BaseAddress from appsettings.json
- JSON serialization matches camelCase + enums-as-strings convention (per Phase 1 D-01..D-05)
- Returns `LauncherManifest` directly for GetManifestAsync (backend already produces correct shape)
- Returns null for 404 on GetModpackAsync / GetVersionsAsync (per D-07)
- Other non-2xx and timeouts → typed LauncherApiException carrying ProblemDetails
- Timeout ≈ 30s + 1 retry with jitter on transient failures (D-08)
- Empty lists returned for GetNewsAsync / GetServersAsync / GetCommunityLinksAsync (D-06)
- Base URL overridable via RDVEX_API_URL env var (D-04)
- DI registration in Desktop Program.cs via AddHttpClient (D-03)

**Reversibility:** reversible — internal implementation detail, no contract impact

---

### 02-02: Wire LauncherCore.Options.Api to HttpLauncherApi; remove NullLauncherApi default

**Task:** Update Desktop DI configuration to register `HttpLauncherApi` instead of `NullLauncherApi`, and wire `LauncherCoreOptions.Api` property.

**Task:** Update `apps/launcher/Rdvex.Launcher.Desktop/Program.cs`:
- Add `Microsoft.Extensions.Http` package for `AddHttpClient`
- Register `HttpLauncherApi` as `ILauncherApi` singleton in the service container
- Read `Api:BaseUrl` from `appsettings.json` (default `http://localhost:5000`)
- Override via `RDVEX_API_URL` environment variable (D-04)
- Remove `services.AddSingleton<ILauncherApi, NullLauncherApi>()` line (D-05)

**Acceptance Criteria:**
- Desktop app startup loads `HttpLauncherApi` from config
- `LauncherCoreOptions.Api` is non-null when `HttpLauncherApi` is registered
- Backend calls through `FetchManifestAsync` succeed against real API
- Unit tests can substitute mock `ILauncherApi` (typed client pattern enables this)
- No runtime errors when appsettings.json missing (fallback to env var, fallback to localhost)

**Reversibility:** reversible — swapping back to `NullLauncherApi` restores prior behavior

---

### 02-03: Implement ModpackVersion → LauncherManifest conversion; integration test with InstanceInstaller

**Task:** Ensure `FetchManifestAsync` returns `LauncherManifest` compatible with `InstanceInstaller.InstallAsync`. Reuse Phase 1's `ManifestService` for canonical JSON serialization and ContentHash computation. Create integration test verifying the end-to-end flow: `LauncherCore.FetchManifestAsync → InstanceInstaller.InstallAsync`.

**Task:** Verify that the backend manifest endpoint (already implemented in Phase 1) returns `LauncherManifest` with correct shape:
- `InstanceId`: deterministic catalogue-scoped ID `cat-{source}-{externalProjectId}-{externalVersionId}` (D-08)
- `InstanceName`: `"{ModpackName} {VersionName}"` (D-10)
- `MinecraftVersion`: first entry from `MinecraftVersions[]` (D-12)
- `Loader`: first from `Loaders[]` mapped to string ("fabric"/"forge"/"neoforge"/"quilt"/"vanilla") (D-13)
- `JavaMajorVersion`: from version metadata if available, else `null` (D-13; launcher resolves at install time via JavaRuntimeSelector — Phase 3)
- `Files[]`: each `ModpackFile` → `ManifestFileEntry` (Path, DownloadUrl→Url, Size, Hashes→Sha256/Sha512 preferring authoritative, IsRequired) (D-14..D-16)
- `SchemaVersion`: 1, `Provenance`: from `ModpackSource`, `IsPinned`: false, `LastVerifiedAt`: null (D-17)

**Acceptance Criteria:**
- `LauncherManifest` from `FetchManifestAsync` passes `InstanceInstaller` validation
- ContentHash matches what `ManifestService.ComputeContentHash()` would produce
- All field mappings match Phase 1 decisions D-07..D-17
- Integration test: `dotnet test tests/Integration/LauncherCoreIntegrationTests.csproj --filter "FullyQualifiedName~FetchManifest"` passes

**Reversibility:** costly — changing manifest shape requires coordinated launcher and instance layer updates; recorded as `one-way` in threat model

## Canonical References (must-read before planning)

- `.planning/ROADMAP.md` § Phase 2 — Goal, success criteria, plans
- `.planning/REQUIREMENTS.md` § v1 Requirements — CORE-01 through CORE-04
- `.planning/PROJECT.md` — Key Decisions table
- `.planning/phases/01-api-catalogue-endpoints/01-CONTEXT.md` — Phase 1 locked contracts D-01..D-20
- `.planning/codebase/ARCHITECTURE.md` §7 — HTTP adapter is the only place route/JSON knowledge exists
- `.planning/codebase/CONVENTIONS.md` — Naming, error handling, logging conventions
- `.planning/codebase/STACK.md` — .NET 10, C# 13, ASP.NET Core 10
- `02-CONTEXT.md` — This phase's implementation decisions (D-01..D-09)
- `02-PATTERNS.md` — Mapped patterns and code analogs (8 new/modified files, 6 analogs found)
- `02-DISCUSSION-LOG.md` — Full discussion audit trail

## Hard Constraints (Not Negotiated)

- **HC-01:** Do not change the `ILauncherApi` interface signature
- **HC-02:** Do not touch backend API (Phase 1 sealed; catalogue endpoints anonymous)
- **HC-03:** `LauncherManifest` arrives ready for `InstanceInstaller.InstallAsync` — reuse Phase 1's ManifestConversion, no re-derivation client-side
- **HC-04:** No retry/timeout/caching added beyond D-08 without evidence
- **HC-05:** Do not implement Phase 3 (LaunchService/ProcessManager) or Phase 4 (UI flows) here; UI integration is only Program.cs DI wiring

## Deferred Ideas (for future phases)

- Polly-based resilience — add if operations team reports flakiness
- Response caching (ETag) — needs caching infra
- News/Servers/Community real implementations — v2 (CAT-07..09)
- Auth header injection on catalogue — only if Player policy is ever required
- Full Options-pattern ceremony in Desktop — not needed for single config value

## Verification Commands from Prior Phase (Phase 1)

Reuse before re-deriving (from Phase 1's prior_verify_commands):

- `dotnet build src/Api/Rdvex.Api.csproj` — build API project
- `dotnet test tests/Integration/Rdvex.IntegrationTests.csproj --filter "FullyQualifiedName~ModpackCatalogueTests"` — catalogue integration tests
- `dotnet test tests/Integration/Rdvex.IntegrationTests.csproj --filter "FullyQualifiedName~ModpackCatalogueTests.CanonicalModel"` — canonical model isolation
- `dotnet build apps/launcher/Rdvex.Launcher.Core/Rdvex.Launcher.Core.csproj` — build Launcher.Core
- `dotnet test tests/Integration/Rdvex.IntegrationTests.csproj --filter "FullyQualifiedName~ModpackCatalogueTests.MergedResults"` — merged provider results
- `dotnet test tests/Unit/Rdvex.UnitTests.csproj --filter "FullyQualifiedName~CanonicalModelTests"` — unit tests for canonical model
- `dotnet test tests/Integration/Rdvex.IntegrationTests.csproj --filter "FullyQualifiedName~ModpackCatalogueTests.EndToEndFlow"` — end-to-end flow

---

**On /gsd:execute-phase 2:**  
Plans 02-01, 02-02, 02-03 will be executed in order. Verification uses the commands above. Phase 2 seals when all 3 plans pass verification.

**Next phase:** Phase 3 — LauncherCore LaunchService + ProcessManager (per ROADMAP.md)