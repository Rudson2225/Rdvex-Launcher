# Roadmap: RedeNerd Launcher

## Overview

Four vertical slices delivering the end-to-end launcher flow: backend API exposes catalogue endpoints → Launcher.Core consumes them via real HTTP client → Launcher.Core launches Minecraft locally via JavaRuntimeSelector + ProcessManager → Desktop Avalonia UI drives the full install/verify/launch cycle with a real Network modpack.

## Phases

**Phase Numbering:**
- Integer phases (1, 2, 3): Planned milestone work
- Decimal phases (2.1, 2.2): Urgent insertions (marked with INSERTED)

Decimal phases appear between their surrounding integers in numeric order.

- [ ] **Phase 1: API Catalogue Endpoints** - Backend exposes SearchModpacks, GetModpack, GetVersions, GetManifest endpoints using existing provider infrastructure
- [ ] **Phase 2: Real ILauncherApi + LauncherCore Integration** - Launcher.Core fetches catalogue and manifests from backend via real HTTP implementation
- [ ] **Phase 3: LauncherCore LaunchService + ProcessManager** - Launcher.Core launches Minecraft locally using JavaRuntimeSelector and ProcessManager
- [ ] **Phase 4: Desktop UI Integration + End-to-End Test** - Desktop Avalonia UI drives full flow via LauncherCore; real modpack installs and launches

## Phase Details

### Phase 1: API Catalogue Endpoints

**Goal**: Backend exposes SearchModpacks, GetModpack, GetVersions, GetManifest endpoints using existing provider infrastructure (NetworkProvider, CurseForgeProvider, ProviderExecutor) with canonical domain types — no provider vocabulary leaks into API contracts
**Depends on**: Nothing (first phase)
**Requirements**: CAT-01, CAT-02, CAT-03, CAT-04, CAT-05, CAT-06
**Success Criteria** (what must be TRUE):
  1. GET /api/modpacks/search returns merged results from Network and CurseForge providers
  2. GET /api/modpacks/{id} returns ModpackProject with correct canonical structure
  3. GET /api/modpacks/{id}/versions returns ModpackVersion list with files, hashes, URLs
  4. GET /api/modpacks/{id}/versions/{versionId}/manifest returns LauncherManifest-compatible JSON
  5. All endpoints use existing provider infrastructure (NetworkProvider, CurseForgeProvider, ProviderExecutor)
  6. No provider vocabulary leaks into API contracts

**Plans**: 2/3 plans executed

Plans:
- [x] 01-01: Implement SearchModpacks endpoint with merged provider results
- [x] 01-02: Implement GetModpack, GetVersions, GetManifest endpoints
- [ ] 01-03: Verify canonical types, no provider leakage, integration test with Network provider

### Phase 2: Real ILauncherApi + LauncherCore Integration

**Goal**: Launcher.Core can fetch catalogue and manifests from backend via real HTTP implementation (HttpLauncherApi), with LauncherCore.Options.Api wired to real implementation instead of NullLauncherApi
**Depends on**: Phase 1
**Requirements**: CORE-01, CORE-02, CORE-03, CORE-04
**Success Criteria** (what must be TRUE):
  1. Real ILauncherApi implementation (HttpLauncherApi) calls backend endpoints
  2. LauncherCore.Options.Api wired to HttpLauncherApi (not NullLauncherApi)
  3. FetchManifestAsync returns LauncherManifest that InstanceInstaller accepts
  4. ModpackVersion from backend converted to LauncherManifest with correct paths, hashes, URLs, sizes
  5. Integration test: LauncherCore.FetchManifestAsync → InstanceInstaller.InstallAsync works

**Plans**: 3 plans

Plans:
- [ ] 02-01: Implement HttpLauncherApi with typed HTTP client calling backend endpoints
- [ ] 02-02: Wire LauncherCore.Options.Api to HttpLauncherApi; remove NullLauncherApi default
- [ ] 02-03: Implement ModpackVersion → LauncherManifest conversion; integration test with InstanceInstaller

### Phase 3: LauncherCore LaunchService + ProcessManager

**Goal**: Launcher.Core can launch Minecraft locally using JavaRuntimeSelector and ProcessManager abstractions, with ProcessManager registered in LauncherCore options
**Depends on**: Phase 2
**Requirements**: LAUNCH-01, LAUNCH-02, LAUNCH-03, LAUNCH-04, LAUNCH-05, LAUNCH-06, LAUNCH-07
**Success Criteria** (what must be TRUE):
  1. LaunchService in Launcher.Core.Application.Instances implements ILaunchService
  2. LaunchService uses JavaRuntimeSelector to resolve Java for instance's JavaMajorVersion
  3. LaunchService builds classpath from instance libraries/ and versions/
  4. LaunchService resolves main class from loader.json or falls back to vanilla
  5. LaunchService starts JVM via ProcessManager with correct arguments and working directory
  6. ProcessManager registered in LauncherCore options (uncomment in Program.cs)
  7. Unit test: LaunchService.LaunchAsync returns InstanceLaunchResult with PID

**Plans**: 3 plans

Plans:
- [ ] 03-01: Implement LaunchService with JavaRuntimeSelector integration and classpath building
- [ ] 03-02: Implement main class resolution (loader.json fallback) and ProcessManager JVM launch
- [ ] 03-03: Register ProcessManager in LauncherCore options; unit test LaunchAsync returns PID

### Phase 4: Desktop UI Integration + End-to-End Test

**Goal**: Desktop Avalonia UI drives full flow via LauncherCore; real modpack installs and launches end-to-end
**Depends on**: Phase 3
**Requirements**: UI-01, UI-02, UI-03, UI-04, UI-05, E2E-01, E2E-02, E2E-03, E2E-04, E2E-05
**Success Criteria** (what must be TRUE):
  1. MainWindowViewModel loads instances via LauncherCore.ListInstancesAsync
  2. MainWindowViewModel subscribes to LauncherCore.Events for progress updates
  3. MainWindowViewModel triggers InstallAsync with manifest from FetchManifestAsync
  4. MainWindowViewModel triggers LaunchAsync for installed instance
  5. Real Network modpack installs successfully via UI
  6. Installed instance verifies clean (InstanceVerifier.IsHealthy = true)
  7. Installed instance launches Minecraft (PID returned, process stays alive)
  8. Saves/ preserved across operations; rollback works on failure

**Plans**: 4 plans
**UI hint**: yes

Plans:
- [ ] 04-01: Wire MainWindowViewModel to LauncherCore.ListInstancesAsync and Events
- [ ] 04-02: Implement InstallAsync trigger with FetchManifestAsync integration
- [ ] 04-03: Implement LaunchAsync trigger for installed instances
- [ ] 04-04: End-to-end test: Network modpack search → install → verify → launch; validate saves/ rollback

## Progress

**Execution Order:**
Phases execute in numeric order: 1 → 2 → 3 → 4

| Phase | Plans Complete | Status | Completed |
|-------|----------------|--------|-----------|
| 1. API Catalogue Endpoints | 2/3 | In Progress|  |
| 2. Real ILauncherApi + LauncherCore Integration | 0/3 | Not started | - |
| 3. LauncherCore LaunchService + ProcessManager | 0/3 | Not started | - |
| 4. Desktop UI Integration + End-to-End Test | 0/4 | Not started | - |
