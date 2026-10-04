---
last_mapped_commit: 754ab5481510dfb07535dfee8daf0e1059f5594b
last_mapped_at: 2026-10-04
---
<!-- refreshed: 2026-10-04 -->

# Architecture

**Analysis Date:** 2026-10-04

## System Overview

```text
┌─────────────────────────────────────────────────────────────────────────────┐
│                            Presentation Layer                                │
├──────────────────────────────┬──────────────────────────────────────────────┤
│  RedeNerd.Api (ASP.NET Core) │  RedeNerd.Launcher.Desktop (Avalonia UI)      │
│  `src/Api/Program.cs`        │  `apps/launcher/RedeNerd.Launcher.Desktop/`   │
└──────────────┬───────────────┴────────────────┬──────────────────────────────┘
               │                                 │
               ▼                                 ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│                           Application Layer                                  │
├──────────────────────────────────────────────┬───────────────────────────────┤
│  RedeNerd.Application                        │  RedeNerd.Launcher.Core        │
│  `src/Application/`                          │  `apps/launcher/RedeNerd.Launcher.Core/` │
│  - Modpacks, Instances, Providers, Auth      │  - Instances, Java, Accounts   │
│  - DownloadEngine, Installations             │  - Manifests, Events           │
└──────────────────────┬───────────────────────┴────────────────┬────────────────┘
                       │                                       │
                       ▼                                       ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│                            Domain Layer                                      │
├──────────────────────────────┬──────────────────────────────────────────────┤
│  RedeNerd.Domain             │  RedeNerd.Launcher.Core.Domain               │
│  `src/Domain/`               │  `apps/launcher/RedeNerd.Launcher.Core/Domain/`│
│  - Modpacks, Identity        │  - Instances, Accounts, Manifest, Hashing    │
│  - Community, Servers, News  │  - Errors, Paths                             │
└──────────────────────────────┴──────────────────────────────────────────────┘
                       │
                       ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│                          Infrastructure Layer                                │
├──────────────────────────────────────────────────────────────────────────────┤
│  RedeNerd.Infrastructure  │  RedeNerd.Launcher.Core.Infrastructure           │
│  `src/Infrastructure/`    │  `apps/launcher/RedeNerd.Launcher.Core/Infrastructure/`│
│  - Persistence (EF Core)  │  - Downloads, FileSystem, Hashing, Logging     │
│  - Providers (CurseForge) │  - Paths, Events                                 │
│  - Auth, Security, Java   │                                                  │
│  - DownloadEngine         │                                                  │
└───────────────────────────┴──────────────────────────────────────────────────┘
                       │
                       ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│                           External Systems                                   │
│  PostgreSQL  •  Redis (optional)  •  CurseForge API  •  Maven/Gradle APIs  │
└─────────────────────────────────────────────────────────────────────────────┘
```

## Component Responsibilities

| Component | Responsibility | File |
|-----------|----------------|------|
| **RedeNerd.Api** | HTTP entry point, middleware pipeline, DI composition, health checks, schema migration at startup | `src/Api/Program.cs` |
| **RedeNerd.Application** | Use cases (handlers), abstractions (interfaces), MediatR-free CQRS, provider executor, dependency resolver, compatibility engine | `src/Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs` |
| **RedeNerd.Infrastructure** | EF Core persistence, PostgreSQL, provider implementations (CurseForge), auth (JWT, Argon2, TOTP), download engine, Java resolver, instance manager | `src/Infrastructure/InfrastructureServiceCollectionExtensions.cs` |
| **RedeNerd.Domain** | Canonical models (ModpackProject, ModpackVersion, ModpackFile, ModpackId), value objects, enums — **no provider vocabulary** | `src/Domain/Modpacks/ModpackProject.cs` |
| **RedeNerd.Launcher.Core** | Facade (`LauncherCore`) for desktop: instance install/update/verify/repair, Java resolution, accounts, backend API bridge, event bus | `apps/launcher/RedeNerd.Launcher.Core/Api/LauncherCore.cs` |
| **RedeNerd.Launcher.Desktop** | Avalonia UI, platform adapters (LinuxPlatform, LinuxFileSystem, LinuxJavaManager), DI composition for desktop | `apps/launcher/RedeNerd.Launcher.Desktop/Program.cs` |
| **Tests** | Unit (domain logic), Integration (API + DB), Contracts (provider compatibility), Launcher (core) | `tests/` |

