---
last_mapped_commit: 754ab5481510dfb07535dfee8daf0e1059f5594b
last_mapped_at: 2026-10-04
---
<!-- refreshed: 2026-10-04 -->

# Technology Stack

**Analysis Date:** 2026-10-04

## Languages

**Primary:**
- **C# 13** (LangVersion: latest) - All projects (`src/`, `apps/`, `tests/`)

**Secondary:**
- **Bash** - Development scripts (`scripts/db.sh`)

## Runtime

**Environment:**
- **.NET 10.0** (TargetFramework: net10.0) - All projects

**Package Manager:**
- **NuGet** with Central Package Management (Directory.Packages.props)
- Lockfile: Present (project.assets.json in obj/ directories)

## Frameworks

**Core:**
- **ASP.NET Core 10.0.12** - Web API (`src/Api/RedeNerd.Api.csproj`)
- **Entity Framework Core 10.0.12** - ORM with PostgreSQL (`src/Infrastructure/RedeNerd.Infrastructure.csproj`)
- **Avalonia 12.1.3** - Cross-platform UI for launcher desktop app (`apps/launcher/RedeNerd.Launcher.Desktop/RedeNerd.Launcher.Desktop.csproj`)
- **CommunityToolkit.Mvvm 8.4.2** - MVVM framework for Avalonia (`apps/launcher/RedeNerd.Launcher.Desktop/RedeNerd.Launcher.Desktop.csproj`)

**Application Patterns:**
- **MediatR 14.2.0** - Mediator pattern for requests/handlers (`src/Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs`)
- **FluentValidation 12.1.1** - Validation (`Directory.Packages.props`)
- **Microsoft.Extensions.Http.Resilience 10.10.0** - HTTP resilience policies (`Directory.Packages.props`)

**Logging / Telemetry:**
- **Serilog 4.3.0** - Structured logging (`src/Api/Program.cs`)
- **Serilog.AspNetCore 10.0.0** - ASP.NET Core integration
- **Serilog.Sinks.Console 6.1.1** - Console sink with JSON formatting
- **Serilog.Sinks.File 7.0.0** - File sink
- **OpenTelemetry 1.19.1** - Distributed tracing (`src/Api/Program.cs`)
- **OpenTelemetry.Instrumentation.AspNetCore 1.19.0** - ASP.NET Core instrumentation
- **OpenTelemetry.Instrumentation.Http 1.19.0** - HTTP client instrumentation
- **OpenTelemetry.Exporter.OpenTelemetryProtocol 1.19.1** - OTLP exporter
- **prometheus-net.AspNetCore 8.2.1** - Prometheus metrics (`src/Api/Program.cs`)

**Security / Auth:**
- **Microsoft.AspNetCore.Authentication.JwtBearer 10.0.12** - JWT Bearer authentication (`src/Api/RedeNerd.Api.csproj`)
- **System.IdentityModel.Tokens.Jwt 8.19.2** - JWT token handling (`src/Infrastructure/RedeNerd.Infrastructure.csproj`)
- **Microsoft.IdentityModel.Tokens 8.19.2** - Token validation
- **Konscious.Security.Cryptography.Argon2 1.3.1** - Password hashing (`src/Infrastructure/RedeNerd.Infrastructure.csproj`)
- **BouncyCastle.Cryptography 2.4.0** - Cryptographic operations (`src/Infrastructure/RedeNerd.Infrastructure.csproj`)
- **Microsoft.AspNetCore.DataProtection 10.0.12** - Data protection for encrypting provider API keys (`src/Infrastructure/InfrastructureServiceCollectionExtensions.cs`)

**Testing:**
- **xUnit v3 (4.0.1)** - Test framework (`tests/Unit/RedeNerd.UnitTests.csproj`)
- **FluentAssertions 7.2.0** - Assertions (pinned to 7.x for Apache-2.0 license)
- **NSubstitute 5.3.0** - Mocking
- **Bogus 35.6.5** - Test data generation
- **Respawn 7.0.0** - Database reset for integration tests
- **Microsoft.AspNetCore.Mvc.Testing 10.0.12** - Integration test host

