# Phase 2: Real ILauncherApi + LauncherCore Integration - Context

**Gathered:** 2026-10-05
**Status:** Ready for planning

<domain>
## Phase Boundary

Launcher.Core fetches catalogue and manifests from backend via real HTTP implementation (HttpLauncherApi), with LauncherCore.Options.Api wired to real implementation instead of NullLauncherApi.
</domain>

<decisions>
## Implementation Decisions

### HTTP Client Design & Placement
- **D-01:** HttpLauncherApi is a typed client (constructor-injected HttpClient) living in Launcher.Core's binding layer (Api/ or Infrastructure/Api/ — reflects ARCHITECTURE §7: the only place route/JSON knowledge exists) — **Reversibility:** reversible — internal decision, no contract impact
- **D-02:** BaseAddress + JSON options (camelCase, enums-as-strings, matching backend Program.cs) configured at registration in Desktop Program.cs — **Reversibility:** reversible
- **D-03:** Microsoft.Extensions.Http added to Desktop for AddHttpClient — replaces the hand-new'd pattern for the API client only; the download HttpClient is untouched — **Reversibility:** reversible

### Backend URL Configuration
- **D-04:** First config story for Desktop: appsettings.json carrying Api:BaseUrl (default http://localhost:5000), overridable by REDENERD_API_URL env var — **Reversibility:** costly — shipped config file becomes user-visible surface
- **D-05:** No full Options-pattern ceremony in Desktop — read once at startup into the typed client registration — **Reversibility:** reversible

### Unimplemented Endpoints (v2: GetNews / GetServers / GetCommunityLinks)
- **D-06:** HttpLauncherApi returns empty lists for all three — identical semantics to NullLauncherApi. No exceptions, no nulls — **Reversibility:** reversible — v2 phase replaces the no-op path

### Resilience & Error Mapping
- **D-07:** 404 → null for GetModpackAsync / GetVersionsAsync (nullable contract) and stays contract-shaped for GetManifestAsync per ILauncherApi semantics; all other non-2xx and timeouts → typed LauncherApiException-style exception carrying ProblemDetails title/status/correlationId — **Reversibility:** reversible
- **D-08:** HttpClient.Timeout ≈ 30s + exactly one retry with jitter on transient failures (5xx / timeout / 429), hand-rolled (~20 lines) — no Polly. Provider-side flakiness is already covered by backend ProviderExecutor — **Reversibility:** reversible
- **D-09:** Out of scope for retries: the download path (HttpDownloadManager) — untouched this phase

### Hard Constraints
- **HC-01:** Do not change the ILauncherApi interface signature
- **HC-02:** Do not touch backend API (Phase 1 sealed; catalogue endpoints anonymous)
- **HC-03:** LauncherManifest arrives ready for InstanceInstaller.InstallAsync — reuse Phase 1's ManifestConversion, no re-derivation client-side
- **HC-04:** No retry/timeout/caching added beyond D-08 without evidence
- **HC-05:** Do not implement Phase 3 (LaunchService/ProcessManager) or Phase 4 (UI flows) here; UI integration is only Program.cs DI wiring

### the agent's Discretion
- Exact JSON property mapping for GetManifestAsync response (backend already returns LauncherManifest shape)
- HttpLauncherApi file placement (Api/ vs Infrastructure/Api/) — both satisfy abstraction boundary
- Exact retry jitter formula (exponential backoff with Random jitter, bounded)

</decisions>

<canonical_refs>
## Canonical References

**Downstream agents MUST read these before planning or implementing.**

### Phase Requirements & Roadmap
- `.planning/ROADMAP.md` § Phase 2 — Goal, success criteria, plans
- `.planning/REQUIREMENTS.md` § v1 Requirements — CORE-01 through CORE-04
- `.planning/PROJECT.md` — Key Decisions table (LaunchService in Launcher.Core, Real ILauncherApi as HTTP client, Four-phase MVP, No CurseForge API key requirement)

### Existing Application Layer (Reuse, Don't Reimplement)
- `src/Api/Controllers/ModpacksController.cs` — Catalogue endpoints implemented in Phase 1
- `src/Application/Modpacks/Search/SearchModpacksHandler.cs` — Search logic, provider aggregation
- `src/Application/Providers/ProviderExecutor.cs` — Circuit breaker, retry, rate limiting per provider

### Domain Types (Canonical Model — No Provider Leakage)
- `src/Domain/Modpacks/ModpackProject.cs` — ModpackProject, ModpackVersion, ModpackId
- `src/Domain/Modpacks/ModpackFile.cs` — ModpackFile, FileHash, HashProvenance

### Launcher Core Contracts (API Consumer)
- `apps/launcher/RedeNerd.Launcher.Core/Abstractions/Api/ILauncherApi.cs` — GetManifestAsync, SearchModpacksAsync, GetModpackAsync, GetVersionsAsync, GetNewsAsync, GetServersAsync, GetCommunityLinksAsync
- `apps/launcher/RedeNerd.Launcher.Core/Abstractions/Api/CataloguePage.cs` — ModpackSummary, ModpackDetail, ModpackVersionSummary
- `apps/launcher/RedeNerd.Launcher.Core/Domain/Manifest/LauncherManifest.cs` — Instance manifest schema
- `apps/launcher/RedeNerd.Launcher.Core/Domain/Manifest/ManifestFileEntry.cs` — Manifest file entry
- `apps/launcher/RedeNerd.Launcher.Core/Application/Manifests/ManifestService.cs` — Canonical serialization, ContentHash computation
- `apps/launcher/RedeNerd.Launcher.Core/Api/LauncherCore.cs` — FetchManifestAsync, InstallAsync, ListInstancesAsync
- `apps/launcher/RedeNerd.Launcher.Core/Api/LauncherCoreOptions.cs` — Api property (nullable ILauncherApi)

### Launcher Core Existing Infrastructure
- `apps/launcher/RedeNerd.Launcher.Desktop/Program.cs` — DI container, NullLauncherApi registration
- `apps/launcher/RedeNerd.Launcher.Desktop/Platform/Linux/NullLauncherApi.cs` — Current empty implementation returning empty lists
- `apps/launcher/RedeNerd.Launcher.Core/Infrastructure/Downloads/HttpDownloadManager.cs` — Separate HttpClient for downloads (untouched this phase)

### Architecture Constraints
- `.planning/codebase/ARCHITECTURE.md` §7 — HTTP adapter is the only place route/JSON knowledge exists
- `.planning/codebase/CONVENTIONS.md` — Naming, error handling (Result types, structured failures, circuit breaker), logging
- `.planning/codebase/STACK.md` — .NET 10, C# 13, ASP.NET Core 10

### Phase 1 Locked Contracts (from 01-CONTEXT.md)
- D-01..D-05: Routes, contracts, auth, provider failure exposure
- D-07..D-17: LauncherManifest shape, InstanceId format, mapping rules
- D-18..D-20: Versioning, rate limiting, caching
- HC-01..HC-08: Hard constraints from Phase 1

</canonical_refs>

<code_context>
## Existing Code Insights

### Reusable Assets
- `LauncherCore.FetchManifestAsync`: Already calls Api.GetManifestAsync — needs Api non-null
- `NullLauncherApi`: Returns empty lists for GetNews/GetServers/GetCommunityLinks — HttpLauncherApi matches this
- `ManifestService`: Canonical JSON serialization, deterministic ContentHash (SHA-256), validation — backend already uses for manifest endpoint
- `LauncherCoreOptions.Api`: Nullable ILauncherApi property, set via DI in Desktop Program.cs

### Established Patterns
- **Canonical model isolation**: Provider vocabulary never leaks into Domain/API — map in Infrastructure adapters only
- **Abstraction-first DI**: Controllers depend on Application interfaces — not Infrastructure
- **Options pattern with ValidateOnStart**: All config via IOptions<T> — no Configuration.GetValue in business logic
- **RFC 9457 ProblemDetails**: All errors return structured problem details with correlationId extension
- **camelCase JSON + enum as string**: Configured globally in backend Program.cs:111-116
- **Global rate limiting**: Applied at middleware level — per-endpoint policies only when justified

### Integration Points
- `LauncherCoreOptions.Api` injected via Desktop Program.cs DI
- `HttpLauncherApi` constructor receives HttpClient + base URL from appsettings/env
- Backend routes: GET /api/modpacks/search, /{id}, /{id}/versions, /{id}/versions/{versionId}/manifest
- Response serialized via configured JsonSerializerOptions (camelCase, enum strings)

</code_context>

<specifics>
## Specific Ideas

- appsettings.json is the first config file for Desktop — keep it minimal: only Api:BaseUrl
- HttpLauncherApi should live next to ILauncherApi in Abstractions/Api/ or in Core/Infrastructure/Api/ to signal "binding layer"
- Reuse Phase 1's ModpackVersion→LauncherManifest conversion logic — backend already produces correct shape; no client-side conversion needed
- Retry logic only for catalogue calls; download path has its own HttpDownloadManager with separate concerns

</specifics>

<deferred>
## Deferred Ideas

- Polly-based resilience — add if operations team reports flakiness
- Response caching (ETag) — needs caching infra
- News/Servers/Community real implementations — v2 (CAT-07..09)
- Auth header injection on catalogue — only if Player policy is ever required
- Full Options-pattern ceremony in Desktop — not needed for single config value

### Reviewed Todos (not folded)
None — discussion stayed within phase scope
</deferred>

---

*Phase: 02-Real ILauncherApi + LauncherCore Integration*
*Context gathered: 2026-10-05*