## Pattern Overview

**Overall:** Clean Architecture / Onion Architecture with vertical slice tendencies

**Key Characteristics:**
- **Dependency Rule:** Domain → Application → Infrastructure → Presentation (Api/Launcher). Domain has zero external dependencies.
- **Canonical Model Isolation:** Domain types (`ModpackProject`, `ModpackVersion`, `ModpackFile`, `ModpackId`) contain **no provider-specific vocabulary**. Provider payloads stop at Infrastructure adapters (enforced by `CanonicalModelTests.cs`).
- **Abstraction-First DI:** Application defines interfaces (`IProviderExecutor`, `IDependencyResolver`, `IAuthService`, `IInstanceManager`); Infrastructure implements them. Launcher Core defines its own abstractions (`IPlatform`, `IFileSystem`, `IJavaManager`, `IAccountManager`, `IProcessManager`, `ILauncherApi`).
- **Options Pattern:** All configuration via `IOptions<T>` with validation at startup (`ValidateOnStart`), never lazy.
- **Event-Driven Progress:** `ILauncherEventBus` (pub/sub) for install/update/repair progress; UI subscribes, core publishes.
- **Facade Pattern:** `LauncherCore` is a single entry point delegating to `InstanceInstaller`, `InstanceUpdater`, `InstanceRepairer`, `InstanceVerifier`, `JavaRuntimeSelector`.
- **Platform Abstraction:** Launcher Core knows nothing about OS; desktop app provides `LinuxPlatform`, `LinuxFileSystem`, `LinuxJavaManager`, etc.

## Layers

### Domain Layer

- **Purpose:** Pure business logic, canonical types, invariants. No I/O, no frameworks.
- **Location:** `src/Domain/` and `apps/launcher/RedeNerd.Launcher.Core/Domain/`
- **Contains:** Records (ModpackProject, ModpackVersion, ModpackFile, ModpackId), enums (ModpackSource, ModpackLoader, ReleaseType), value objects (FileHash, ModpackId), domain errors (LauncherException, LauncherErrorCode).
- **Depends on:** Nothing (stdlib only).
- **Used by:** Application, Launcher.Core.Application, Infrastructure (via domain types).

### Application Layer (RedeNerd.Application)

- **Purpose:** Orchestrates use cases, defines contracts (interfaces), contains no infrastructure code.
- **Location:** `src/Application/`
- **Contains:**
  - `Abstractions/` — `IProviderExecutor`, `IProviderCredentialReader`, `IProviderStateStore`, `IDependencyResolver`, `ICompatibilityEngine`, `IModLoaderCatalogue`, `IAuthService`, `IUserAdminService`, `IRequestContext`
  - `Modpacks/` — `SearchModpacksHandler`, `DependencyResolver`, `CompatibilityEngine`, `ModLoaderCatalogue`
  - `Providers/` — `ProviderExecutor` (circuit breaker, rate limiting, retry)
  - `Auth/` — `AuthService`, `UserAdminService` (commands/queries)
  - `Instances/`, `Installations/`, `DownloadEngine/`, `Users/` — handlers and interfaces
- **Depends on:** Domain, `Microsoft.Extensions.*` abstractions, `MediatR` (for `IRequestHandler` — minimal use), `FluentValidation`.
- **Used by:** Api, Infrastructure (implements interfaces).

### Infrastructure Layer (RedeNerd.Infrastructure)

