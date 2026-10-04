---
last_mapped_commit: 754ab5481510dfb07535dfee8daf0e1059f5594b
last_mapped_at: 2026-10-04
---
<!-- refreshed: 2026-10-04 -->

# Codebase Concerns

**Analysis Date:** 2026-10-04

## Tech Debt

### InstanceManager — God Class with 9 Responsibilities

**Issue:** `src/Infrastructure/InstanceManagerImpl/InstanceManager.cs` (942 lines) implements `IInstanceManager` and handles install, update, repair, backup, restore, delete, clone, list, get, and status management — all behind a single global `_installLock`.

**Files:** `src/Infrastructure/InstanceManagerImpl/InstanceManager.cs`

**Impact:** Any change to install logic risks breaking update/repair/restore; the lock serializes all operations across all instances, creating contention under load; status tracking (`_instanceStatuses` dictionary) is in-memory only and lost on restart.

**Fix approach:** Split into `InstanceInstaller`, `InstanceUpdater`, `InstanceRepairer`, `InstanceBackupService` (already separate but called via lock), `InstanceLifecycleManager` (delete/clone), `InstanceQueryService` (list/get/status). Each would take a per-instance lock (e.g., `ConcurrentDictionary<string, SemaphoreSlim>`).

### DownloaderOptions — Monolithic HTTP Downloader

**Issue:** `src/Infrastructure/DownloadEngine/DownloaderOptions.cs` (954 lines) combines HTTP client orchestration, retry/backoff logic, digest verification, cache integration, partial file handling, range requests, stall detection, and mirror failover in one class.

**Files:** `src/Infrastructure/DownloadEngine/DownloaderOptions.cs`

**Impact:** Hard to test individual behaviors (retry, verification, cache) in isolation; stall detection and range handling are intertwined with HTTP logic; 200+ line `AttemptAsync` method.

**Fix approach:** Extract `RetryPolicy`, `StallDetector`, `DigestVerifier`, `CacheStrategy`, `RangeRequestHandler` as separate classes; `HttpDownloader` becomes a thin orchestrator.

### ModLoaderCatalogue — Four Loaders in One Class

**Issue:** `src/Application/Modpacks/ModLoaderCatalogue.cs` (509 lines) implements Fabric, Quilt, Forge, and NeoForge metadata fetching with hardcoded URLs and parsing logic for each.

**Files:** `src/Application/Modpacks/ModLoaderCatalogue.cs`

**Impact:** Adding a new loader requires modifying this class; Forge/NeoForge XML parsing is duplicated; HTTP calls and JSON/XML deserialization mixed with domain logic.

**Fix approach:** Introduce `IModLoaderMetadataProvider` with implementations `FabricMetadataProvider`, `QuiltMetadataProvider`, `ForgeMetadataProvider`, `NeoForgeMetadataProvider`; catalogue becomes a registry that delegates.

### AuthService — 739 Lines of Authentication Logic

**Issue:** `src/Infrastructure/Auth/PasswordPolicy.cs` (739 lines) contains registration, login, refresh, logout, password reset, 2FA enrolment/confirmation/disable, recovery codes, lockout escalation, and audit logging.

**Files:** `src/Infrastructure/Auth/PasswordPolicy.cs`

**Impact:** Single class owns the entire auth surface; hard to audit security-critical paths in isolation; `VerifyTwoFactorAsync` mixes TOTP and recovery code logic; `IssueSessionAsync` couples token issuance to DB persistence.

**Fix approach:** Split into `RegistrationService`, `LoginService`, `TokenService`, `TwoFactorService`, `PasswordResetService`, `LockoutService`; keep a thin `AuthService` facade for DI.

### Pervasive `return null` Pattern

**Issue:** 81 occurrences of `return null` across 18 files, used as the primary "not found / error" signal instead of `Option<T>` or `Result<T>`.

