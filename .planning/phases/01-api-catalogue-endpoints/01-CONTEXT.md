# Phase 1: API Catalogue Endpoints - Context

**Gathered:** 2026-10-04
**Status:** Ready for planning

<domain>
## Phase Boundary

Backend exposes SearchModpacks, GetModpack, GetVersions, GetManifest endpoints using existing provider infrastructure (NetworkProvider, CurseForgeProvider, ProviderExecutor) with canonical domain types — no provider vocabulary leaks into API contracts.
</domain>

<decisions>
## Implementation Decisions

### API Routes & Contracts
- **D-01:** Routes under `/api/modpacks/` (no `/api/v1/` prefix) — follows existing API convention (`/api/providers`, `/api/auth`, etc.) — **Reversibility:** one-way — changing route prefix after launch breaks launcher clients
- **D-02:** Use existing `SearchModpacksRequest` / `SearchModpacksResponse` directly — no new DTOs — **Reversibility:** reversible — internal decision, no contract impact
- **D-03:** Query parameters match handler: `query`, `minecraftVersions`, `loaders`, `categories`, `sort`, `page`, `pageSize` — **Reversibility:** reversible
- **D-04:** Response envelope: paginated with `items`, `totalHits`, `page`, `pageSize`, `hasMore`, `hasAnySource`, `sources[]` — exactly `SearchModpacksResponse` shape — **Reversibility:** one-way — published API contract

### Authentication
- **D-05:** Catalogue endpoints are public/anonymous — no `[Authorize]` — **Reversibility:** costly — adding auth later requires coordinated launcher update

### Provider Failure Exposure
- **D-06:** Return `sources[]` array in search response with per-provider status (Ok, Empty, RateLimited, Unavailable, Disabled, Degraded), count, totalHits, player-safe message, latency — no internal details, no provider vocabulary — **Reversibility:** one-way — published API contract

### ModpackVersion → LauncherManifest Conversion
- **D-07:** API returns a valid `LauncherManifest` that Launcher.Core can consume directly for `InstallAsync`
- **D-08:** `InstanceId`: deterministic catalogue-scoped ID `cat-{source}-{externalProjectId}-{externalVersionId}` (e.g., `cat-network-my-modpack-v1.0.0`) — valid per `InstanceIdRule` (alphanumeric, hyphen, underscore, ≤64 chars) — **Reversibility:** one-way — published in API response
- **D-09:** `InstanceId` in catalogue manifest is **only a deterministic identity of the catalogue artefact/version**. It is **not** the definitive installed instance identity. During installation, Launcher.Core remains responsible for instance identity/location per its existing abstractions (`InstanceStore`, `InstanceIdRule`, user-chosen names). — **Reversibility:** one-way — architectural boundary between catalogue and instance layers
- **D-10:** `InstanceName`: `"{ModpackName} {VersionName}"`
- **D-11:** `MinecraftVersion`: first entry from `MinecraftVersions[]` (or `PrimaryMinecraftVersion`)
- **D-12:** `Loader`: first from `Loaders[]` mapped to string ("fabric"/"forge"/"neoforge"/"quilt"/"vanilla")
- **D-13:** `JavaMajorVersion`: from version metadata if available, else `null` (launcher resolves at install time via `JavaRuntimeSelector`)
- **D-14:** `Files[]`: each `ModpackFile` → `ManifestFileEntry` (Path, DownloadUrl→Url, Size, Hashes→Sha256/Sha512 preferring authoritative, IsRequired)
- **D-15:** `Dependencies[]`: **excluded from manifest** — resolved at install time by download engine via download plan
- **D-16:** `ContentHash`: computed deterministically via `ManifestService.ComputeContentHash()` (SHA-256 of canonical JSON)
- **D-17:** `SchemaVersion`: 1, `Provenance`: from `ModpackSource`, `IsPinned`: false, `LastVerifiedAt`: null

### API Versioning
- **D-18:** No versioning for v1 — follow existing convention — **Reversibility:** one-way — adding prefix later is breaking

### Rate Limiting & Caching
- **D-19:** Use existing global rate limiter (300 req/min per IP/user) only — no endpoint-specific policies — **Reversibility:** reversible
- **D-20:** No ETag/Cache-Control for v1 — no caching infrastructure yet — **Reversibility:** reversible

