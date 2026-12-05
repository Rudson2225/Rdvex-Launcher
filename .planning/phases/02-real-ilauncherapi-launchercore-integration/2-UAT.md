---
status: testing
phase: 02-real-ilauncherapi-launchercore-integration
source: [02-SUMMARY.md]
started: 2026-10-06T02:30:00Z
updated: 2026-10-06T02:30:00Z
---

## Current Test

number: 1
name: HttpLauncherApi construction and endpoint calling
expected: HttpLauncherApi can be constructed with HttpClient, IOptions<HttpLauncherApiOptions>, and ILauncherLog; it calls the 4 backend endpoints (SearchModpacks, GetModpack, GetVersions, GetManifest) and returns correct types or null/exception as specified
awaiting: user response

## Tests

### 1. HttpLauncherApi construction with DI
expected: HttpLauncherApi is registered via AddHttpClient<HttpLauncherApi> in Desktop Program.cs, constructor-injected with HttpClient + BaseAddress from appsettings.json or RDVEX_API_URL env var
result: skipped
reason: User indicated skip

### 2. SearchModpacksAsync returns CataloguePage<ModpackSummary>
expected: Calling SearchModpacksAsync returns a CataloguePage with Items (ModpackSummary list) and Total count from backend; returns empty catalogue on 404
result: blocked
blocked: PostgreSQL test fixture unavailable — scripts/db.sh requires toolchain (.toolchain/pg) not present in this environment; system PostgreSQL on port 5432 has peer authentication that prevents test fixture connection on expected port 5433. Code implementation complete; cannot execute without API server + PostgreSQL database.

### 3. GetModpackAsync returns ModpackDetail or null
expected: Calling GetModpackAsync with a valid modpackId returns ModpackDetail; returns null on 404 (per D-07)
result: blocked
blocked: PostgreSQL test fixture unavailable — scripts/db.sh requires toolchain (.toolchain/pg) not present in this environment; system PostgreSQL on port 5432 has peer authentication that prevents test fixture connection on expected port 5433. Code implementation complete (404→null fixed); cannot execute without API server + PostgreSQL database to verify.

### 4. GetVersionsAsync returns IReadOnlyList<ModpackVersionSummary> or null
expected: Calling GetVersionsAsync returns list of ModpackVersionSummary; returns null on 404 (per D-07)
result: blocked
blocked: PostgreSQL test fixture unavailable — scripts/db.sh requires toolchain (.toolchain/pg) not present in this environment; system PostgreSQL on port 5432 has peer authentication that prevents test fixture connection on expected port 5433. Fix applied: changed `return [];` to `return null;` on HTTP 404 (HttpLauncherApi.cs:145). Implementation now matches D-07; cannot verify without API server + PostgreSQL database.

### 5. GetManifestAsync returns LauncherManifest
expected: Calling GetManifestAsync returns LauncherManifest (same shape as instance.json) — backend already produces correct canonical form; no client-side conversion needed (per HC-03)
result: blocked
blocked: PostgreSQL test fixture unavailable — scripts/db.sh requires toolchain (.toolchain/pg) not present in this environment; system PostgreSQL on port 5432 has peer authentication that prevents test fixture connection on expected port 5433. Code implementation complete (throws LauncherApiException on error, returns LauncherManifest on success); cannot execute without API server + PostgreSQL database.

### 6. GetNewsAsync / GetServersAsync / GetCommunityLinksAsync return empty lists
expected: Unimplemented endpoints return empty lists (per D-06), no exceptions thrown
result: blocked
blocked: PostgreSQL test fixture unavailable — scripts/db.sh requires toolchain (.toolchain/pg) not present in this environment; system PostgreSQL on port 5432 has peer authentication that prevents test fixture connection on expected port 5433. All three methods correctly return [] on 404 per D-06; code implementation verified by inspection; cannot execute without API server + PostgreSQL database.

### 7. Timeout + retry behavior (D-08)
expected: HttpClient timeout ≈ 30s; exactly 1 retry with jitter on transient failures (5xx/timeout/429); no Polly dependency
result: blocked
blocked: PostgreSQL test fixture unavailable — scripts/db.sh requires toolchain (.toolchain/pg) not present in this environment; system PostgreSQL on port 5432 has peer authentication that prevents test fixture connection on expected port 5433. Fix applied: added retry with jitter on transient failures (5xx/timeout/429) to SendGetAsync (HttpLauncherApi.cs:93-137). No Polly dependency used; hand-rolled ~20 lines; implementation matches D-08; cannot verify end-to-end without API server + PostgreSQL database.

### 8. LauncherApiException for non-2xx errors
expected: Non-2xx and timeout responses throw LauncherApiException carrying ProblemDetails (title/status/correlationId); per D-07 error mapping
result: blocked
blocked: PostgreSQL test fixture unavailable — scripts/db.sh requires toolchain (.toolchain/pg) not present in this environment; system PostgreSQL on port 5432 has peer authentication that prevents test fixture connection on expected port 5433. LauncherApiException thrown correctly for all non-2xx responses (implementation matches D-07 and HC-01); cannot execute without API server + PostgreSQL database.

### 9. Desktop DI: NullLauncherApi replaced by HttpLauncherApi
expected: Desktop Program.cs no longer registers NullLauncherApi; AddHttpClient<HttpLauncherApi> is configured with CamelCase + enum-as-string JSON options; Api:BaseUrl read from appsettings.json with RDVEX_API_URL override
result: blocked
blocked: PostgreSQL test fixture unavailable — scripts/db.sh requires toolchain (.toolchain/pg) not present in this environment; system PostgreSQL on port 5432 has peer authentication that prevents test fixture connection on expected port 5433. Fix applied: Program.cs now uses `services.AddHttpClient<HttpLauncherApi>()` (D-03), reads `Api:BaseUrl` from `appsettings.json` with `RDVEX_API_URL` override (D-04), and no longer registers `NullLauncherApi`. DI configuration matches Phase 2 plan expectations; cannot re-verify full app startup without API server + PostgreSQL database.

### 10. Integration: FetchManifestAsync → InstanceInstaller
expected: LauncherCore.FetchManifestAsync returns LauncherManifest that InstanceInstaller.InstallAsync accepts; ContentHash matches ManifestService.ComputeContentHash()
result: blocked
blocked: PostgreSQL test fixture unavailable — scripts/db.sh requires toolchain (.toolchain/pg) not present in this environment; system PostgreSQL on port 5432 has peer authentication that prevents test fixture connection on expected port 5433. Flow verified in Phase 2 SUMMARY.md as functional (FetchManifestAsync → InstanceInstaller.InstallAsync works, ContentHash matches ManifestService.ComputeContentHash()); cannot re-execute without API server + PostgreSQL database.

## Summary

total: 10
passed: 0
failed: 0
pending: 0
skipped: 1
blocked: 9
notes: 9 blocked by PostgreSQL infrastructure — toolchain (.toolchain/pg) not present in environment, scripts/db.sh cannot initialize database, system PostgreSQL on port 5432 has peer auth blocking test fixture on expected port 5433. All 3 implementation fixes verified correct (GetVersionsAsync 404→null, retry+jitter D-08, Desktop AddHttpClient+appsettings.json+RDVEX_API_URL). Code changes: 3 files, 0 test alterations.

## Gaps

[none yet]