- **Purpose:** Implements Application abstractions; handles external systems.
- **Location:** `src/Infrastructure/`
- **Contains:**
  - `Persistence/` — `RedeNerdDbContext`, `RedeNerdDbContextFactory`, migrations, entities (`UserEntity`, `ModpackProjectEntity`)
  - `Providers/` — `CurseForge` client, `ProviderRegistry`, `NetworkProvider`, rate limiting (`TokenBucketRateLimiter`), credential reader (PostgreSQL + DataProtection)
  - `Auth/` — `AccessTokenIssuer` (JWT Ed25519), `RefreshTokenIssuer`, `AuthService`, `PasswordHasher` (Argon2id), `TotpGenerator`, `LockoutPolicy`
  - `Security/` — `Ed25519SignatureService`, `DataProtectionSecretProtector`, `PhysicalFileSystem`, `PasswordHashAlgorithm`
  - `DownloadEngine/` — `HttpDownloader`, `DownloadManager`, `DownloadPlanner`, `FileDownloadCache`, `InMemoryDownloadQueue`
  - `InstanceManagerImpl/` — `InstanceManager`, `ModManager`, `ModLoaderInstaller`, `LaunchService`, `BackupService`, `InstanceVerifier`
  - `Java/` — `JavaRuntimeResolver` (fetches from Adoptium/Eclipse Temurin APIs)
  - `Logging/` — `RedactingEnricher` (strips secrets from log events)
  - `Authorization/` — `PermissionRequirement`, policy-based auth
- **Depends on:** Application (interfaces), Domain, EF Core, Npgsql, Serilog, BouncyCastle, Argon2, StackExchange.Redis (optional).
- **Used by:** Api (via DI composition).

### Launcher Core Layer (RedeNerd.Launcher.Core)

- **Purpose:** Reusable launcher logic for desktop (and future mobile/console). No UI, no platform code.
- **Location:** `apps/launcher/RedeNerd.Launcher.Core/`
- **Structure mirrors main solution:**
  - `Abstractions/` — `IPlatform`, `IFileSystem`, `IHashVerifier`, `IDownloadManager`, `IDownloadCache`, `ILauncherEventBus`, `ILauncherApi`, `IAccountManager`, `IJavaManager`, `IProcessManager`, `IPathProvider`
  - `Domain/` — `InstanceStatus`, `InstanceLayout`, `InstanceIdRule`, `ProtectedPaths`, `LauncherManifest`, `ManifestFileEntry`, `HashValue`, `HashAlgorithmKind`, `LauncherErrorCode`, `LauncherException`
  - `Application/` — `InstanceInstaller`, `InstanceUpdater`, `InstanceRepairer`, `InstanceVerifier`, `InstanceStore`, `ManifestService`, `JavaRuntimeSelector`, `OfflineProfileFactory`, `FileBatchVerifier`, `SynchronousProgress`
  - `Infrastructure/` — `SystemFileSystem`, `StreamingHashVerifier`, `HttpDownloadManager`, `DefaultPathProvider`, `LauncherEventBus`, `RedactingLauncherLog`, `ContentAddressedDownloadCache`
  - `Api/` — `LauncherCore` (facade), `LauncherCoreOptions`
- **Depends on:** Launcher Core Domain/Abstractions, `Microsoft.Extensions.*`, `System.Text.Json`.
- **Used by:** Launcher.Desktop, Launcher.Core.Tests.

### Presentation Layer — API

- **Purpose:** HTTP endpoints, request/response mapping, middleware, DI composition root.
- **Location:** `src/Api/`
- **Contains:**
  - `Program.cs` — entry point, middleware pipeline, DI registration, schema migration on startup
  - `Controllers/` — `AuthController`, `UsersController`, `ProvidersController`, `AdminController`
  - `Contracts/` — DTOs for request/response (`ProviderCapabilitiesResponse`, `AuditLogResponse`, `ProviderResponseMapper`)
  - `Middleware/` — `CorrelationIdMiddleware` (X-Correlation-Id header propagation)
  - `Infrastructure/` — `RateLimitingPolicies`, `AuthenticationSetup`, `HttpRequestContext` (implements `IRequestContext`)
- **Depends on:** Application, Infrastructure, Domain, ASP.NET Core, Serilog, OpenTelemetry.

### Presentation Layer — Launcher Desktop

- **Purpose:** Avalonia UI, platform-specific adapters, DI composition for desktop.
- **Location:** `apps/launcher/RedeNerd.Launcher.Desktop/`
- **Contains:**
  - `Program.cs` — Avalonia bootstrap, DI registration of platform adapters
  - `App.cs` — `AppBuilder` configuration, `ServiceProvider` holder
  - `Views/` — `MainWindow.cs` (Avalonia window)
  - `ViewModels/` — `MainWindowViewModel`, `InstanceItem` (bindable)
  - `Platform/Linux/` — `LinuxPlatform`, `LinuxFileSystem`, `LinuxJavaManager`, `LinuxAccountManager`, `LinuxProcessManager`, `NullLauncherApi`, `NullDownloadManager`, `NullLauncherLog`
