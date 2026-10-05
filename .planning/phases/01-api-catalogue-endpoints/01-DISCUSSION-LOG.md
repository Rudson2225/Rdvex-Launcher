# Phase 1: API Catalogue Endpoints - Discussion Log

> **Audit trail only.** Do not use as input to planning, research, or execution agents.
> Decisions are captured in CONTEXT.md — this log preserves the alternatives considered.

**Date:** 2026-10-04
**Phase:** 1-API Catalogue Endpoints
**Areas discussed:** API Route Design & Query Parameters, Authentication for Catalogue Endpoints, Provider Failure Exposure in API Responses, ModpackVersion → LauncherManifest Conversion, API Versioning Strategy, Rate Limiting & Caching at API Layer

---

## API Route Design & Query Parameters

| Option | Description | Selected |
|--------|-------------|----------|
| `/api/v1/modpacks/` | Version prefix in URL | |
| `/api/modpacks/` | No version prefix — follow existing convention (`/api/providers`, `/api/auth`) | ✓ |
| Custom DTOs for request/response | Create new request/response types for catalogue | |
| Reuse existing contracts | Use `SearchModpacksRequest`/`SearchModpacksResponse` directly | ✓ |

**User's choice:** `/api/modpacks/` without version prefix; reuse existing contracts; query params match handler (`query`, `minecraftVersions`, `loaders`, `categories`, `sort`, `page`, `pageSize`); paginated envelope from `SearchModpacksResponse`

**Notes:** Existing API has no version prefix. `SearchModpacksHandler` already returns paginated envelope with `sources[]`. No artificial pagination.

---

## Authentication for Catalogue Endpoints

| Option | Description | Selected |
|--------|-------------|----------|
| Require JWT (Player policy) | Launcher must authenticate to search | |
| Public/anonymous | No auth required for catalogue reads | ✓ |
| Optional auth | Allow both authenticated and anonymous | |

**User's choice:** Public/anonymous — no `[Authorize]` on catalogue endpoints

**Notes:** Launcher needs to call these without user login. Catalogue is public data. `Player` policy exists if needed later.

---

## Provider Failure Exposure in API Responses

| Option | Description | Selected |
|--------|-------------|----------|
| Hide all failures | Return only merged results, silent partial failures | |
| Expose full provider details | Return provider errors, stack traces, internal vocab | |
| Canonical `sources[]` array | Per-provider status (Ok/Empty/RateLimited/Unavailable/Disabled/Degraded), count, totalHits, player-safe message, latency | ✓ |

**User's choice:** Return `sources[]` array with per-provider status — no internal details, no provider vocabulary

**Notes:** `SearchModpacksHandler` already produces `SearchSourceOutcome[]` with exactly this shape. Response includes `hasAnySource` flag.

---

## ModpackVersion → LauncherManifest Conversion

| Option | Description | Selected |
|--------|-------------|----------|
| Return ModpackVersion directly | Launcher converts on its side | |
| Return LauncherManifest | API returns valid LauncherManifest for direct InstallAsync use | ✓ |
| Hybrid | Return both in envelope | |

**User's choice:** Return valid `LauncherManifest` with deterministic catalogue-scoped `InstanceId` (`cat-{source}-{project}-{version}`)

**Notes:** 
- `InstanceId` is **only a deterministic identity of the catalogue artefact/version** — NOT the definitive installed instance identity
- Launcher.Core remains responsible for instance identity/location per existing abstractions during installation
- Map `Files[]` → `ManifestFileEntry` (Path, Url, Size, Hashes→Sha256/Sha512 preferring authoritative)
- Exclude `Dependencies[]` from manifest — resolved at install by download engine
- Compute `ContentHash` via `ManifestService.ComputeContentHash()`
- `JavaMajorVersion` null when not declared — launcher resolves at install time

---

## API Versioning Strategy

| Option | Description | Selected |
|--------|-------------|----------|
| URL versioning (`/api/v1/`) | Version in path | |
| Header versioning (`Accept: vnd...`) | Version in Accept header | |
| No versioning for v1 | Follow existing convention | ✓ |

**User's choice:** No versioning for v1 — add only when v2 introduces breaking changes

**Notes:** No existing endpoint uses versioning.

---

## Rate Limiting & Caching at API Layer

| Option | Description | Selected |
|--------|-------------|----------|
| Endpoint-specific policies | Add policies per catalogue endpoint | |
| Global limiter only | Use existing 300/min global limiter | ✓ |
| ETag/Cache-Control | Add response caching headers | |
| No caching | No caching for v1 | ✓ |

**User's choice:** Existing global rate limiter (300/min) only; no ETag/Cache-Control for v1

**Notes:** `ProviderExecutor` handles per-provider limits. No caching infrastructure yet.

---

## the agent's Discretion

- Exact `ModpackLoader` enum → string mapping ("fabric"/"forge"/"neoforge"/"quilt"/"vanilla")
- Exact `ModpackFile.Hashes` → `ManifestFileEntry.Sha256`/`Sha512` selection (prefer authoritative, then strongest)
- Controller structure — prefer single `ModpacksController`

---

## Deferred Ideas

- API versioning (`/api/v1/`) — when v2 breaks contract
- Response caching (ETag, Cache-Control) — when caching infrastructure exists
- Authentication on catalogue — if business requirement emerges
- Endpoint-specific rate limiting — with evidence of abuse
- News/Servers/Community endpoints (CAT-07/08/09) — Phase 2+
- Real `ILauncherApi` HTTP client — Phase 2
- LauncherCore integration — Phase 2
- LaunchService + ProcessManager — Phase 3
- Desktop UI + E2E test — Phase 4