### Hard Constraints (Not Negotiated)
- **HC-01:** Do not create duplicate DTOs when existing contracts suffice
- **HC-02:** Do not alter existing `SearchModpacksHandler` behavior
- **HC-03:** Do not expose internal provider details or vocabulary
- **HC-04:** Do not add authentication to catalogue endpoints
- **HC-05:** Do not add cache or endpoint-specific rate limiting without evidence
- **HC-06:** Do not implement Phase 2 (real ILauncherApi + LauncherCore integration) in this phase
- **HC-07:** Do not modify frontend (React or Avalonia)
- **HC-08:** Do not modify Launcher.Core in this phase, except if an unavoidable contract incompatibility is discovered during implementation

### the agent's Discretion
- Exact mapping of `ModpackLoader` enum to string ("fabric"/"forge"/"neoforge"/"quilt"/"vanilla") in manifest
- Exact `ModpackFile.Hashes` → `ManifestFileEntry.Sha256`/`Sha512` selection logic (prefer authoritative, then strongest)
- Controller structure (single controller vs. multiple) — prefer single `ModpacksController`

</decisions>

<canonical_refs>
## Canonical References

**Downstream agents MUST read these before planning or implementing.**

### Phase Requirements & Roadmap
- `.planning/ROADMAP.md` § Phase 1 — Goal, success criteria, plans
- `.planning/REQUIREMENTS.md` § v1 Requirements — CAT-01 through CAT-06
- `.planning/PROJECT.md` — Key Decisions table (LaunchService in Launcher.Core, Real ILauncherApi as HTTP client, Four-phase MVP, No CurseForge API key requirement)

### Existing Application Layer (Reuse, Don't Reimplement)
- `src/Application/Modpacks/Search/SearchModpacksHandler.cs` — Search logic, provider aggregation, deduplication, response shape
- `src/Application/Modpacks/Search/SearchModpacksRequest.cs` — Request/response contracts
- `src/Application/Providers/ProviderExecutor.cs` — Circuit breaker, retry, rate limiting, transient classification
- `src/Application/Providers/IModpackProvider.cs` — Provider contract (search, get project, get versions, get version, resolve deps, create download plan)

### Domain Types (Canonical Model — No Provider Leakage)
- `src/Domain/Modpacks/ModpackProject.cs` — ModpackProject, ModpackVersion, ModpackId
- `src/Domain/Modpacks/ModpackSearchItem.cs` — ModpackSearchItem, ModpackSearchResult, ModpackSortOrder
- `src/Domain/Modpacks/ReleaseType.cs` — ModpackFile, FileHash, ModpackDependency, HashProvenance
- `src/Domain/Modpacks/DownloadItem.cs` — DownloadPlan, DownloadItem, FileVerificationPolicy

### Provider Implementations
- `src/Infrastructure/Providers/Network/NetworkProvider.cs` — Full IModpackProvider implementation
- `src/Infrastructure/Providers/CurseForge/` — CurseForgeProvider (if/when configured)

### Launcher Core Contracts (API Consumer)
- `apps/launcher/RedeNerd.Launcher.Core/Abstractions/Api/ILauncherApi.cs` — GetManifestAsync, SearchModpacksAsync, GetModpackAsync, GetVersionsAsync
- `apps/launcher/RedeNerd.Launcher.Core/Abstractions/Api/CataloguePage.cs` — ModpackSummary, ModpackDetail, ModpackVersionSummary
- `apps/launcher/RedeNerd.Launcher.Core/Domain/Manifest/LauncherManifest.cs` — Instance manifest schema (SchemaVersion, InstanceId, InstanceName, MinecraftVersion, Loader, LoaderVersion, JavaMajorVersion, Files[], ContentHash, Provenance, IsPinned)
- `apps/launcher/RedeNerd.Launcher.Core/Domain/Manifest/ManifestFileEntry.cs` — Manifest file entry (Path, Url, Size, Sha256, Sha512, IsRequired)
- `apps/launcher/RedeNerd.Launcher.Core/Application/Manifests/ManifestService.cs` — Canonical serialization, ContentHash computation, validation rules
- `apps/launcher/RedeNerd.Launcher.Core/Domain/Instances/InstanceIdRule.cs` — InstanceId validation rules (alphanumeric, hyphen, underscore, ≤64 chars)