**Files:** 
- `src/Application/Modpacks/ModLoaderCatalogue.cs` (12)
- `src/Application/Modpacks/DependencyResolverOptions.cs` (1)
- `src/Infrastructure/DownloadEngine/DownloaderOptions.cs` (2)
- `src/Infrastructure/Providers/PostgresProviderCredentialReader.cs` (1)
- `src/Infrastructure/Providers/ProviderAdminService.cs` (2)
- `src/Infrastructure/Providers/Network/NetworkProvider.cs` (3)
- `src/Infrastructure/Providers/CurseForge/CurseForgeOptions.cs` (6)
- `src/Infrastructure/Loaders/QuiltLoaderProvider.cs` (4)
- `src/Infrastructure/Loaders/FabricLoaderProvider.cs` (4)
- `src/Infrastructure/Security/PasswordHashAlgorithm.cs` (1)
- `src/Infrastructure/Loaders/NeoForgeLoaderProvider.cs` (5)
- `src/Infrastructure/Providers/Http/ProviderHttpException.cs` (4)
- `src/Infrastructure/Security/PhysicalFileSystem.cs` (2)
- `src/Infrastructure/Loaders/ForgeLoaderProvider.cs` (5)
- `src/Infrastructure/Auth/PasswordPolicy.cs` (1)
- `src/Infrastructure/InstanceManagerImpl/InstanceManager.cs` (3)
- `src/Infrastructure/InstanceManagerImpl/BackupService.cs` (4)
- `src/Infrastructure/Java/JavaRuntimeResolver.cs` (20+)

**Impact:** Callers must defensively check for null at every call site; no compile-time guarantee that null is handled; null propagation bugs are latent (e.g., `GetAsync` returns `null` but callers may not check).

**Fix approach:** Adopt `Result<T>` or `Option<T>` (e.g., `OneOf<T, Error>` or `LanguageExt.Option<T>`) for fallible operations; reserve `null` only for "no value" in UI-bound DTOs.

### Duplicate Directory Copy Logic

**Issue:** `CopyDirectoryRecursive` implemented identically in three places:
- `InstanceManager.cs:881-892`
- `BackupService.cs:213-224`
- `ModManager.cs` (not present but `InstallModAsync` copies via download engine)

**Files:** `src/Infrastructure/InstanceManagerImpl/InstanceManager.cs`, `src/Infrastructure/InstanceManagerImpl/BackupService.cs`

**Impact:** Bug fix in one copy doesn't propagate; inconsistent error handling (InstanceManager swallows IOException, BackupService doesn't).

**Fix approach:** Extract to `IFileSystem.CopyDirectoryRecursive` (add to interface) or a shared `DirectoryExtensions.CopyRecursive` in `Infrastructure.Security`.

---

## Known Bugs

### BackupService.FindBackupDirectory — O(n²) Directory Scan

**Symptoms:** `ListBackupsAsync` and `FindBackupDirectory` enumerate every backup directory for every instance, reading every `backup.json` to match by ID.

**Files:** `src/Infrastructure/InstanceManagerImpl/BackupService.cs:239-263`

**Trigger:** `BackupAsync` → `ListBackupsAsync` → `FindBackupDirectory` called per backup ID.

**Workaround:** None. With 100 instances × 10 backups each = 1000 directories scanned per lookup.

**Fix:** Maintain a lightweight index (SQLite, JSON Lines, or DB table) mapping `backupId → instanceId, path`; or store backups in a flat directory named `{backupId}.json` alongside the data directory.

### JavaRuntimeResolver — Silent Failures on Version Parse

**Symptoms:** Multiple `return null` paths when `java -version` output doesn't match expected format (lines 185, 204, 210, 213, 217, 231, 246, 252, 267, 282, 290, 314, 342, 352, 359, 365, 374, 392, 400, 411, 478).

**Files:** `src/Infrastructure/Java/JavaRuntimeResolver.cs`

**Trigger:** Non-standard JVM distributions (e.g., GraalVM, Eclipse Temurin with custom version strings, IBM J9).

**Workaround:** None — resolver returns null and caller treats as "no Java found".

**Fix:** Make parsing more robust with multiple regex patterns; log the raw output on failure for diagnostics; consider `jcmd -V` or `java --version` as fallback.

### InstanceManager.GenerateInstanceId — Hash Collision Risk

**Issue:** `GenerateInstanceId` uses only 8 hex chars of SHA-256 (`hash[..8]`) = 32 bits of entropy.

**Files:** `src/Infrastructure/InstanceManagerImpl/InstanceManager.cs:627-638`

**Impact:** With ~77k instances, collision probability > 50% (birthday paradox). Instance IDs are used as directory names and primary keys.

**Fix:** Use full hash (64 chars) or at least 16 chars (64 bits); or use `Guid.NewGuid()` + slug.

### ModLoaderCatalogue — Empty Array Allocation on Every Call

**Issue:** `RecommendedMavenAsync` returns `Files = [], ClasspathLibraries = []` (lines 228-229) allocating new arrays every call.

