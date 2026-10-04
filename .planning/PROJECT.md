# RedeNerd Launcher

## What This Is

RedeNerd Launcher is a Minecraft modpack launcher with an ASP.NET Core backend API and an Avalonia cross-platform desktop application. It manages modpacks from multiple sources (CurseForge, internal "Nossa Rede" catalogue), handles dependency resolution, downloads with integrity verification, instance lifecycle (install, update, repair, verify), and launches Minecraft with the correct Java runtime and classpath.

The desktop app runs on Linux (with platform adapters for file system, Java detection, process management, and accounts). The backend provides the catalogue, modpack metadata, version manifests, and download URLs — the launcher executes the local install/launch flow.

## Core Value

A working end-to-end flow: catalogue → select modpack → get manifest → resolve dependencies → download → install → verify → launch Minecraft — using existing components without reimplementation.

## Requirements

### Validated

- ✓ Modpack search across CurseForge and Network providers — existing (NetworkProvider, CurseForgeProvider, SearchModpacksHandler)
- ✓ Modpack version listing and detail — existing (GetVersionsAsync, GetVersionAsync)
- ✓ Dependency resolution per provider — existing (ResolveDependenciesAsync in both providers)
- ✓ Download plan creation with hashes and URLs — existing (CreateDownloadPlanAsync in both providers)
- ✓ Transactional instance install with staging, hash verification, rollback — existing (InstanceInstaller, InstanceStore, ManifestService)
- ✓ Instance update with diff-based downloads — existing (InstanceUpdater)
- ✓ Instance repair from verification report — existing (InstanceRepairer)
- ✓ Instance verification (hashes, sizes, unexpected files) — existing (InstanceVerifier)
- ✓ Java runtime detection and selection (Linux) — existing (LinuxJavaManager, JavaRuntimeSelector)
- ✓ Process management for JVM launch (Linux) — existing (LinuxProcessManager)
- ✓ Offline account management (Linux) — existing (LinuxAccountManager)
- ✓ Content-addressed download cache with hash verification — existing (HttpDownloadManager, ContentAddressedDownloadCache)
- ✓ Event bus for progress reporting — existing (LauncherEventBus)

### Active

- [ ] API endpoints for launcher catalogue: SearchModpacks, GetModpack, GetVersions, GetManifest
- [ ] API endpoint for launcher news, servers, community links (or document as out of scope for v1)
- [ ] Real ILauncherApi implementation (HTTP client calling backend) in Launcher.Core or Desktop
- [ ] LauncherCore.Options.Api wired to real implementation (not NullLauncherApi)
- [ ] LauncherCore-specific LaunchService (orchestrates Java selection + process launch via Launcher.Core abstractions)
- [ ] ProcessManager registered in LauncherCore options (currently commented out)
- [ ] Desktop MainWindowViewModel subscribes to LauncherCore events and drives UI
- [ ] End-to-end test with real modpack: search → manifest → install → verify → launch

### Out of Scope

- Android launcher — separate platform, different adapters
- Administrative panel — backend-only, not launcher concern
- Microsoft OAuth (PKCE) — offline accounts sufficient for v1
- Real-time chat / social features — not core to launcher value
- Video posts / rich media in catalogue — out of scope
- Modifying React frontend — this is a desktop launcher project

## Context

- **Technical environment**: .NET 10, C# 13, ASP.NET Core 10, Avalonia 12, PostgreSQL 16, EF Core 10
- **Architecture**: Clean/Onion with vertical slices. Domain → Application → Infrastructure → Presentation (API / Launcher.Desktop). Launcher.Core is independent with its own Domain/Abstractions/Application/Infrastructure.
- **Existing codebase**: Fully mapped in `.planning/codebase/` (ARCHITECTURE.md, STACK.md, CONVENTIONS.md, etc.)
- **Key patterns**: Canonical model isolation (no provider vocabulary in Domain), abstraction-first DI, options pattern with ValidateOnStart, event-driven progress, facade pattern (LauncherCore), platform abstraction
- **Known issues**: ILauncherApi has no real implementation; LaunchService in backend uses different contract; ProcessManager not wired in desktop; UI not connected to Core events

## Constraints

- **Tech stack**: .NET 10, Avalonia 12, EF Core 10, PostgreSQL — no changes
- **No reimplementation**: Use existing DownloadEngine, InstanceManager, DependencyResolver, CompatibilityEngine, providers
- **No backend shortcuts**: If API contract missing, document gap instead of inventing endpoint
- **No frontend changes**: Desktop Avalonia UI only; React frontend untouched
- **Separation of concerns**: Backend = remote data; Launcher.Core = local execution; Adapters = platform; Desktop = UI
- **Transactional integrity**: Preserve saves/ during operations; rollback on failure
- **Test preservation**: Keep existing unit/integration tests; add tests for new integrations

## Key Decisions

| Decision | Rationale | Outcome |
|----------|-----------|---------|
| LaunchService in Launcher.Core (Option B) | Separates local execution from remote data; uses JavaRuntimeSelector + ProcessManager abstractions | — Pending |
| Real ILauncherApi as HTTP client to backend | Backend already has provider infrastructure; launcher consumes via same contract | — Pending |
| Four-phase MVP structure | Vertical slices delivering end-to-end capability incrementally | — Pending |
| No CurseForge API key requirement for v1 | Network provider works without credentials; CurseForge is optional enhancement | — Pending |
| Preserve existing NullLauncherApi pattern | Explicit PlatformUnsupported errors surface missing implementation cleanly | — Pending |

## Evolution

This document evolves at phase transitions and milestone boundaries.

**After each phase transition** (via `/gsd-transition`):
1. Requirements invalidated? → Move to Out of Scope with reason
2. Requirements validated? → Move to Validated with phase reference
3. New requirements emerged? → Add to Active
4. Decisions to log? → Add to Key Decisions
5. "What This Is" still accurate? → Update if drifted

**After each milestone** (via `/gsd-complete-milestone`):
1. Full review of all sections
2. Core Value check — still the right priority?
3. Audit Out of Scope — reasons still valid?
4. Update Context with current state

---
*Last updated: 2026-10-04 after initialization*