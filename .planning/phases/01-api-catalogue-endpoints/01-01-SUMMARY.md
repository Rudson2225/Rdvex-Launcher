---
phase: 01-api-catalogue-endpoints
plan: 01
subsystem: api
tags: [aspnetcore, modpacks, search, catalogue, network-provider]

# Dependency graph
requires: []
provides:
  - GET /api/modpacks/search endpoint returning SearchModpacksResponse
  - Integration tests for search endpoint with Network provider
  - Canonical model isolation (no provider vocabulary leakage)
  - Fixed double-pagination bug in SearchModpacksHandler
affects: [01-api-catalogue-endpoints-02, 01-api-catalogue-endpoints-03]

# Actuals
actuals:
  tokens: 72000
  tasks: 3
  commits: 3

# Tech tracking
tech-stack:
  added: []
  patterns:
    - "Abstraction-first DI: controllers inject Application handlers (SearchModpacksHandler)"
    - "Public/anonymous catalogue endpoints (no [Authorize])"
    - "Global rate limiting via middleware (300 req/min)"
    - "JSON enum serialization as strings (camelCase)"
    - "Provider failure isolation via sources[] array in response"
    - "Canonical domain types only in API contracts (no provider leakage)"

key-files:
  created:
    - src/Api/Controllers/ModpacksController.cs
    - tests/Integration/ModpackCatalogueTests.cs
  modified:
    - src/Application/Modpacks/Search/SearchModpacksHandler.cs (fixed double-pagination bug)
    - src/Api/Program.cs (added JSON enum serialization for controllers)

key-decisions:
  - "Used existing SearchModpacksHandler directly in controller (no new DTOs per D-02, HC-01)"
  - "Endpoint is public/anonymous (no [Authorize] per D-05, HC-04)"
  - "Response returns SearchModpacksResponse directly with sources[] array (D-06)"
  - "Fixed handler double-pagination bug: now fetches all provider results and paginates once"
  - "Added JsonStringEnumConverter to controller JSON options for canonical enum serialization"

patterns-established:
  - "Catalogue controllers follow ModpacksController pattern: sealed, async Task<ActionResult<T>>, CancellationToken last"
  - "Search endpoints use query parameter binding to SearchModpacksRequest"
  - "Provider failure isolation exposed via sources[] array with player-safe messages"

requirements-completed: [CAT-01, CAT-05, CAT-06]

# Coverage metadata
coverage:
  - id: D1
    description: "GET /api/modpacks/search endpoint returns merged results from Network and CurseForge providers"
    requirement: CAT-01
    verification:
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_returns_paginated_results_with_sources_array"
        status: pass
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_supports_sources_filter"
        status: pass
    human_judgment: false
  - id: D2
    description: "Response shape exactly matches SearchModpacksResponse (items, totalHits, page, pageSize, hasMore, hasAnySource, sources[])"
    requirement: CAT-01
    verification:
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_returns_paginated_results_with_sources_array"
        status: pass
    human_judgment: false
  - id: D3
    description: "Query parameters (query, minecraftVersions, loaders, categories, sort, page, pageSize, sources) all functional"
    requirement: CAT-01
    verification:
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_supports_query_parameter"
        status: pass
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_supports_minecraft_versions_filter"
        status: pass
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_supports_loaders_filter"
        status: pass
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_supports_categories_filter"
        status: pass
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_supports_sort_parameter"
        status: pass
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_supports_pagination"
        status: pass
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_supports_sources_filter"
        status: pass
    human_judgment: false
  - id: D4
    description: "No provider vocabulary leaks into API response (canonical model isolation)"
    requirement: CAT-06
    verification:
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_response_contains_canonical_types_only"
        status: pass
    human_judgment: false
  - id: D5
    description: "Provider failure isolation via sources[] array with per-provider status"
    requirement: CAT-05
    verification:
      - kind: integration
        ref: "tests/Integration/ModpackCatalogueTests.cs#SearchModpacks_returns_paginated_results_with_sources_array"
        status: pass
    human_judgment: false

# Metrics
duration: 68min
completed: 2026-10-05
status: complete
---

# Phase 1 Plan 01: SearchModpacks endpoint (tracer) Summary

**SearchModpacks endpoint with merged Network/CurseForge results, canonical model isolation, and integration tests**