**Files:** `src/Application/Modpacks/ModLoaderCatalogue.cs:228-229`

**Impact:** Minor GC pressure; inconsistent with other providers that return populated lists.

**Fix:** Use `Array.Empty<ModpackFile>()` and `Array.Empty<string>()` or static readonly fields.

---

## Security Considerations

### SHA-1 and MD5 Used for Content Verification

**Risk:** `DownloaderOptions.cs:836-844` and `PhysicalFileSystem.cs:198-204` compute SHA-1 and MD5 digests for verification against provider-published hashes (CurseForge uses hash type 1=SHA-1, 2=MD5).

**Files:** `src/Infrastructure/DownloadEngine/DownloaderOptions.cs`, `src/Infrastructure/Security/PhysicalFileSystem.cs`

**Current mitigation:** `#pragma warning disable CA5350, CA5351`; verification prefers SHA-512/256 when available; SHA-1/MD5 only used as fallback to verify existing provider artifacts.

**Recommendations:** 
- Document that SHA-1/MD5 are *only* for compatibility with CurseForge's published hashes, never for new content.
- Add a build-time check (CA rule or custom analyzer) that flags new uses of SHA1/MD5 outside these two files.
- Plan migration: when CurseForge adds SHA-256/512 support, remove weak algorithms.

### Dummy Hash for Timing Attack Prevention

**Risk:** `PasswordPolicy.cs:45-47` uses a constant dummy Argon2id hash for unknown users to prevent timing enumeration.

**Files:** `src/Infrastructure/Auth/PasswordPolicy.cs:42-47`

**Current mitigation:** Constant-time verification against dummy hash; same code path for unknown and known users.

**Recommendations:** 
- Verify Argon2id parameters (memory, iterations, parallelism) match current OWASP recommendations.
- Consider adding a configurable artificial delay to further mask timing differences.

### Path Traversal Protection in Download Engine

**Risk:** `DownloaderOptions.cs:776-789` implements `IsWithin` using `Path.GetRelativePath` to block escapes.

**Files:** `src/Infrastructure/DownloadEngine/DownloaderOptions.cs:776-789`

**Current mitigation:** Checks for rooted relative paths and `..` prefix; tested in integration tests.

**Recommendations:** 
- Add fuzz tests with malicious paths (Unicode, alternate separators, junction points).
- Consider `Path.GetFullPath` + `StartsWith` as defense-in-depth (already in `PathSafety.ResolveWithin`).

### Bootstrap Admin Credentials in Configuration

**Risk:** `DatabaseInitializer.cs:222-224` reads `Bootstrap:AdminUserName` and `Bootstrap:AdminPassword` from configuration to create initial SuperAdmin.

**Files:** `src/Infrastructure/Persistence/DatabaseInitializer.cs:220-262`

**Impact:** If configuration is committed or leaked, admin account is compromised. No forced password change on first login.

**Recommendations:** 
- Require admin to set password on first login (force `SecurityStamp` increment + password change flow).
- Log a security warning if bootstrap credentials are used in production (detect non-development environment).

### No Rate Limiting on Auth Endpoints (Verified in Code)

**Risk:** `AuthController.cs` endpoints (`/api/auth/login`, `/api/auth/register`, `/api/auth/refresh`, `/api/auth/password-reset`) have no per-IP or per-account rate limiting visible in the controller.

**Files:** `src/Api/Controllers/AuthController.cs`

**Current mitigation:** Lockout policy in `AuthService` escalates per-account; but no IP-level protection against credential stuffing.

**Recommendations:** Add `Microsoft.AspNetCore.RateLimiting` policies on auth endpoints (fixed window or token bucket per IP).

---

## Performance Bottlenecks

### BackupService — Linear Scan for Every Lookup

**Problem:** `FindBackupDirectory` walks `backups/{instanceId}/*/backup.json` for every `RestoreAsync`, `DeleteBackupAsync`, `ListBackupsAsync`.

**Files:** `src/Infrastructure/InstanceManagerImpl/BackupService.cs:239-263`

**Cause:** No index; backup ID is only stored inside `backup.json`.

**Improvement path:** Add `IBackupIndex` (in-memory `ConcurrentDictionary<string, BackupLocation>` persisted to `backups/index.json` or SQLite); update on `CreateBackupAsync`/`DeleteBackupAsync`.

### InstanceManager.ListAsync — Sequential Manifest Reads

