---
last_mapped_commit: 754ab5481510dfb07535dfee8daf0e1059f5594b
last_mapped_at: 2026-10-04
---
# Codebase Structure

**Analysis Date:** 2026-10-04

## Directory Layout

```
/mnt/ssd-extra/projetos/03. Rede Nerd/
├── .editorconfig                    # EditorConfig (indentation, line endings)
├── .git/                            # Git repository
├── .pgdata/                         # PostgreSQL data (local dev)
├── .planning/                       # GSD planning artifacts (this file lives here)
├── .vscode/                         # VS Code settings
├── Directory.Build.props            # Shared MSBuild properties (all projects)
├── Directory.Packages.props         # Centralized package versions (NuGet)
├── RedeNerd.sln                     # Solution file (17 projects)
├── _evidencia/                      # Evidence/screenshots (non-code)
├── apps/                            # Desktop/mobile applications
│   └── launcher/
│       ├── RedeNerd.Launcher.Core/         # Launcher core library (platform-agnostic)
│       │   ├── Abstractions/               # Platform interfaces (IPlatform, IFileSystem, etc.)
│       │   ├── Api/                        # LauncherCore facade + options
│       │   ├── Application/                # Use cases (InstanceInstaller, JavaRuntimeSelector, etc.)
│       │   ├── Domain/                     # Domain models (Instance, Manifest, Hash, Errors)
│       │   ├── Infrastructure/             # Implementations (HttpDownloadManager, SystemFileSystem, etc.)
│       │   └── RedeNerd.Launcher.Core.csproj
│       └── RedeNerd.Launcher.Desktop/      # Avalonia desktop application
│           ├── Platform/Linux/             # Linux platform adapters
│           ├── Views/                      # Avalonia windows (MainWindow.cs)
│           ├── ViewModels/                 # MVVM view models (MainWindowViewModel, InstanceItem)
│           ├── Program.cs                  # Avalonia bootstrap + DI composition
│           ├── App.cs                      # AppBuilder + ServiceProvider holder
│           └── RedeNerd.Launcher.Desktop.csproj
├── scripts/                          # Utility scripts (if any)
├── src/                              # Main solution source (API + backend)
│   ├── Api/                          # ASP.NET Core Web API
│   │   ├── Controllers/              # API controllers (Auth, Users, Providers, Admin)
│   │   ├── Contracts/                # Request/response DTOs
│   │   ├── Infrastructure/           # API-specific infra (RateLimiting, AuthSetup, HttpRequestContext)
│   │   ├── Middleware/               # CorrelationIdMiddleware
│   │   ├── Program.cs                # Entry point, DI, middleware, migration
│   │   └── RedeNerd.Api.csproj
│   ├── Application/                  # Application layer (use cases, abstractions)
│   │   ├── Abstractions/             # Interfaces (IProviderExecutor, IAuthService, etc.)
│   │   ├── Auth/                     # Auth commands/queries
│   │   ├── DependencyInjection/      # AddApplication() extension
│   │   ├── DownloadEngine/           # Download abstractions
│   │   ├── Installations/            # Installation handlers
│   │   ├── Instances/                # Instance handlers
│   │   ├── Modpacks/                 # Search, dependency resolver, compatibility, catalogue
│   │   ├── Providers/                # ProviderExecutor, circuit breaker
│   │   ├── Users/                    # User handlers
│   │   └── RedeNerd.Application.csproj
│   ├── Domain/                       # Domain layer (canonical models)
│   │   ├── Community/                # Community domain
│   │   ├── Identity/                 # Identity domain
│   │   ├── Installations/            # Installation domain
│   │   ├── Instances/                # Instance domain
│   │   ├── Modpacks/                 # ModpackProject, ModpackVersion, ModpackFile, ModpackId, etc.
│   │   ├── News/                     # News domain
│   │   ├── Servers/                  # Server domain
│   │   └── RedeNerd.Domain.csproj
│   ├── Infrastructure/               # Infrastructure implementations
│   │   ├── Auth/                     # JWT, Argon2, TOTP, Lockout, Token issuers
│   │   ├── Authorization/            # PermissionRequirement, policies
│   │   ├── DownloadEngine/           # HttpDownloader, DownloadManager, FileDownloadCache
│   │   ├── InstanceManagerImpl/      # InstanceManager, ModManager, LaunchService, Backup
│   │   ├── Java/                     # JavaRuntimeResolver (Adoptium/Temurin)
│   │   ├── Loaders/                  # Forge, NeoForge, Fabric, Quilt installer providers
│   │   ├── Logging/                  # RedactingEnricher
│   │   ├── Options/                  # AuthOptions, JwtOptions, DatabaseOptions, etc.
│   │   ├── Persistence/              # EF Core DbContext, entities, migrations, DatabaseInitializer
│   │   ├── Providers/                # CurseForge, NetworkProvider, Registry, RateLimiting, Credentials
│   │   ├── Security/                 # Ed25519, DataProtection, PasswordHashAlgorithm
│   │   ├── Users/                    # UserAdminService
│   │   ├── InfrastructureServiceCollectionExtensions.cs  # AddInfrastructure()
│   │   └── RedeNerd.Infrastructure.csproj
│   └── Launcher/                     # (Empty placeholder - Launcher.Core is in apps/)
│       └── Core/
├── tests/                            # Test projects
│   ├── Unit/                         # Unit tests (domain logic, canonical model)
│   │   ├── Domain/                   # CanonicalModelTests, ModpackIdTests, etc.
│   │   ├── Identity/
│   │   ├── Instances/
│   │   ├── Providers/
│   │   └── RedeNerd.UnitTests.csproj
│   ├── Integration/                  # Integration tests (API + real PostgreSQL)
│   │   ├── Fixtures/                 # WebApplicationFactory, Respawn checkpoint
│   │   ├── Controllers/              # Controller tests
│   │   └── RedeNerd.IntegrationTests.csproj
│   ├── Contracts/                    # Provider contract tests (CurseForge compatibility)
│   │   └── RedeNerd.ProviderContractTests.csproj
│   └── Launcher/                     # Launcher Core tests
│       └── RedeNerd.Launcher.Core.Tests.csproj
```