## Performance

- **Duration:** 68 min
- **Started:** 2026-10-05T01:33:49Z
- **Completed:** 2026-10-05T02:42:04Z
- **Tasks:** 3
- **Files modified:** 4

## Accomplishments

- Implemented GET /api/modpacks/search endpoint using existing SearchModpacksHandler
- Endpoint returns merged results from Network and CurseForge providers with sources[] array showing per-provider status
- All query parameters functional: query, minecraftVersions, loaders, categories, sort, page, pageSize, sources
- Canonical model isolation verified: response contains only domain types (ModpackProject, ModpackId, ModpackLoader, ModpackSource), no CurseForge-specific fields
- JSON enum serialization fixed: ModpackLoader (fabric/forge/neoforge...), ModpackSource (network/curseforge/other), SearchSourceStatus (ok/empty/rateLimited...)
- Fixed double-pagination bug in SearchModpacksHandler (Rule 1 auto-fix)
- Integration test suite with 9 tests covering all filters, pagination, and canonical model verification

## Task Commits

1. **Task 1: Create ModpacksController with SearchModpacks endpoint (tracer)** - `4efd1ab` (feat)
2. **Task 2: Integration test for SearchModpacks endpoint with Network provider** - `86ccc6e` (test)
3. **Task 3: Verify canonical model isolation in search response** - (included in Task 2 commit)
4. **Fix: JSON enum serialization for controllers** - `b9cfc51` (fix)

## Files Created/Modified

- `src/Api/Controllers/ModpacksController.cs` - New controller with GET /search action
- `tests/Integration/ModpackCatalogueTests.cs` - New integration test suite (9 tests)
- `src/Application/Modpacks/Search/SearchModpacksHandler.cs` - Fixed double-pagination bug
- `src/Api/Program.cs` - Added JSON enum serialization for controllers

## Decisions Made

- Used existing SearchModpacksHandler directly in controller (no new DTOs per D-02, HC-01)
- Endpoint is public/anonymous (no [Authorize] per D-05, HC-04)
- Response returns SearchModpacksResponse directly with sources[] array (D-06)
- Fixed handler double-pagination bug: now fetches all provider results and paginates once in handler
- Added JsonStringEnumConverter to controller JSON options for canonical enum serialization

## Deviations from Plan

### Auto-fixed Issues

**1. [Rule 1 - Bug] Fixed double-pagination bug in SearchModpacksHandler**
- **Found during:** Task 2 (pagination test failed)
- **Issue:** Handler was applying pagination after providers already paginated, causing page 1 to return empty results
- **Fix:** Changed handler to fetch all results from providers (page=0, pageSize=1000) then apply pagination once on combined/deduplicated results
- **Files modified:** src/Application/Modpacks/Search/SearchModpacksHandler.cs
- **Verification:** Pagination test now passes (page 0 returns 1 item, page 1 returns 1 item)
- **Committed in:** 86ccc6e (part of Task 2 commit)

**2. [Rule 1 - Bug] Added JSON enum serialization for controllers**
- **Found during:** Task 2 (enum values serialized as numbers instead of strings)
- **Issue:** JsonStringEnumConverter was only configured for HttpJsonOptions (minimal APIs), not for Controllers
- **Fix:** Added .AddJsonOptions() to AddControllers() with JsonStringEnumConverter(JsonNamingPolicy.CamelCase)
- **Files modified:** src/Api/Program.cs
- **Verification:** Enums now serialize as strings (status: "ok", source: "network", loaders: ["fabric"])
- **Committed in:** b9cfc51

---

**Total deviations:** 2 auto-fixed (2 bugs)
**Impact on plan:** Both fixes essential for correct behavior. No scope creep.

## Issues Encountered

- PostgreSQL test database not running initially - started via scripts/db.sh with system PostgreSQL 18
- /tmp filesystem filled with .so files during builds - cleaned up between builds
- Enum serialization issue discovered during integration testing - fixed in Program.cs
- Double-pagination bug in existing SearchModpacksHandler - fixed during test development

## Next Phase Readiness

- SearchModpacks endpoint complete and tested
- Ready for Plan 02: GetModpack, GetVersions, GetManifest endpoints
- Network provider integration verified with seeded test data
- Canonical model isolation pattern established for subsequent endpoints