**Problem:** `ListAsync` (line 585-609) reads and deserializes every `instance.json` sequentially with no parallelism.

**Files:** `src/Infrastructure/InstanceManagerImpl/InstanceManager.cs:585-609`

**Cause:** `await ReadManifestAsync` inside `foreach` loop.

**Improvement path:** Use `Parallel.ForEachAsync` or `Task.WhenAll` with `SemaphoreSlim` to bound concurrency; or maintain a lightweight index (SQLite FTS or in-memory cache invalidated on install/update/delete).

### Download Engine — Per-File HashAlgorithm Allocation

**Problem:** `CreateHashAlgorithm` (line 836-843) creates new `SHA1`/`SHA256`/`SHA512`/`MD5` instances per file per digest.

**Files:** `src/Infrastructure/DownloadEngine/DownloaderOptions.cs:836-843`

**Cause:** `HashAlgorithm` is not thread-safe; `DigestWriter` creates one per digest target.

**Improvement path:** Pool `HashAlgorithm` instances via `ArrayPool<byte>`-style pooling or reuse via `IncrementalHash` (available in .NET 6+ for SHA-256/512).

### ModLoaderCatalogue — Synchronous XML Parsing for Maven Metadata

**Problem:** `MavenMetadataVersions` (line 312-334) loads entire XML into memory and parses with `XDocument.Parse`.

**Files:** `src/Application/Modpacks/ModLoaderCatalogue.cs:312-334`

**Cause:** Forge/NeoForge maven-metadata.xml can be large (thousands of versions).

**Improvement path:** Use `XmlReader` for streaming parse; or cache parsed versions with `IMemoryCache` keyed by URL + ETag/Last-Modified.

---

## Fragile Areas

### InstanceManager — In-Memory Status Tracking

**Files:** `src/Infrastructure/InstanceManagerImpl/InstanceManager.cs:38, 894-936`

**Why fragile:** `_instanceStatuses` dictionary is lost on process restart; `GetStatusAsync` falls back to filesystem check (manifest exists = Ready) but this doesn't distinguish "installing" from "ready". Status transitions are best-effort (line 922-930 logs but allows invalid transitions).

**Safe modification:** Any status-dependent logic must tolerate "stale" status; don't add business logic that requires authoritative status without persistence.

**Test coverage:** `tests/Integration/InstanceManagerTests.cs` covers install/update/repair but not status transitions.

### BackupService — No Concurrency Control

**Files:** `src/Infrastructure/InstanceManagerImpl/BackupService.cs`

**Why fragile:** `CreateBackupAsync` and `RestoreAsync` use `Directory.Move`/`CopyDirectoryRecursive` without locking. Concurrent backup + restore on same instance corrupts state. `ListBackupsAsync` reads directories while another operation may be writing.

**Safe modification:** `InstanceManager` already holds `_installLock` when calling `BackupAsync`/`RestoreAsync` (lines 508, 523), but `ListBackupsAsync` and `DeleteBackupAsync` are called from controllers without the lock.

**Test coverage:** No integration tests for concurrent backup/restore.

### ModManager — File Extension Convention Coupling

**Files:** `src/Infrastructure/InstanceManagerImpl/ModManager.cs:24-27, 321-338`

**Why fragile:** Mod identity derived from filename (`.jar` = enabled, `.jar.disabled` = disabled). If Minecraft changes convention or a mod uses `.jar` for non-mod files, logic breaks. `ModIdOf` strips extension and suffix — two mods `foo.jar` and `foo-1.0.jar` both become `foo`.

**Safe modification:** Don't change naming convention; if metadata needed, add `mods/index.json` mapping ID → filename.

**Test coverage:** `tests/Unit/Instances/ModManagerTests.cs` (213 lines) covers basic CRUD.

### PhysicalFileSystem.TryCreateHardLink — Platform-Specific Failures

**Files:** `src/Infrastructure/Security/PhysicalFileSystem.cs:111-137`

**Why fragile:** P/Invokes `link(2)` on Unix, `CreateHardLinkW` on Windows. Fails on FAT/exFAT, Android scoped storage, cross-device mounts, network shares. Caller must handle `false` return and fall back to copy.

**Safe modification:** Never assume hard links work; always have copy fallback (already done in download engine).

**Test coverage:** No tests for cross-device or unsupported filesystem scenarios.

---

## Scaling Limits

### InstanceManager — Global Lock Serializes All Instances

