# Phase 03: LauncherCore LaunchService + ProcessManager - Plan

**Phase:** 03-launchercore-launchservice-processmanager  
**Goal:** Launcher.Core can launch Minecraft locally using JavaRuntimeSelector and ProcessManager abstractions, with ProcessManager registered in LauncherCore options  
**Depends on:** Phase 2 (Real ILauncherApi + LauncherCore Integration - complete, 3/3 plans executed)  
**Requirements:** LAUNCH-01, LAUNCH-02, LAUNCH-03, LAUNCH-04, LAUNCH-05, LAUNCH-06, LAUNCH-07  
**Status:** Ready for implementation

## Plans

### 03-01: Implement LaunchService with JavaRuntimeSelector integration and classpath building

**Task:** Create `LaunchService` class in `Launcher.Core.Application.Instances` that implements `ILaunchService` interface. The service should:
- Accept `LauncherCoreOptions` with `JavaManager` and `ProcessManager`
- Use `JavaRuntimeSelector` to resolve the appropriate Java runtime based on `LauncherManifest.JavaMajorVersion`
- Build the classpath from instance's `libraries/` and `versions/` directories
- Resolve the main class from `launcher.json` or fall back to `"main"` for vanilla

**Acceptance Criteria:**
- `LaunchService` implements `ILaunchService` interface
- `LaunchService.LaunchAsync` accepts `InstallRequest` and returns `InstanceLaunchResult`
- Java runtime resolution uses `JavaRuntimeSelector` with the instance's `JavaMajorVersion`
- Classpath is built correctly from instance `libraries/` directory (including native libraries)
- Main class resolution reads `launcher.json` `mainClass` field, falls back to `"main"` for vanilla
- Directory structure and paths follow Phase 1 conventions (ARCHITECTURE.md §7)

**Reversibility:** reversible — internal implementation detail, no contract impact

---

### 03-02: Implement main class resolution and ProcessManager JVM launch

**Task:** Create `ProcessManager` class and enhance `LaunchService` to launch JVM process:
- Create `ProcessManager` class with `StartProcess` method that starts JVM with correct arguments
- `ProcessManager` should handle `ProcessStartInfo` with `-jar`, `-c`, or main class classpath
- Working directory should be the instance's directory
- Environment variables should include `PATH` with Java bin directory
- Capture process PID on start
- `LaunchService` should use `ProcessManager` to actually start the JVM process

**Acceptance Criteria:**
- `ProcessManager.StartProcess` accepts `ProcessStartInfo` and returns `Process` with PID
- JVM can be launched with `java -cp <classpath> <mainClass>`
- Working directory is set to instance root
- Basic environment setup (PATH, Java home)
- `LaunchService.LaunchAsync` returns `InstanceLaunchResult` with PID from `ProcessManager`
- Error handling for process start failures (exit code, output streaming)

**Reversibility:** costly — changing launch mechanism requires coordinated launcher and instance layer updates; recorded as `one-way` in threat model

---

### 03-03: Register ProcessManager in LauncherCore options; unit test LaunchAsync returns PID

**Task:** Update Desktop `Program.cs` to uncomment/register `ProcessManager` in `LauncherCoreOptions`, and create unit test verifying `LaunchAsync` returns PID:
- Uncomment `ProcessManager = sp.GetRequiredService<IProcessManager>()` in `Program.cs` LauncherCoreOptions
- Create unit test `LaunchServiceLaunchAsyncReturnsPidTests` in `Rdvex.Launcher.Core.Tests`
- Test verifies that `LaunchService.LaunchAsync` returns `InstanceLaunchResult` with non-zero PID
- Mock `JavaRuntimeSelector` and `ProcessManager` as needed

**Acceptance Criteria:**
- `ProcessManager` is registered in `LauncherCoreOptions` at startup
- `LaunchService.LaunchAsync` returns `InstanceLaunchResult` with PID property
- PID is non-zero when process starts successfully
- Unit test passes with `dotnet test`

**Reversibility:** reversible — swapping back to no `ProcessManager` restores prior behavior

---

## Canonical References (must-read before planning)

- `.planning/ROADMAP.md` § Phase 3 — Goal, success criteria, plans
- `.planning/REQUIREMENTS.md` § v1 Requirements — LAUNCH-01 through LAUNCH-07
- `.planning/PROJECT.md` — Key Decisions table
- `.planning/phases/02-api-catalogue-endpoints/02-CONTEXT.md` — Phase 2 locked contracts
- `.planning/codebase/ARCHITECTURE.md` §7 — HTTP adapter is the only place route/JSON knowledge exists
- `.planning/codebase/CONVENTIONS.md` — Naming, error handling, logging conventions
- `.planning/codebase/STACK.md` — .NET 10, C# 13, ASP.NET Core 10
- `.planning/phases/01-api-catalogue-endpoints/01-CONTEXT.md` — Phase 1 locked contracts D-01..D-20
- `.planning/phases/02-real-ilauncherapi-launchercore-integration/02-CONTEXT.md` — Phase 2 decisions D-01..D-09

## Hard Constraints (Not Negotiated)

- **HC-01:** Do not change the `ILauncherApi` interface signature
- **HC-02:** Do not touch backend API (Phase 1 sealed; catalogue endpoints anonymous)
- **HC-03:** `LauncherManifest` arrives ready for `InstanceInstaller.InstallAsync` — reuse Phase 1's `ManifestService`, no re-derivation client-side
- **HC-04:** No retry/timeout/caching added beyond D-08 without evidence
- **HC-05:** Do not implement Phase 4 (UI flows) here; UI integration is only Program.cs DI wiring
- **HC-06:** `ILaunchService` interface signature must not change
- **HC-07:** `ProcessManager` must not block the UI thread; use async/await pattern

## Deferred Ideas (for future phases)

- Polly-based resilience for process launches — add if operations team reports flakiness
- Response caching (ETag) — needs caching infra
- Auth header injection on launch — only if Player policy is ever required
- Full Options-pattern ceremony in Desktop — not needed for single config value

## Verification Commands from Prior Phases

Reuse before re-deriving (from Phase 1 & 2):

- `dotnet build src/Api/Rdvex.Api.csproj` — build API project
- `dotnet test tests/Integration/Rdvex.IntegrationTests.csproj --filter "FullyQualifiedName~ModpackCatalogueTests"` — catalogue integration tests
- `dotnet build apps/launcher/Rdvex.Launcher.Core/Rdvex.Launcher.Core.csproj` — build Launcher.Core
- `dotnet test tests/Unit/Rdvex.UnitTests.csproj --filter "FullyQualifiedName~CanonicalModelTests"` — unit tests for canonical model
- `dotnet build apps/launcher/Rdvex.Launcher.Desktop/Rdvex.Launcher.Desktop.csproj` — build Desktop

---

**On /gsd:execute-phase 3:**  
Plans 03-01, 03-02, 03-03 will be executed in order. Verification uses the commands above. Phase 3 seals when all 3 plans pass verification.

**Next phase:** Phase 4 — Desktop UI Integration + End-to-End Test (per ROADMAP.md)