## Directory Purposes

**`src/Api/`**
- **Purpose:** HTTP entry point, middleware pipeline, DI composition root, controller endpoints.
- **Contains:** `Program.cs`, controllers, DTOs, middleware, API-specific infrastructure.
- **Key files:** `Program.cs`, `Controllers/ProvidersController.cs`, `Controllers/AuthController.cs`, `Middleware/CorrelationIdMiddleware.cs`.

**`src/Application/`**
- **Purpose:** Use cases, application services, abstractions (interfaces). No infrastructure code.
- **Contains:** Handlers (`SearchModpacksHandler`), interfaces (`IProviderExecutor`, `IAuthService`, `IDependencyResolver`), dependency injection extension (`AddApplication`).
- **Key files:** `DependencyInjection/ApplicationServiceCollectionExtensions.cs`, `Providers/ProviderExecutor.cs`, `Modpacks/DependencyResolver.cs`, `Modpacks/CompatibilityEngine.cs`.

**`src/Domain/`**
- **Purpose:** Pure domain models, value objects, enums, invariants. Zero external dependencies.
- **Contains:** Canonical records (`ModpackProject`, `ModpackVersion`, `ModpackFile`, `ModpackId`), enums (`ModpackSource`, `ModpackLoader`, `ReleaseType`), value objects (`FileHash`).
- **Key files:** `Modpacks/ModpackProject.cs`, `Modpacks/ModpackVersion.cs`, `Modpacks/ModpackId.cs`, `Modpacks/FileHash.cs`.

**`src/Infrastructure/`**
- **Purpose:** Implements Application abstractions; handles DB, external APIs, crypto, file I/O.
- **Contains:** EF Core (`RedeNerdDbContext`, migrations), provider clients (`CurseForge`), auth (`AccessTokenIssuer`, `PasswordHasher`), download engine, instance manager, Java resolver, logging enricher.
- **Key files:** `InfrastructureServiceCollectionExtensions.cs`, `Persistence/RedeNerdDbContext.cs`, `Providers/CurseForge/`, `Auth/AccessTokenIssuer.cs`, `DownloadEngine/HttpDownloader.cs`, `InstanceManagerImpl/InstanceManager.cs`.