**Current capacity:** Single `_installLock` (SemaphoreSlim(1,1)) means only one install/update/repair/backup/restore/delete/clone at a time across *all* instances.

**Limit:** With 10 concurrent players installing modpacks, 9 wait. Average install = 30-120s → queue delay minutes.

**Scaling path:** Replace with `ConcurrentDictionary<string, SemaphoreSlim>` keyed by instanceId; acquire per-instance lock. Keep a global lock only for operations that truly need cross-instance exclusion (e.g., `ListAsync` scanning instances root).

### BackupService — Unbounded Backup Growth

**Current capacity:** No retention policy; backups accumulate indefinitely in `backups/{instanceId}/`.

**Limit:** Disk fills; `ListBackupsAsync` and `FindBackupDirectory` slow down linearly.

**Scaling path:** Add `BackupRetentionPolicy` (max count, max age, max total size per instance); implement background cleanup job (`IHostedService`).

### ModLoaderCatalogue — No Caching of Upstream Metadata

**Current capacity:** Every `GetRecommendedAsync` call hits Fabric/Quilt/Forge/NeoForge HTTP endpoints.

**Limit:** Rate limits on meta.fabricmc.net, meta.quiltmc.org, maven.minecraftforge.net; latency added to every modpack resolution.

**Scaling path:** Add `IMemoryCache` with TTL (e.g., 1 hour) in `ModLoaderCatalogue` or upstream `HttpClient` handler; respect `Cache-Control` headers.

### Database — No Connection Pool Tuning Visible

**Current capacity:** Default Npgsql pool (1024 max, 1 min).

**Limit:** Under high auth load (login/refresh), pool exhaustion possible.

**Scaling path:** Configure `Npgsql:MaxPoolSize`, `MinPoolSize` in `AuthOptions`; monitor `Npgsql.NpgsqlConnection.PoolCounter` metrics.

---

## Dependencies at Risk

### FluentAssertions 7.2.0 — Commercial License Block

**Package:** `FluentAssertions` pinned to 7.2.0 in `Directory.Packages.props:68-70`

**Risk:** 8.x moved to commercial license for commercial use. This project ships a commercial product. Cannot upgrade without license or fork.

**Impact:** Missing new assertions, bug fixes, .NET 10+ compatibility; potential security issues in 7.2.0 unfixed.

**Migration plan:** Evaluate `FluentAssertions` fork (community edition) or migrate to `xunit.assert` + `Shouldly` (MIT) or `NsAssert` (Apache-2.0).

### IdentityModel 8.19.2 — Transitive Pin

**Package:** `IdentityModel` pinned to 8.19.2 in `Directory.Packages.props:18-24`

**Risk:** Pinned because `Microsoft.IdentityModel.Protocols.OpenIdConnect 8.19.2` (transitive from `JwtBearer 10.0.12`) depends on it. Upgrading JwtBearer may require upgrading this.

**Impact:** Security fixes in IdentityModel 8.20+ not received.

**Migration plan:** Monitor `Microsoft.AspNetCore.Authentication.JwtBearer` updates; when it upgrades OpenIdConnect, test and update pin.

### Avalonia 12.1.3 — Older Major Version

**Package:** `Avalonia` 12.1.3 in `Directory.Packages.props:82-87`

**Risk:** Avalonia 11.x is current LTS; 12.x may have breaking changes; 12.1.3 is not latest 12.x patch.

**Impact:** Missing desktop rendering fixes, accessibility improvements, macOS/Linux support updates.

**Migration plan:** Upgrade to Avalonia 11.x LTS (if 12.x not required) or latest 12.x patch; test launcher UI thoroughly.

### BouncyCastle 2.4.0 — Cryptography Library

**Package:** `BouncyCastle.Cryptography` 2.4.0 in `Directory.Packages.props:27`

**Risk:** Used for cryptographic operations (likely TLS/cert handling). 2.4.0 released 2023; newer versions have FIPS compliance fixes.

**Impact:** Potential cryptographic vulnerabilities if used for TLS validation.

**Migration plan:** Upgrade to latest 2.x; run cryptography-related tests.

---

## Missing Critical Features

### No Automated Backup Retention / Cleanup

**Problem:** Backups created by `BackupAsync` (pre-update, manual, pre-repair) never expire.

**Blocks:** Long-running servers will fill disk; no compliance-friendly retention (GDPR, etc.).

**Files:** `src/Infrastructure/InstanceManagerImpl/BackupService.cs`, `src/Application/Abstractions/IBackupService.cs`

