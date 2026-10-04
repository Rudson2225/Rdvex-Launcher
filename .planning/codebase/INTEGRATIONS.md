---
last_mapped_commit: 754ab5481510dfb07535dfee8daf0e1059f5594b
last_mapped_at: 2026-10-04
---
<!-- refreshed: 2026-10-04 -->

# External Integrations

**Analysis Date:** 2026-10-04

## APIs & External Services

**Modpack Providers:**
- **CurseForge API v1** - Modpack metadata, search, versions, dependencies, downloads
  - SDK/Client: Custom `CurseForgeProvider` (`src/Infrastructure/Providers/CurseForge/CurseForgeProvider.cs`)
  - Auth: API key via `x-api-key` header, stored encrypted in PostgreSQL, read per-request via `IProviderCredentialReader` (`src/Infrastructure/Providers/CurseForge/CurseForgeProvider.cs:402-406`)
  - Config: `Providers:CurseForge` section (`CurseForgeOptions.cs` - BaseUrl, GameId=432, ModpackClassId=4471, UserAgent)
  - Rate limit: 2400 requests/minute (40/second) enforced via `TokenBucketRateLimiter` (`src/Infrastructure/Providers/RateLimiting/ProviderRateLimits.cs`)
  - Capabilities: Search, versions, dependencies, direct download URLs, authoritative hashes, pagination

**Mod Loader Catalogue:**
- **Fabric/Forge/NeoForge/Quilt metadata APIs** - Mod loader version catalogues
  - Client: `ModLoaderCatalogue` (`src/Application/Modpacks/ModLoaderCatalogue.cs`)
  - HTTP: Typed HttpClient with 30s timeout (`src/Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs:39-42`)
  - Config: `ModLoaderCatalogue` section

**Java Runtime Resolution:**
- **Adoptium / Eclipse Temurin APIs** - Java runtime metadata and downloads
  - Client: `JavaRuntimeResolver` (`src/Infrastructure/Java/JavaRuntimeResolver.cs`)
  - HTTP: Typed HttpClient with 10min timeout (`src/Infrastructure/InfrastructureServiceCollectionExtensions.cs:120-123`)

## Data Storage

**Databases:**
- **PostgreSQL 16+** - Primary relational database
  - Connection: `ConnectionStrings:Default` or `REDENERD_CONNECTION_STRING` env var (`src/Infrastructure/Persistence/RedeNerdDbContextFactory.cs`)
  - Client: EF Core 10.0.12 with Npgsql 10.0.3 (`src/Infrastructure/RedeNerd.Infrastructure.csproj`)
  - Schema: Migrations only (no `EnsureCreated`), applied at startup via `DatabaseInitializer` (`src/Api/Program.cs:215-219`)
  - Health check: `AddDbContextCheck<RedeNerdDbContext>` tagged "ready" (`src/Infrastructure/InfrastructureServiceCollectionExtensions.cs:208-211`)
  - Retry policy: 3 retries, 5s delay, command timeout 15s (`DatabaseOptions.cs`)

**File Storage:**
- **Local filesystem** - Download cache and modpack files
  - Path: Configurable via `DownloaderOptions:CachePath` (`src/Infrastructure/InfrastructureServiceCollectionExtensions.cs:91-94`)
  - Implementation: `FileDownloadCache` implementing `IDownloadCache`

**Caching:**
- **Redis (StackExchange.Redis)** - Distributed cache for multi-node deployments
  - Connection: `ConnectionStrings:Redis` (`src/Infrastructure/InfrastructureServiceCollectionExtensions.cs:268-283`)
  - Instance name: `redenerd:`
  - Fallback: `MemoryCache` when Redis not configured (single-node / development)

## Authentication & Identity

**Auth Provider:**
- **Custom JWT-based authentication** (not IdentityServer, not Azure AD, not Auth0)
  - Implementation: `AuthService`, `AccessTokenIssuer`, `RefreshTokenIssuer` (`src/Infrastructure/Auth/`)
  - Tokens: HS256 signed JWT access tokens (15 min default), rotating refresh tokens (30 days default)
  - Password hashing: Argon2id via `Konscious.Security.Cryptography.Argon2` (`src/Infrastructure/Security/PasswordHasher.cs`)
  - 2FA: TOTP (RFC 6238), 6 digits, 30s step, 1 step window
  - Lockout: Escalating (5 min base, up to 60 min), threshold 5 failures
  - Key material: `Jwt:SigningKey` (32+ bytes, from env/user-secrets only), `SecretProtection:MasterKey` (32-byte base64 AES-256 key)
  - Validation: Startup validation via `ValidateOptions` (`JwtOptions.Validate`, `SecretProtectionOptions.Validate`)