**`apps/launcher/RedeNerd.Launcher.Core/`**
- **Purpose:** Platform-agnostic launcher logic (install, update, verify, Java, accounts). Reusable by any UI.
- **Contains:** Mirrors clean architecture: `Abstractions/`, `Domain/`, `Application/`, `Infrastructure/`, `Api/LauncherCore.cs` (facade).
- **Key files:** `Api/LauncherCore.cs`, `Api/LauncherCoreOptions.cs`, `Application/Instances/InstanceInstaller.cs`, `Application/Java/JavaRuntimeSelector.cs`, `Infrastructure/Downloads/HttpDownloadManager.cs`, `Abstractions/IPlatform.cs`.

**`apps/launcher/RedeNerd.Launcher.Desktop/`**
- **Purpose:** Avalonia UI application, platform-specific adapters (Linux), DI composition for desktop.
- **Contains:** `Program.cs` (Avalonia bootstrap), `App.cs`, `Views/MainWindow.cs`, `ViewModels/`, `Platform/Linux/` adapters.
- **Key files:** `Program.cs`, `App.cs`, `Platform/Linux/LinuxPlatform.cs`, `Platform/Linux/LinuxJavaManager.cs`, `ViewModels/MainWindowViewModel.cs`.

**`tests/Unit/`**
- **Purpose:** Fast, isolated tests of domain logic and canonical model invariants.
- **Contains:** `CanonicalModelTests.cs` (guards no provider vocabulary leaks), `ModpackIdTests.cs`, `FileHashTests.cs`, `VersionComparerTests.cs`.

**`tests/Integration/`**
- **Purpose:** Full-stack tests against real PostgreSQL (Testcontainers or local), API endpoints.
- **Contains:** `WebApplicationFactory` with `Respawn` for DB reset, controller tests.

**`tests/Contracts/`**
- **Purpose:** Provider contract tests — ensures provider adapters produce correct canonical output.
- **Contains:** Tests that verify CurseForge/other provider responses map correctly to `ModpackSearchResult`, `ModpackProject`, etc.

**`tests/Launcher/`**
- **Purpose:** Tests for Launcher.Core logic (instance install/update/verify, Java selection, manifest parsing).

## Key File Locations

**Entry Points:**
- `src/Api/Program.cs` — API entry point, middleware, DI, migration
- `apps/launcher/RedeNerd.Launcher.Desktop/Program.cs` — Avalonia bootstrap, desktop DI
- `apps/launcher/RedeNerd.Launcher.Core/Api/LauncherCore.cs` — Launcher facade (used by desktop)

**Configuration:**
- `Directory.Build.props` — Shared MSBuild props (TargetFramework net10.0, nullable, warnings as errors, test project detection)
- `Directory.Packages.props` — Centralized NuGet versions (AspNetCore 10.0.12, EF Core 10.0.12, Avalonia 12.1.3, xUnit 4.0.1, FluentAssertions 7.2.0)
- `src/Api/appsettings.json` (not committed) — Runtime config (connection strings, JWT keys, provider API keys, CORS, Redis)

**Core Logic:**
- Domain models: `src/Domain/Modpacks/ModpackProject.cs`, `ModpackVersion.cs`, `ModpackId.cs`, `FileHash.cs`
- Application handlers: `src/Application/Modpacks/DependencyResolver.cs`, `CompatibilityEngine.cs`, `ProviderExecutor.cs`
- Infrastructure implementations: `src/Infrastructure/Persistence/RedeNerdDbContext.cs`, `Providers/CurseForge/`, `Auth/`, `DownloadEngine/`
- Launcher core: `apps/launcher/RedeNerd.Launcher.Core/Application/Instances/InstanceInstaller.cs`, `JavaRuntimeSelector.cs`, `Infrastructure/Downloads/HttpDownloadManager.cs`

**Testing:**
- Unit: `tests/Unit/Domain/CanonicalModelTests.cs` (architecture guard)
- Integration: `tests/Integration/` (uses `Microsoft.AspNetCore.Mvc.Testing`, `Respawn`)
- Contracts: `tests/Contracts/` (provider compatibility)

## Naming Conventions

**Files:**
- **C# source:** PascalCase, one type per file (`ModpackProject.cs`, `InstanceInstaller.cs`, `ProviderExecutor.cs`)
- **Test files:** `<Type>Tests.cs` (`CanonicalModelTests.cs`, `ModpackIdTests.cs`, `InstanceInstallerTests.cs`)
- **Interfaces:** `I` prefix (`IProviderExecutor`, `IFileSystem`, `ILauncherEventBus`)
- **Records:** PascalCase, noun phrase (`ModpackProject`, `InstallRequest`, `DownloadProgressEvent`)
- **Enums:** PascalCase, singular (`ModpackSource`, `ModpackLoader`, `LauncherErrorCode`)
- **Options classes:** `*Options` suffix (`AuthOptions`, `DownloaderOptions`, `JavaResolverOptions`)

