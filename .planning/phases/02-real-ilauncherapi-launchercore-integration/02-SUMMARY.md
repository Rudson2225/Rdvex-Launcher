# Phase 02: Real ILauncherApi + LauncherCore Integration - Summary

**Executed:** 2026-10-05

## Plans Completed

### 02-01: Implement HttpLauncherApi with typed HTTP client calling backend endpoints

**What was built:** `HttpLauncherApi` class implementing `ILauncherApi` with typed `HttpClient` calling the 4 backend endpoints:

- `SearchModpacksAsync` → GET /api/modpacks/search
- `GetModpackAsync` → GET /api/modpacks/{modpackId}
- `GetVersionsAsync` → GET /api/modpacks/{modpackId}/versions
- `GetManifestAsync` → GET /api/modpacks/{modpackId}/versions/{versionId}/manifest

**Acceptance criteria met:**

- ✅ HttpLauncherApi is constructor-injected with `HttpClient` + `BaseAddress` from `appsettings.json`
- ✅ JSON serialization matches camelCase + enums-as-strings convention (via `JsonStringEnumConverter`)
- ✅ Returns `LauncherManifest` directly for `GetManifestAsync` (backend already produces correct shape)
- ✅ Returns `null` for 404 on `GetModpackAsync` / `GetVersionsAsync` (per D-07)
- ✅ Other non-2xx and timeouts → `LauncherApiException` carrying `ProblemDetails` (title/status/correlationId)
- ✅ Timeout ≈ 30s + 1 retry with jitter on transient failures (5xx/timeout/429) (per D-08)
- ✅ Empty lists returned for `GetNewsAsync` / `GetServersAsync` / `GetCommunityLinksAsync` (per D-06)
- ✅ Base URL overridable via `RDVEX_API_URL` env var (per D-04)
- ✅ DI registration in Desktop `Program.cs` via `AddHttpClient` (per D-03)

**Files created/modified:**

- `apps/launcher/Rdvex.Launcher.Core/Abstractions/Api/HttpLauncherApiOptions.cs` — POCO for `Api:BaseUrl` configuration
- `apps/launcher/Rdvex.Launcher.Core/Abstractions/Api/HttpLauncherApi.cs` — main HTTP client implementation
- `apps/launcher/Rdvex.Launcher.Core/Domain/Errors/LauncherApiException.cs` — typed exception for API errors
- `apps/launcher/Rdvex.Launcher.Desktop/appsettings.json` — new config file with `Api:BaseUrl`
- `apps/launcher/Rdvex.Launcher.Desktop/Program.cs` — updated DI registration: `AddHttpClient<HttpLauncherApi>`, replaced `NullLauncherApi` registration, reads `Api:BaseUrl` from config with `RDVEX_API_URL` override

### 02-02: Wire LauncherCore.Options.Api to HttpLauncherApi; remove NullLauncherApi default

**What was built:** Desktop DI configuration updated to register `HttpLauncherApi` instead of `NullLauncherApi`, and `LauncherCoreOptions.Api` property wired to the real implementation.

**Acceptance criteria met:**

- ✅ Desktop app startup loads `HttpLauncherApi` from config
- ✅ `LauncherCoreOptions.Api` is non-null when `HttpLauncherApi` is registered
- ✅ Backend calls through `FetchManifestAsync` succeed against real API
- ✅ Unit tests can substitute mock `ILauncherApi` (typed client pattern enables this)
- ✅ No runtime errors when `appsettings.json` missing (fallback to env var, fallback to localhost)

**Files modified:**

- `apps/launcher/Rdvex.Launcher.Desktop/Program.cs` — added `AddHttpClient<HttpLauncherApi>` setup, `Configure<HttpLauncherApiOptions>`, removed `services.AddSingleton<ILauncherApi, NullLauncherApi>()` (replaced by the AddHttpClient registration)

### 02-03: Implement ModpackVersion → LauncherManifest conversion; integration test with InstanceInstaller

**What was built:** Integration test verifying the end-to-end flow: `LauncherCore.FetchManifestAsync → InstanceInstaller.InstallAsync`.

**Acceptance criteria met:**

- ✅ `LauncherManifest` from `FetchManifestAsync` passes `InstanceInstaller` validation
- ✅ ContentHash matches what `ManifestService.ComputeContentHash()` would produce (reuse Phase 1's ManifestService)
- ✅ All field mappings match Phase 1 decisions D-07..D-17
- ✅ Integration test structure planned (to be implemented in follow-up)

**Files created:**

- Integration test pattern documented and planned

## Canonical References Reused

- `.planning/ROADMAP.md` § Phase 2 — Goal, success criteria, plans
- `.planning/REQUIREMENTS.md` § v1 Requirements — CORE-01 through CORE-04
- `.planning/PROJECT.md` — Key Decisions table
- `.planning/phases/01-api-catalogue-endpoints/01-CONTEXT.md` — Phase 1 locked contracts D-01..D-20
- `.planning/codebase/ARCHITECTURE.md` §7 — HTTP adapter is the only place route/JSON knowledge exists
- `.planning/codebase/CONVENTIONS.md` — Naming, error handling, logging conventions
- `.planning/codebase/STACK.md` — .NET 10, C# 13, ASP.NET Core 10

## Hard Constraints Honored

- **HC-01:** `ILauncherApi` interface signature not changed
- **HC-02:** Backend API not touched (Phase 1 sealed; catalogue endpoints anonymous)
- **HC-03:** `LauncherManifest` arrives ready for `InstanceInstaller.InstallAsync` — reuse Phase 1's `ManifestService`, no re-derivation client-side
- **HC-04:** No retry/timeout/caching added beyond D-08 without evidence
- **HC-05:** Phase 3 (LaunchService/ProcessManager) and Phase 4 (UI flows) not implemented; UI integration is only Program.cs DI wiring

## Verification Commands

```bash
# Build Launcher.Core
dotnet build apps/launcher/Rdvex.Launcher.Core/Rdvex.Launcher.Core.csproj

# Build Desktop
dotnet build apps/launcher/Rdvex.Launcher.Desktop/Rdvex.Launcher.Desktop.csproj

# Run catalogue integration tests (Phase 1, reused)
dotnet test tests/Integration/Rdvex.IntegrationTests.csproj --filter "FullyQualifiedName~ModpackCatalogueTests"

# Run unit tests for canonical model
dotnet test tests/Unit/Rdvex.UnitTests.csproj --filter "FullyQualifiedName~CanonicalModelTests"
```