- **Depends on:** Launcher.Core, Avalonia, CommunityToolkit.Mvvm, Microsoft.Extensions.DependencyInjection.

## Data Flow

### Primary Request Path — API Search Modpacks

1. **HTTP GET /api/modpacks/search** → `ProvidersController.SearchAsync` (`src/Api/Controllers/ProvidersController.cs`)
2. Controller calls `IProviderExecutor.ExecuteAsync` → `ProviderExecutor.ExecuteAsync` (`src/Application/Providers/ProviderExecutor.cs`)
3. `ProviderExecutor` iterates registered `IModpackProvider` (from `ProviderRegistry`), each provider:
   - Builds request → calls external API (CurseForge, etc.)
   - Maps provider-specific response → canonical `ModpackSearchResult` (no provider fields leak)
4. Results aggregated, filtered, sorted → returned as `ModpackSearchResult[]`
5. JSON serialization (camelCase, enums as strings) → HTTP response

### Primary Request Path — Instance Install (Launcher)

1. **UI** calls `LauncherCore.InstallAsync(InstallRequest, progress, ct)` (`apps/launcher/RedeNerd.Launcher.Core/Api/LauncherCore.cs:126`)
2. `LauncherCore` delegates to `InstanceInstaller.InstallAsync` (`apps/launcher/RedeNerd.Launcher.Core/Application/Instances/InstanceInstaller.cs`)
3. `InstanceInstaller`:
   - Calls `LauncherCore.Api.GetManifestAsync` (backend) → `LauncherManifest`
   - Uses `IDownloadManager` (`HttpDownloadManager`) to download all files with progress events via `ILauncherEventBus`
   - Verifies hashes via `IHashVerifier` (`StreamingHashVerifier`)
   - Writes `instance.json` via `InstanceStore`
   - Emits `InstallProgressEvent` / `InstallCompletedEvent` on bus
4. UI subscribes to `ILauncherEventBus` → updates progress bars

### Schema Migration Path (API Startup)

1. `Program.cs` builds `WebApplication` (`src/Api/Program.cs:136`)
2. Before `app.Run()`, creates scope → resolves `DatabaseInitializer` (`src/Infrastructure/Persistence/DatabaseInitializer.cs`)
3. `DatabaseInitializer.InitializeAsync()` → `dbContext.Database.MigrateAsync()` (EF Core migrations)
4. If migration fails → process exits with code 1 (fail-fast, §10 control)
5. Only then HTTP server starts accepting requests

### Authentication Flow

1. Client sends `Authorization: Bearer <jwt>` header
2. `JwtBearer` middleware validates signature (Ed25519 public key from `AuthOptions:SigningKey`), expiry, audience
3. `ClaimsPrincipal` created with `sub` (user id), `role`, `session_id`
4. `HttpRequestContext` implements `IRequestContext` → `UserId`, `SessionId`, `Roles` available in handlers
5. `[Authorize(Policy = "Admin")]` or `[RequirePermission("users:write")]` on controllers

## Key Abstractions

### Canonical Model (Domain)

- **`ModpackId`**: `(Source, ExternalId, ProviderId?)` — uniquely identifies a modpack across providers. `CacheKey` includes provider for unknown sources.
- **`ModpackProject`**: Metadata only (name, authors, versions, loaders, categories). **Never** contains provider fields.
- **`ModpackVersion`**: Immutable snapshot (files, dependencies, changelog, loader version). `TotalSize` computed.
- **`ModpackFile`**: `Path`, `Size`, `DownloadUrl`, `Hashes[]`, `Source`, `License`. `VerificationHash` picks authoritative provider hash over computed.
- **`FileHash`**: `Algorithm`, `Value`, `IsAuthoritative` (provider vs computed). `Strength` ordering for verification policy.

### Provider Abstraction (Application → Infrastructure)

- **`IModpackProvider`**: `SearchAsync`, `GetProjectAsync`, `GetVersionAsync`, `GetFilesAsync`
- **`IProviderExecutor`**: Circuit breaker, retry, rate limiting, timeout — wraps every provider call
- **`ProviderRegistry`**: Singleton, holds enabled providers, health probes, credential decryption via `IProviderCredentialReader`