**Directories:**
- **Layer directories:** Singular, PascalCase (`Domain`, `Application`, `Infrastructure`, `Api`, `Abstractions`)
- **Feature directories:** Plural, PascalCase (`Modpacks`, `Providers`, `Instances`, `Accounts`, `Downloads`)
- **Platform directories:** `Platform/<OS>/` (`Platform/Linux/`, future `Platform/Windows/`, `Platform/Android/`)

**Projects:**
- **Format:** `RedeNerd.<Layer>` or `RedeNerd.<Layer>.<Feature>`
- **Examples:** `RedeNerd.Domain`, `RedeNerd.Application`, `RedeNerd.Infrastructure`, `RedeNerd.Api`, `RedeNerd.Launcher.Core`, `RedeNerd.Launcher.Desktop`
- **Tests:** `RedeNerd.UnitTests`, `RedeNerd.IntegrationTests`, `RedeNerd.ProviderContractTests`, `RedeNerd.Launcher.Core.Tests`

## Where to Add New Code

**New API Endpoint:**
- Controller: `src/Api/Controllers/<Resource>Controller.cs`
- DTOs: `src/Api/Contracts/<Resource>Request.cs`, `<Resource>Response.cs`
- Handler (if complex): `src/Application/<Feature>/<Action>Handler.cs`
- Interface: `src/Application/Abstractions/I<Feature>Service.cs`
- Implementation: `src/Infrastructure/<Feature>/<Feature>Service.cs`
- Register in: `src/Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs` (handler) + `src/Infrastructure/InfrastructureServiceCollectionExtensions.cs` (implementation)

**New Domain Type:**
- File: `src/Domain/<Feature>/<Type>.cs` (record or enum)
- Test: `tests/Unit/Domain/<Type>Tests.cs` (add to `CanonicalTypes` theory data if canonical)

**New Provider (e.g., Modrinth):**
- DTOs: `src/Infrastructure/Providers/Modrinth/ModrinthResponse.cs`
- Client: `src/Infrastructure/Providers/Modrinth/ModrinthProvider.cs` (implements `IModpackProvider`)
- Options: `src/Infrastructure/Providers/Modrinth/ModrinthOptions.cs`
- Register in: `InfrastructureServiceCollectionExtensions.AddModpackProviders()` + `ProviderRegistry`

**New Launcher Platform (e.g., Windows):**
- Adapters: `apps/launcher/RedeNerd.Launcher.Desktop/Platform/Windows/` (`WindowsPlatform.cs`, `WindowsFileSystem.cs`, `WindowsJavaManager.cs`, `WindowsAccountManager.cs`, `WindowsProcessManager.cs`)
- Register in: `apps/launcher/RedeNerd.Launcher.Desktop/Program.cs` (swap Linux for Windows)

**New Test:**
- Unit: `tests/Unit/<Layer>/<Type>Tests.cs` (xUnit + FluentAssertions)
- Integration: `tests/Integration/<Area>/<Controller>Tests.cs` (uses `WebApplicationFactory`)
- Contracts: `tests/Contracts/<Provider>ContractTests.cs`
- Launcher: `tests/Launcher/<Feature>Tests.cs`

## Special Directories

**`.pgdata/`**
- **Purpose:** Local PostgreSQL data directory for development (docker volume or local instance).
- **Generated:** Yes (by postgres/init scripts).
- **Committed:** No (gitignored).

**`bin/` / `obj/` (in each project)**
- **Purpose:** Build artifacts, NuGet cache, generated files (GlobalUsings, AssemblyInfo).
- **Generated:** Yes.
- **Committed:** No (gitignored via default .NET gitignore).

**`.planning/`**
- **Purpose:** GSD planning artifacts (roadmap, phases, codebase maps, specs).
- **Generated:** Yes (by GSD tools).
- **Committed:** Yes (tracked in git).

**`_evidencia/`**
- **Purpose:** Screenshots, diagrams, evidence for reviews.
- **Generated:** Manual.
- **Committed:** Yes.

---

*Structure analysis: 2026-10-04*