### No Email Confirmation / Verification Flow

**Problem:** `DatabaseInitializer.cs:118-122` explicitly notes: "FASE 3 has no mail transport... Email confirmation arrives with the delivery provider; until then the account is usable as registered."

**Blocks:** Account recovery, email-based 2FA, compliance (verified email required), marketing/communication.

**Files:** `src/Infrastructure/Persistence/DatabaseInitializer.cs`, `src/Application/Auth/IAuthService.cs` (no `ConfirmEmailAsync`)

### No Modpack Signature Verification

**Problem:** `InstanceManifest.Provenance.IsSigned` always `false` (InstanceManager.cs:664). No code verifies publisher signatures.

**Blocks:** Supply chain security; players cannot verify modpack authenticity.

**Files:** `src/Domain/Instances/InstanceManifest.cs`, `src/Infrastructure/InstanceManagerImpl/InstanceManager.cs:664`

### No Distributed Locking for Multi-Instance Deployments

**Problem:** `InstanceManager._installLock` is in-process `SemaphoreSlim`. Multiple API pods/instances would corrupt each other's operations.

**Blocks:** Horizontal scaling of API tier.

**Files:** `src/Infrastructure/InstanceManagerImpl/InstanceManager.cs:32`

### No Health Check for Downstream Providers

**Problem:** `ModLoaderCatalogue`, CurseForge, Modrinth providers have no health endpoint; failures surface only at request time.

**Blocks:** Observability, alerting, graceful degradation.

**Files:** `src/Application/Modpacks/ModLoaderCatalogue.cs`, `src/Infrastructure/Providers/`

---

## Test Coverage Gaps

### AuthService — No Unit/Integration Tests

**What's not tested:** Registration, login, refresh, logout, password reset, 2FA enrolment/confirm/disable, lockout escalation, audit logging, dummy hash timing protection.

**Files:** `src/Infrastructure/Auth/PasswordPolicy.cs` (739 lines)

**Risk:** Security-critical code with zero automated verification; regressions in lockout, token rotation, 2FA go undetected.

**Priority:** High

**Existing:** Only `tests/Unit/Identity/PermissionMatrixTests.cs` (58 lines) tests role permissions.

### BackupService — No Tests

**What's not tested:** Create backup, restore, list, delete, concurrent operations, corruption detection, index rebuild.

**Files:** `src/Infrastructure/InstanceManagerImpl/BackupService.cs` (289 lines)

**Risk:** Data loss on restore failure; backup corruption silent.

**Priority:** High

### ModManager — No Tests

**What's not tested:** List, install, remove, enable, disable mods; disabled suffix convention; hash verification on install.

**Files:** `src/Infrastructure/InstanceManagerImpl/ModManager.cs` (339 lines)

**Risk:** Mod corruption not detected; enable/disable race conditions.

**Priority:** Medium

### JavaRuntimeResolver — No Tests

**What's not tested:** Version detection across JDK vendors (Oracle, Temurin, Zulu, GraalVM, Liberica), fallback logic, architecture detection.

**Files:** `src/Infrastructure/Java/JavaRuntimeResolver.cs` (525 lines)

**Risk:** "Java not found" false negatives on valid installations.

**Priority:** Medium

### ProviderAdminService — No Tests

**What's not tested:** Provider enable/disable, state persistence, catalogue refresh.

**Files:** `src/Infrastructure/Providers/ProviderAdminService.cs` (356 lines)

**Risk:** Admin panel operations untested.

**Priority:** Low

### CurseForge / Modrinth Providers — Contract Tests Only

**What's not tested:** Unit tests for `CurseForgeOptions`, `CurseForgeProvider`, `ModrinthProvider` logic (search, version resolution, file selection).

**Files:** `tests/Contracts/ModpackProviderContract.cs` tests contract compliance against reference provider, but not provider-specific logic.

**Priority:** Medium

### Download Engine — Limited Unit Coverage

**What's not tested:** Retry/backoff logic, stall detection, cache hit/miss, mirror failover, range request resume, digest verification policies (Enforce/Warn/Skip).

**Files:** `src/Infrastructure/DownloadEngine/DownloaderOptions.cs` (954 lines)

**Existing:** `tests/Integration/DownloadEngineTests.cs` (259 lines) — integration only, slow, flaky.

**Priority:** Medium

---

*Concerns audit: 2026-10-04*