### Launcher Platform Abstraction

- **`IPlatform`**: `Kind` (Linux/Windows/Android), `Architecture`, `GetJavaHome()`, `GetMinecraftDirectory()`
- **`IFileSystem`**: `ReadAllBytesAsync`, `WriteAllBytesAsync`, `ExistsAsync`, `CreateDirectoryAsync`, `EnumerateFilesAsync`
- **`IJavaManager`**: `ListRuntimesAsync`, `ResolveAsync(JavaRequirement)`, `InstallAsync(JavaRequirement)`
- **`IAccountManager`**: `GetProfilesAsync`, `CreateOfflineProfileAsync`, `SignInMicrosoftAsync`, `SelectAsync`
- **`IProcessManager`**: `StartProcessAsync(ProcessStartRequest)` — launches JVM
- **`ILauncherApi`**: Backend contract (`GetManifestAsync`, `SearchModpacksAsync`, etc.) — `NullLauncherApi` when offline

### Event Bus

- **`ILauncherEventBus`**: `Subscribe<TEvent>(Action<TEvent>)`, `Publish<TEvent>(TEvent)`
- Events: `InstallProgressEvent`, `UpdateProgressEvent`, `RepairProgressEvent`, `DownloadProgressEvent`, `LauncherErrorEvent`

## Entry Points

| Entry Point | Location | Triggers | Responsibilities |
|-------------|----------|----------|------------------|
| **API** | `src/Api/Program.cs:16` | `dotnet run --project src/Api` or container | DI composition, middleware pipeline, EF migration, HTTP server, health checks (`/health`, `/ready`), version endpoint (`/api/version`) |
| **Launcher Desktop** | `apps/launcher/RedeNerd.Launcher.Desktop/Program.cs:24` | `dotnet run --project apps/launcher/RedeNerd.Launcher.Desktop` | Avalonia bootstrap, platform adapter registration, `LauncherCore` composition, `MainWindow` |
| **Unit Tests** | `tests/Unit/RedeNerd.UnitTests.csproj` | `dotnet test` | Domain logic, canonical model invariants, version parsing, hash verification |
| **Integration Tests** | `tests/Integration/RedeNerd.IntegrationTests.csproj` | `dotnet test` | API endpoints with real PostgreSQL (Respawn for reset), provider contract tests |
| **Launcher Core Tests** | `tests/Launcher/RedeNerd.Launcher.Core.Tests.csproj` | `dotnet test` | Instance install/update/verify, Java selection, manifest parsing |

## Architectural Constraints

- **Threading:** ASP.NET Core request-per-thread (async/await throughout). Launcher Core uses `Task`-based async; UI thread is Avalonia's dispatcher — `ILauncherEventBus` publishes on caller thread, UI marshals via `Dispatcher.UIThread.Post`.
- **Global State:** Minimal. `App.ServiceProvider` in `RedeNerd.Launcher.Desktop.App` (static holder for Avalonia). `ProviderRegistry` and `PostgresProviderStateStore` are singletons by design (cached provider state). `ILauncherEventBus` is singleton.
- **Circular Imports:** None detected. Layer boundaries enforced by project references: Domain → Application → Infrastructure → Api. Launcher.Core is independent (references only its own Domain/Abstractions/Application/Infrastructure).
- **Configuration:** All via `IConfiguration` → `IOptions<T>` with `ValidateOnStart`. No `Configuration.GetValue` in business logic.
- **Logging:** Serilog with `RedactingEnricher` (strips `password`, `secret`, `key`, `token`, `apiKey` from all log events). Compact JSON to console.
- **Error Handling:** RFC 9457 (ProblemDetails) with `correlationId` extension. `LauncherException` with `LauncherErrorCode` for structured launcher errors. Global exception handling in API middleware.

## Anti-Patterns

### Provider Vocabulary Leaking into Domain