## Monitoring & Observability

**Error Tracking:**
- **None configured** - Structured logs via Serilog only

**Logs:**
- **Serilog** with JSON console output (`src/Api/Program.cs:47-67`)
- Redaction enricher strips secrets from log events (`RedactingEnricher` in `src/Infrastructure/Logging/`)
- Request logging with correlation IDs (`UseSerilogRequestLogging` in `Program.cs:139-150`)

**Metrics:**
- **Prometheus** via `prometheus-net.AspNetCore` (`src/Api/Program.cs` - middleware not explicitly shown but package referenced)
- **OpenTelemetry** - Traces exported via OTLP (`OpenTelemetry.Exporter.OpenTelemetryProtocol`)

**Health Checks:**
- `/health` - Liveness (no dependencies)
- `/ready` - Readiness (PostgreSQL via `DbContextCheck` tagged "ready")

## CI/CD & Deployment

**Hosting:**
- **Self-contained executables** - Launcher publishes as single-file (`PublishSingleFile` in `RedeNerd.Launcher.Desktop.csproj`)
- **Container-ready** - ASP.NET Core API, no OS-specific dependencies
- **Reverse proxy required** - TLS termination, forwarded headers (`ForwardedHeadersOptions` in `Program.cs:121-134`)

**CI Pipeline:**
- Not detected in repository (no GitHub Actions, GitLab CI, Azure Pipelines configs)

**Database Migrations:**
- EF Core migrations (`dotnet ef migrations add`, `dotnet ef database update`)
- Applied automatically at API startup (`DatabaseInitializer.InitializeAsync`)

## Environment Configuration

**Required env vars:**
- `REDENERD_CONNECTION_STRING` or `ConnectionStrings:Default` - PostgreSQL connection
- `Jwt__SigningKey` - HMAC-SHA256 signing key (32+ bytes, base64 or raw)
- `SecretProtection__MasterKey` - AES-256 key for provider API encryption (32 bytes, base64)
- `DataProtection__KeysPath` - Optional path for data protection key ring persistence

**Optional env vars:**
- `ConnectionStrings__Redis` - Redis connection string
- `Providers__CurseForge__BaseUrl` - CurseForge API base URL
- `Cors__AllowedOrigins` - CORS origins array
- `ForwardedHeaders__KnownProxies` - Trusted proxy IPs
- `REDENERD_PGDATA` - PostgreSQL data directory (default `.pgdata`)
- `REDENERD_PGPORT` - PostgreSQL port (default 5433)

**Secrets location:**
- **User secrets** (Development): `dotnet user-secrets set`
- **Environment variables** (Production/CI): Direct env vars or secret manager
- **Never in appsettings.json** - Enforced by validation (`JwtOptions.Validate`, `SecretProtectionOptions.Validate`)

## Webhooks & Callbacks

**Incoming:**
- None detected

**Outgoing:**
- **CurseForge API** - GET requests for modpack search, project info, versions, files, dependencies
- **Mod loader catalogue APIs** - GET requests for loader version metadata
- **Adoptium/Temurin APIs** - GET requests for Java runtime metadata
- **Download URLs** - HTTP GET for file downloads (CurseForge CDN, network provider mirrors)

## Internal Service Boundaries

**Launcher ↔ API:**
- Launcher authenticates via JWT Bearer token (`Authorization: Bearer <token>`)
- API endpoints: `/api/modpacks/*`, `/api/instances/*`, `/api/providers/*`, `/api/auth/*`
- Launcher uses `IModpackProvider` abstraction - same contract for CurseForge and Network providers

**API ↔ Database:**
- EF Core DbContext (`RedeNerdDbContext`) scoped per request
- DbContextFactory for singleton services needing short-lived contexts (`NetworkProvider`, health checks)

**API ↔ Cache:**
- `IDistributedCache` abstraction - Redis or MemoryCache
- Used for provider state caching (`PostgresProviderStateStore` with in-memory cache)

**API ↔ Download Engine:**
- `IDownloader` / `HttpDownloader` with infinite timeout (executor manages budget)
- `IDownloadCache` for content-addressed storage
- `IDownloadManager` for queue management

---

*Integration audit: 2026-10-04*