## Key Dependencies

**Critical:**
- **Npgsql.EntityFrameworkCore.PostgreSQL 10.0.3** - PostgreSQL provider for EF Core (`src/Infrastructure/RedeNerd.Infrastructure.csproj`)
- **Microsoft.Extensions.Caching.StackExchangeRedis 10.0.12** - Distributed caching (`src/Infrastructure/InfrastructureServiceCollectionExtensions.cs`)
- **Microsoft.Extensions.Http 10.0.12** - HttpClient factory and typed clients
- **Microsoft.Extensions.Caching.Memory 10.0.12** - In-memory cache fallback
- **Microsoft.Extensions.Diagnostics.HealthChecks 10.0.12** - Health checks with EF Core and Redis

**Launcher-Specific:**
- **Avalonia 12.1.3** - UI framework (`apps/launcher/RedeNerd.Launcher.Desktop/`)
- **Avalonia.ReactiveUI 11.3.9** - ReactiveUI integration
- **Avalonia.Themes.Fluent 12.1.3** - Fluent theme
- **Avalonia.Fonts.Inter 12.1.3** - Inter font
- **Avalonia.Diagnostics 12.1.3** - Debugging tools

## Configuration

**Environment:**
- Configuration via `IConfiguration` with sources:
  1. `appsettings.json` (optional)
  2. `appsettings.Development.json` (optional)
  3. Environment variables
  4. User secrets (Development)
  5. `REDENERD_CONNECTION_STRING` env var for database (`src/Infrastructure/Persistence/RedeNerdDbContextFactory.cs`)
- Key configuration sections (from `src/Infrastructure/Options/`):
  - `Auth` - Token lifetimes, lockout, password policy (`AuthOptions.cs`)
  - `Jwt` - Issuer, audience, signing key (`JwtOptions.cs`)
  - `Database` - Retry count, command timeout (`DatabaseOptions.cs`)
  - `SecretProtection` - AES-256 master key for provider API keys (`SecretProtectionOptions.cs`)
  - `Providers:CurseForge` - CurseForge API base URL, game ID, class ID (`CurseForgeOptions.cs`)
  - `Providers:Executor` - Provider execution options (`ProviderExecutorOptions.cs`)
  - `DependencyResolver` - Mod dependency resolution (`DependencyResolverOptions.cs`)
  - `ModLoaderCatalogue` - Mod loader metadata catalogue (`ModLoaderCatalogueOptions.cs`)
  - `DownloaderOptions` / `DownloadManagerOptions` - Download engine config
  - `JavaResolver` - Java runtime resolver config
  - `DataProtection:KeysPath` - Path for data protection key ring
  - `Cors:AllowedOrigins` - CORS allowed origins
  - `ForwardedHeaders:KnownProxies` - Trusted proxy IPs
  - `ConnectionStrings:Default` - PostgreSQL connection string
  - `ConnectionStrings:Redis` - Redis connection string (optional)

**Build:**
- `Directory.Build.props` - Common MSBuild properties (target framework, nullable, warnings as errors)
- `Directory.Packages.props` - Central package version management
- `RedeNerd.sln` - Solution file with all projects

## Platform Requirements

**Development:**
- .NET 10.0 SDK
- PostgreSQL 16+ (managed via `scripts/db.sh` on port 5433, data in `.pgdata/`)
- Redis (optional, for distributed caching)
- Git

**Production:**
- .NET 10.0 runtime
- PostgreSQL 16+
- Redis (recommended for multi-node)
- Reverse proxy (nginx, Traefik, etc.) for TLS termination and forwarded headers
- Container-friendly: self-contained builds supported (`PublishSingleFile` in launcher)

---

*Stack analysis: 2026-10-04*