### API Layer Conventions
- `src/Api/Program.cs` — Middleware pipeline, JSON options (camelCase, enum as string), rate limiting, auth setup
- `src/Api/Infrastructure/RateLimitingPolicies.cs` — Global (300/min) and Auth (20/min) policies
- `src/Api/Infrastructure/AuthenticationSetup.cs` — Policies: Authenticated, Player, Staff, permission-based
- `src/Domain/Identity/RoleName.cs` — Permissions.ModpacksRead, permissions per role

### Architecture Constraints
- `.planning/codebase/ARCHITECTURE.md` — Canonical model isolation, abstraction-first DI, options pattern, event-driven progress, facade pattern, platform abstraction
- `.planning/codebase/CONVENTIONS.md` — Naming, error handling (Result types, structured failures, circuit breaker, retry with jitter), logging (Serilog + redaction)
- `.planning/codebase/STACK.md` — .NET 10, C# 13, ASP.NET Core 10, EF Core 10

</canonical_refs>

<code_context>
## Existing Code Insights

### Reusable Assets
- `SearchModpacksHandler`: Already handles multi-provider search, deduplication by `ModpackId.CacheKey`, pagination, provider failure isolation — **use directly in controller**
- `NetworkProvider`: Full `IModpackProvider` implementation (search, get project, get versions, get version, resolve deps, create download plan) — **already registered via `AddModpackProviders`**
- `ProviderExecutor`: Handles circuit breaker, retry with jitter, rate limiting per provider — **no additional API-level logic needed**
- `ModpackSearchResult`/`SearchModpacksResponse`: Exact response shape required by CAT-01, CAT-05, CAT-06 — **return directly**
- `ManifestService`: Canonical JSON serialization, deterministic ContentHash (SHA-256), validation — **use for ModpackVersion→LauncherManifest conversion**
- `InstanceIdRule`: Validates catalogue-scoped InstanceId format — **use for generated `cat-...` IDs**

### Established Patterns
- **Canonical model isolation**: Provider vocabulary never leaks into Domain/API — map in Infrastructure adapters only
- **Abstraction-first DI**: Controllers depend on Application interfaces (`IProviderExecutor`, `SearchModpacksHandler`) — not Infrastructure
- **Options pattern with ValidateOnStart**: All config via `IOptions<T>` — no `Configuration.GetValue` in business logic
- **RFC 9457 ProblemDetails**: All errors return structured problem details with `correlationId` extension
- **camelCase JSON + enum as string**: Configured globally in `Program.cs:111-116`
- **Global rate limiting**: Applied at middleware level — per-endpoint policies only when justified

### Integration Points
- `SearchModpacksHandler` injected into controller → calls `ProviderExecutor` → iterates `IModpackProvider` registry
- `NetworkProvider` (and CurseForge) registered via `AddModpackProviders` in `Program.cs:76`
- Response serialized via configured `JsonSerializerOptions` (camelCase, enum strings)
- Launcher.Core will call `GET /api/modpacks/{id}/versions/{versionId}/manifest` expecting `LauncherManifest` JSON

</code_context>

<specifics>
## Specific Ideas

- Catalogue manifest `InstanceId` uses `cat-` prefix to clearly distinguish from user-created instance IDs
- Provider failure messages in `sources[]` use existing `ToPlayerMessage` logic from `SearchModpacksHandler` — plain Portuguese, no stack traces
- Manifest conversion reuses `ManifestService.ComputeContentHash()` for determinism — same bytes = same hash
- `JavaMajorVersion` left null when not declared — launcher's `JavaRuntimeSelector` resolves at install time (Phase 3)

</specifics>

<deferred>
## Deferred Ideas

- API versioning (`/api/v1/`) — add only when v2 introduces breaking changes
- Response caching (ETag, Cache-Control) — add when caching infrastructure exists
- Authentication on catalogue endpoints — add only if business requirement emerges (Player policy exists)
- Endpoint-specific rate limiting — add only with evidence of abuse
- News/Servers/Community endpoints (CAT-07, CAT-08, CAT-09) — Phase 2+ per ROADMAP
- Real `ILauncherApi` HTTP client implementation — Phase 2
- LauncherCore integration (FetchManifestAsync wiring) — Phase 2
- LaunchService + ProcessManager — Phase 3
- Desktop UI integration + E2E test — Phase 4

### Reviewed Todos (not folded)
None — discussion stayed within phase scope
</deferred>

---

*Phase: 1-API Catalogue Endpoints*
*Context gathered: 2026-10-04*