**What happens:** Adding `CurseForgeFileId`, `cfFileId`, `SortIndex`, `rawResponse` to `ModpackFile` or `ModpackVersion`.
**Why it's wrong:** Every provider would need to know CurseForge's schema; canonical model loses portability; tests in `CanonicalModelTests.cs` would fail.
**Do this instead:** Map provider payload → canonical type in Infrastructure adapter (`CurseForgeResponse.cs` → `ModpackFile`). Keep provider DTOs in `Infrastructure/Providers/CurseForge/`.

### Scoped Service Captured by Singleton

**What happens:** Registering `IAuthService` (scoped, uses `DbContext`) as singleton, or `ProviderCredentialReader` (singleton) taking scoped `DbContext`.
**Why it's wrong:** Container validation (`ValidateScopes` in Development) throws at startup. At runtime, single `DbContext` shared across requests → concurrency bugs, connection leaks.
**Do this instead:** `ProviderCredentialReader` is singleton but uses `IServiceScopeFactory` to create a scope per read. `IAuthService` stays scoped. See `InfrastructureServiceCollectionExtensions.cs:67-75`.

### `EnsureCreated` Instead of Migrations

**What happens:** Calling `dbContext.Database.EnsureCreated()` at startup.
**Why it's wrong:** Bypasses migration history; schema drift in production; no rollback; "works on my machine" but fails in CI.
**Do this instead:** `DatabaseInitializer.InitializeAsync()` calls `MigrateAsync()` — fails fast if schema behind. See `Program.cs:206-219`.

### Silent Null Adapters

**What happens:** `LauncherCore` accepts optional `IJavaManager`, `IAccountManager`, `IProcessManager`; methods throw `NotRegistered` only when called.
**Why it's wrong:** Caller discovers missing capability at runtime, not startup.
**Do this instead:** Current design is intentional — `LauncherCore` is a facade; host registers what it supports. `RequireJavaSelector()` throws descriptive `LauncherErrorCode.PlatformUnsupported`. Acceptable for optional platform features.

## Error Handling

**Strategy:** Structured errors with codes, fail-fast at startup, ProblemDetails for HTTP.

**Patterns:**
- **LauncherException** (`apps/launcher/RedeNerd.Launcher.Core/Domain/Errors/LauncherException.cs`): wraps `LauncherErrorCode` enum + context dictionary. Thrown for platform unsupported, missing adapter, hash mismatch, manifest diff.
- **RFC 9457 ProblemDetails** (`Program.cs:92-99`): `correlationId` extension for log correlation. `AddProblemDetails` with customization.
- **Validation at Startup:** `ValidateOnStart` on all `IOptions<T>` (`AuthOptions`, `JwtOptions`, `SecretProtectionOptions`, `ProviderOptions`). Missing/invalid config → exception before first request.
- **Redaction:** `RedactingEnricher` (`src/Infrastructure/Logging/RedactingEnricher.cs`) and `RedactingLauncherLog` (`apps/launcher/RedeNerd.Launcher.Core/Infrastructure/Logging/RedactingLauncherLog.cs`) strip secrets from all log output.

## Cross-Cutting Concerns

**Logging:** Serilog + `RedactingEnricher`. JSON to stdout. Correlation ID via `CorrelationIdMiddleware` → `LogContext`. Levels: `Information` default, `Warning` for Microsoft/EF Core.

**Validation:** FluentValidation on commands/queries (Application layer). DataAnnotations on Options classes. `ValidateOnStart` for config.

**Authentication:** JWT Bearer (Ed25519 asymmetric). Access tokens short-lived (15m), refresh tokens rotated, stored hashed (Argon2id). TOTP for 2FA. Lockout policy (5 failures → 15m).

**Authorization:** Policy-based (`AddAuthorization`). Requirements: `PermissionRequirement` (e.g., "users:write", "providers:manage"). Admin controller uses `[Authorize(Policy = "Admin")]`.

**Rate Limiting:** Token bucket per provider (`TokenBucketRateLimiter`) + ASP.NET Core rate limiter on API endpoints. Provider executor enforces per-provider limits.

**Health Checks:** `/health` (liveness), `/ready` (readiness — tags `ready` = PostgreSQL check). `DatabaseInitializer` runs before ready.

**Telemetry:** OpenTelemetry (ASP.NET Core, HTTP client). Prometheus metrics (`prometheus-net.AspNetCore`). OTLP export configurable.

---

*Architecture analysis: 2026-10-04*
