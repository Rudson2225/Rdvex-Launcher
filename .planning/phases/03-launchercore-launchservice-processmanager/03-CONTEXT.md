# Phase 03: LauncherCore LaunchService + ProcessManager - Context

**Gathered:** 2026-10-05
**Status:** Ready for planning

<domain>
## Phase Boundary
Launcher.Core can launch Minecraft locally using JavaRuntimeSelector and ProcessManager abstractions, with ProcessManager registered in LauncherCore options.
</domain>

<decisions>
## Implementation Decisions

### LaunchService Design
- **D-01:** `LaunchService` lives in `Launcher.Core.Application.Instances` — follows ARCHITECTURE.md §7 pattern: the only place with instance launch knowledge
- **D-02:** `ILaunchService` interface defines `LaunchAsync(InstallRequest)` → `InstanceLaunchResult` — contract for launch orchestration
- **D-03:** `JavaRuntimeSelector` is injected via `LauncherCoreOptions.JavaManager` — reuses Phase 1's Java resolution logic
- **D-04:** Classpath built from `instances/{id}/libraries/` with proper `.dll` / `.jar` extension handling and native library extraction
- **D-05:** Main class resolution: read `launcher.json` `mainClass` field; fallback to `"main"` for vanilla instances; fallback to `"net.minecraft.launchwrapper.Bootstrap"` for forge/fabric when relevant
- **D-06:** `ProcessManager` abstraction separates process startup from launch orchestration — enables mocking in tests and platform-specific implementations
- **D-07:** `InstanceLaunchResult` carries `Pid`, `Purpose`, `ExitCode`, `Output` — caller decides what to do with the launched process

### ProcessManager Design
- **D-08:** `ProcessManager.StartProcess(ProcessStartInfo)` → `Task<(Process, int)>` — returns both Process object and PID
- **D-09:** `ProcessManager` does NOT manage process lifetime — caller is responsible for `WaitForExit`, output reading, process killing. This keeps the abstraction focused and testable.
- **D-10:** Environment setup includes `PATH` prepended with Java runtime bin directory; `System.TMP` set to instance's `temp` directory

### Hard Constraints
- **HC-06:** `ILaunchService` interface signature must not change
- **HC-07:** `ProcessManager` must not block the UI thread; use async/await pattern
- **HC-08:** No change to `ILauncherApi` interface (Phase 2 constraint, carries forward)

### the agent's Discretion
- Exact classpath construction formula (order of jars, native libs, instance dir)
- Main class mapping for various Java edition distributions (Oracle OpenJDK, Microsoft Build of OpenJDK, Adoptium)
- Process error handling strategy (stream reading, deadlock prevention)

</decisions>

<canonical_refs>
## Canonical References

### Phase Requirements & Roadmap
- `.planning/ROADMAP.md` § Phase 3 — Goal, success criteria, plans
- `.planning/REQUIREMENTS.md` § v1 Requirements — LAUNCH-01 through LAUNCH-07

### Existing Application Layer (Reuse, Don't Reimplement)
- `src/Application/Instances/InstanceUpdater.cs` — patterns for instance state management
- `src/Application/Instances/InstanceVerifier.cs` — patterns for instance verification

### Launcher Core Contracts (API Consumer)
- `src/Launcher.Core.Application.Instances/ILaunchService.cs` — Launch service interface (to be created)
- `src/Launcher.Core.Application.Instances/InstanceLaunchResult.cs` — Launch result model (to be created)
- `src/Launcher.Core.Application.Instances/JavaRuntimeSelector.cs` — Already exists from Phase 1
- `apps/launcher/Rdvex.Launcher.Core/Api/LauncherCore.cs` — Already has `Api` property, will add `ProcessManager`
- `apps/launcher/Rdvex.Launcher.Core/Api/LauncherCoreOptions.cs` — Will add `ProcessManager` property

### Launcher Core Existing Infrastructure
- `apps/launcher/Rdvex.Launcher.Core.Application.Instances/` — Instance management layer
- `apps/launcher/Rdvex.Launcher.Core.Abstractions.Java/JavaRuntimeSelector.cs` — Java resolution from Phase 1
- `apps/launcher/Rdvex.Launcher.Desktop.Platform.Linux/LinuxProcessManager.cs` — May need creation or adaptation

### Architecture Constraints
- `.planning/codebase/ARCHITECTURE.md` §7 — Launch adapter is the only place launch knowledge exists
- `.planning/codebase/CONVENTIONS.md` — Naming, error handling, logging conventions
- `.planning/codebase/STACK.md` — .NET 10, C# 13, ASP.NET Core 10

### Phase 1 Locked Contracts (from 01-CONTEXT.md)
- D-01..D-05: Routes, contracts, auth, provider failure exposure
- D-07..D-20: LauncherManifest shape, InstanceId format, mapping rules
- D-18..D-20: Versioning, rate limiting, caching
- HC-01..HC-08: Hard constraints from Phase 1

</canonical_refs>

<code_context>
## Existing Code Insights

### Reusable Assets
- `LaunchService.FetchManifestAsync`: Already calls Api.GetManifestAsync — needs Api non-null
- `JavaRuntimeSelector`: Already implemented in Phase 1 — resolves Java version from manifest
- `ProcessManager`: May need creation — abstraction for OS process launching

### Established Patterns
- **Canonical model isolation:** Provider vocabulary never leaks into Domain/API — map in Infrastructure adapters only
- **Abstraction-first DI:** Controllers depend on Application interfaces — not Infrastructure
- **RFC 9457 ProblemDetails:** All errors return structured problem details with correlationId extension
- **camelCase JSON + enum as string:** Configured globally in backend Program.cs:111-116

### Integration Points
- `LauncherCoreOptions.ProcessManager` injected via Desktop Program.cs DI
- `LaunchService` constructor receives `HttpLauncherApi`, `JavaRuntimeSelector`, `ProcessManager`
- `InstanceLaunchResult` fed into Desktop UI for progress display

</code_context>

<specifics>
## Specific Ideas

- `LaunchService` should be thin orchestration: JavaRuntimeSelector.resolve → classpath build → ProcessManager.start → return result
- Classpath order: `build\classes\java\main` first, then `libraries\*.jar`, then `libraries\native\*.dll`
- Main class: `launcher.json` `mainClass` field, or `"net.minecraft.main.MainClass"` for forged, `"net.minecraft.client.main.MainClass"` for fabric
- ProcessManager uses `System.Diagnostics.Process.Start` with `ProcessStartInfo` — .NET 10 improvements
- `InstanceLaunchResult` is a mutable record with PID, purpose, exit code collected post-exit

</specifics>

<deferred>
## Deferred Ideas

- Polly-based resilience for process launches — add if operations team reports flakiness
- Response caching (ETag) — needs caching infra
- News/Servers/Community real implementations — v2 (CAT-07..09)
- Auth header injection on catalogue — only if Player policy is ever required
- Full Options-pattern ceremony in Desktop — not needed for single config value

### Reviewed Todos (not folded)
None — discussion stayed within phase scope
</deferred>

---
*Phase: 03-LauncherCore-LaunchService-ProcessManager*
*Context gathered: 2026-10-05*