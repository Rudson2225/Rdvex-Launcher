# Requirements: RedeNerd Launcher

**Defined:** 2026-10-04
**Core Value:** A working end-to-end flow: catalogue → select modpack → get manifest → resolve dependencies → download → install → verify → launch Minecraft — using existing components without reimplementation.

## v1 Requirements

### API Catalogue

- [x] **CAT-01**: User can search modpacks via GET /api/modpacks/search with query, version, loader filters
- [ ] **CAT-02**: User can get modpack detail via GET /api/modpacks/{modpackId}
- [ ] **CAT-03**: User can list versions via GET /api/modpacks/{modpackId}/versions
- [ ] **CAT-04**: User can get version manifest via GET /api/modpacks/{modpackId}/versions/{versionId}/manifest
- [x] **CAT-05**: Search returns results from both Network and CurseForge providers (when configured)
- [x] **CAT-06**: API responses use canonical domain types (ModpackProject, ModpackVersion, ModpackFile) — no provider leakage

### Launcher Core Integration

- [ ] **CORE-01**: Real ILauncherApi implementation calls backend HTTP endpoints for SearchModpacks, GetModpack, GetVersions, GetManifest
- [ ] **CORE-02**: LauncherCore.Options.Api wired to real implementation (not NullLauncherApi)
- [ ] **CORE-03**: LauncherCore.FetchManifestAsync returns LauncherManifest compatible with InstanceInstaller
- [ ] **CORE-04**: ModpackVersion from backend converted to LauncherManifest with correct paths, hashes, URLs

### Launch Service

- [ ] **LAUNCH-01**: Launcher.Core LaunchService implements ILaunchService using JavaRuntimeSelector and ProcessManager
- [ ] **LAUNCH-02**: LaunchService resolves Java for instance's JavaMajorVersion requirement
- [ ] **LAUNCH-03**: LaunchService builds classpath from instance libraries/ and versions/
- [ ] **LAUNCH-04**: LaunchService resolves main class from loader.json or falls back to vanilla
- [ ] **LAUNCH-05**: LaunchService starts JVM via ProcessManager with correct arguments and working directory
- [ ] **LAUNCH-06**: ProcessManager registered in LauncherCore options (uncomment in Program.cs)
- [ ] **LAUNCH-07**: Launch returns InstanceLaunchResult with PID on success, typed error on failure

### Desktop UI Integration

- [ ] **UI-01**: MainWindowViewModel loads instances via LauncherCore.ListInstancesAsync
- [ ] **UI-02**: MainWindowViewModel subscribes to LauncherCore.Events for install/update/repair/verify progress
- [ ] **UI-03**: MainWindowViewModel can trigger InstallAsync via LauncherCore with manifest from FetchManifestAsync
- [ ] **UI-04**: MainWindowViewModel can trigger LaunchAsync via LauncherCore for installed instance
- [ ] **UI-05**: Progress events update UI (progress bars, status text) without blocking

### End-to-End Validation

- [ ] **E2E-01**: Real modpack from Network provider installs successfully via desktop UI
- [ ] **E2E-02**: Installed instance verifies clean (InstanceVerifier reports IsHealthy)
- [ ] **E2E-03**: Instanced instance launches Minecraft process (PID returned, process stays alive)
- [ ] **E2E-04**: Saves/ directory preserved across install/update/repair operations
- [ ] **E2E-05**: Rollback works: failed install leaves previous instance intact

## v2 Requirements

### API Enhancements

- **CAT-07**: User can get news via GET /api/news
- **CAT-08**: User can get servers via GET /api/servers
- **CAT-09**: User can get community links via GET /api/community

### Launcher Enhancements

- **CORE-05**: Instance update flow via UI (check for updates, download diff, apply)
- **CORE-06**: Instance repair flow via UI (verify → repair broken files)
- **LAUNCH-08**: Java auto-install when no compatible runtime found (via JavaRuntimeSelector + IJavaManager.InstallAsync)
- **LAUNCH-09**: Microsoft OAuth (PKCE) account support
- **UI-06**: Modpack catalogue browser in desktop UI (search, filter, select, install)

### Platform Expansion

- **PLAT-01**: Windows platform adapters (WindowsFileSystem, WindowsJavaManager, WindowsProcessManager, WindowsAccountManager)
- **PLAT-02**: macOS platform adapters

## Out of Scope

| Feature | Reason |
|---------|--------|
| Android launcher | Separate platform, different adapters, not v1 |
| Administrative panel | Backend-only concern, not launcher |
| Real-time chat | Not core to launcher value |
| Video posts in catalogue | Out of scope |
| React frontend changes | This is desktop launcher project |
| CurseForge API key requirement | Network provider works without; CurseForge optional |

## Traceability

| Requirement | Phase | Status |
|-------------|-------|--------|
| CAT-01 | Phase 1 | Complete |
| CAT-02 | Phase 1 | Pending |
| CAT-03 | Phase 1 | Pending |
| CAT-04 | Phase 1 | Pending |
| CAT-05 | Phase 1 | Complete |
| CAT-06 | Phase 1 | Complete |
| CORE-01 | Phase 2 | Pending |
| CORE-02 | Phase 2 | Pending |
| CORE-03 | Phase 2 | Pending |
| CORE-04 | Phase 2 | Pending |
| LAUNCH-01 | Phase 3 | Pending |
| LAUNCH-02 | Phase 3 | Pending |
| LAUNCH-03 | Phase 3 | Pending |
| LAUNCH-04 | Phase 3 | Pending |
| LAUNCH-05 | Phase 3 | Pending |
| LAUNCH-06 | Phase 3 | Pending |
| LAUNCH-07 | Phase 3 | Pending |
| UI-01 | Phase 4 | Pending |
| UI-02 | Phase 4 | Pending |
| UI-03 | Phase 4 | Pending |
| UI-04 | Phase 4 | Pending |
| UI-05 | Phase 4 | Pending |
| E2E-01 | Phase 4 | Pending |
| E2E-02 | Phase 4 | Pending |
| E2E-03 | Phase 4 | Pending |
| E2E-04 | Phase 4 | Pending |
| E2E-05 | Phase 4 | Pending |

**Coverage:**
- v1 requirements: 22 total
- Mapped to phases: 22
- Unmapped: 0 ✓

---
*Requirements defined: 2026-10-04*
*Last updated: 2026-10-04 after initial definition*
