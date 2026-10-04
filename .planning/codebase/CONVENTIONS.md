---
last_mapped_commit: 754ab5481510dfb07535dfee8daf0e1059f5594b
last_mapped_at: 2026-10-04
---
<!-- refreshed: 2026-10-04 -->

# Coding Conventions

**Analysis Date:** 2026-10-04

## Naming Patterns

**Files:**
- PascalCase for all `.cs` files matching the primary type name (`ModpackProject.cs`, `JavaRuntimeResolver.cs`)
- Test files: `{Type}Tests.cs` (`JavaRuntimeResolverTests.cs`, `ModLoaderGateTests.cs`)
- Interfaces: `I` prefix (`IModLoaderProvider`, `IProviderExecutor`)

**Types:**
- Classes: PascalCase (`JavaRuntimeResolver`, `ProviderExecutor`)
- Interfaces: PascalCase with `I` prefix (`IModLoaderProvider`, `IClock`)
- Records: PascalCase (`ModpackProject`, `ModpackVersion`, `ProviderOutcome`)
- Enums: PascalCase (`ReleaseType`, `ModpackLoader`, `HashAlgorithmKind`)
- Structs: PascalCase (`ModpackId`, `FileHash`)

**Methods:**
- Public/Internal: PascalCase (`DetectRuntimesAsync`, `ExecuteAsync`, `ResolveDependenciesAsync`)
- Private: PascalCase (`CreateResolver`, `IsTransient`, `DelayAsync`)
- Async methods: `Async` suffix enforced by `.editorconfig` rule `dotnet_naming_rule.async_methods_suffix`

**Variables:**
- Private fields: `_camelCase` with underscore prefix (enforced by `.editorconfig` rule `dotnet_naming_rule.private_fields_underscore`)
- Parameters: camelCase (`cancellationToken`, `operationName`, `providerId`)
- Locals: camelCase (`started`, `attempt`, `latency`)
- Constants: PascalCase (`Password` in `AuthApiFixture`)

**Namespaces:**
- File-scoped namespaces (enforced by `.editorconfig`: `csharp_style_namespace_declarations = file_scoped:warning`)
- Pattern: `RedeNerd.{Layer}.{Feature}` (`RedeNerd.Domain.Modpacks`, `RedeNerd.Application.Providers`, `RedeNerd.Infrastructure.Providers.CurseForge`)

## Code Style

**Formatting:**
- EditorConfig: `.editorconfig` at repo root
- Indent: 4 spaces (2 for `.json`, `.yml`, `.md`, `.csproj`)
- Line endings: LF
- Charset: UTF-8
- Trim trailing whitespace: true
- Final newline: true
- Braces: Required for single-statement blocks (IDE0011 warning, disabled for EF Core migrations only)
- Expression-bodied members: Preferred for single-line methods/properties (`csharp_style_expression_bodied_methods = when_on_single_line:suggestion`, `csharp_style_expression_bodied_properties = true:suggestion`)
- `var` usage: When type is apparent (`csharp_style_var_when_type_is_apparent = true:suggestion`), not for built-in types
- New line before open brace: All (`csharp_new_line_before_open_brace = all`)

**Linting:**
- .NET Analyzers: `AnalysisLevel=latest` + `TreatWarningsAsErrors=true` (via `Directory.Build.props`)
- Key rules:
  - `CA1825`, `CA1861`, `CA1862`, `CA1859`, `CA1863`, `CA1002`, `CA1003`, `CA1819`: Disabled for EF Core migrations only
  - `CA1848`, `CA1873`: Disabled globally (logger usage pattern)
  - `CA1711`: Disabled globally (`InMemoryDownloadQueue` naming)
  - `CA2101`: Disabled globally (`HardLink` P/Invoke)
  - `IDE0011`: Disabled globally (brace-less if in recovered code)
  - `dotnet_style_require_accessibility_modifiers = for_non_interface_members:warning`
  - `dotnet_style_readonly_field = true:warning`

**Import Organization:**
- System namespaces first
- Third-party packages
- Project namespaces (`RedeNerd.*`)
- Global usings via `<Using Include="Xunit" />` in test projects

**Path Aliases:**
- None detected; full namespace paths used throughout

## Error Handling

**Patterns:**

1. **Result Types over Exceptions** — `ProviderOutcome<T>` returned from `ProviderExecutor.ExecuteAsync` instead of throwing for expected provider failures (timeouts, 429, 5xx). See `src/Application/Providers/ProviderExecutor.cs:28-152`.

2. **Structured Failure Classification** — Exceptions classified as transient vs. permanent:
   - Transient: `HttpRequestException` (no status code), `TaskCanceledException`, `IOException`, 5xx, 408, 502-504, 507
   - Non-transient: 4xx (except 429), `ProviderRateLimitException` handled separately
   - See `ProviderExecutor.IsTransient` and `IsTransientStatus` (lines 164-210)

3. **Circuit Breaker** — Per-provider circuit breaker in `ProviderExecutor` (lines 234-278): opens after `CircuitBreakerThreshold` (default 5) consecutive failures, stays open for `CircuitBreakerBreakDuration` (default 30s).

4. **Retry with Full Jitter** — Exponential backoff with full jitter (`DelayAsync`, lines 221-232): prevents thundering herd when multiple clients retry simultaneously.

5. **Timeout Budgets** — Two timeouts: per-request (`RequestTimeout`, default 20s) and total call budget (`Timeout`, default 45s) including retries.

6. **Rate Limit Respect** — `ProviderRateLimitException` carries `RetryAfter`; never retried automatically (would ignore provider's schedule). See catch at lines 104-121.

7. **Cancellation Propagation** — `OperationCanceledException` from caller's token re-thrown immediately (line 83-86); provider timeout uses linked `CancellationTokenSource`.

8. **Argument Validation** — `ArgumentNullException.ThrowIfNull` at method entry (lines 34-35).

9. **Domain Validation** — Records use `required` init properties; constructors not used for validation.

## Logging

**Framework:** Serilog with compact JSON formatter (`RenderedCompactJsonFormatter`)

**Configuration:** `Program.cs` lines 47-67:
- Minimum level: Information
- Overrides: `Microsoft.AspNetCore` → Warning, `Microsoft.EntityFrameworkCore.Database.Command` → Warning
- Enrichers: `FromLogContext`, `WithProperty("Application", "RedeNerd.Api")`, `RedactingEnricher`
- Output: Console (JSON)

**Redaction Enricher** (`src/Infrastructure/Logging/RedactingEnricher.cs`):
- Walks every log event property tree
- Replaces values where property name matches sensitive patterns (`SecretRedaction.IsSensitive`)
- Catches destructured objects by inspecting rendered form
- Placeholder: `SecretRedaction.Placeholder` (`"***REDACTED***"`)

**Request Logging** (`Program.cs` lines 139-150):
- `UseSerilogRequestLogging` with correlation ID enrichment
- Level: Error for 5xx/exceptions, Debug otherwise
- Diagnostic context: `CorrelationId`, `RequestHost`

**Logger Injection:** `ILogger<T>` via DI; `NullLogger<T>.Instance` in tests

## Comments

**When to Comment:**
- Architecture decisions (why this pattern, not that) — see `Program.cs` lines 18-33, 40-46, 118-134, 206-219
- Non-obvious constraints (security, correctness) — e.g., CORS no credentials (line 106-109), forward headers security (lines 119-134)
- Phase references (FASE 7, §16) linking to project docs
- Test intent explaining *why* not *what* — e.g., `Harness.cs` lines 17-23, 62-65

**XML Docs:**
- Public APIs: `<summary>`, `<param>`, `<returns>`, `<remarks>` with cross-references (`<see cref="..."/>`)
- Internal/test: minimal or none

**Inline Comments:**
- Rare; used for algorithmic nuances (full jitter explanation line 223-224)
- Not used for "what" — code is self-documenting

## Function Design

**Size:**
- Small, single-responsibility methods (20-50 lines typical)
- `ProviderExecutor.ExecuteAsync` ~125 lines but single coherent flow
- Private helpers extracted for clarity (`IsTransient`, `Describe`, `DelayAsync`, `RecordSuccess/Failure`)

**Parameters:**
- Dependencies via constructor (DI)
- Operation as `Func<CancellationToken, Task<T>>` for executor pattern
- `CancellationToken` last parameter, default `= default`
- Options via `IOptions<T>` pattern

**Return Values:**
- `Task<T>` for async
- Result types (`ProviderOutcome<T>`) for operations with expected failures
- `void` only for fire-and-forget (rare)
- Records for DTOs/results (`ProviderOutcome`, `ModpackProject`, `ModLoaderRelease`)

**Modifiers:**
- `sealed` by default for classes (`ProviderExecutor`, `JavaRuntimeResolver`, test classes)
- `readonly` fields enforced (`.editorconfig`)
- `required` init properties on records

## Module Design

**Exports:**
- Public types in layer root or feature folders
- Interfaces in `Application/Abstractions` or feature `Abstractions` folders
- Extension methods: `{Layer}ServiceCollectionExtensions.cs` (`AddApplication`, `AddInfrastructure`, `AddModpackProviders`)

**Barrel Files:**
- None; explicit imports preferred

**Layer Boundaries:**
- Domain: Pure, no external deps (`RedeNerd.Domain`)
- Application: Interfaces + orchestration (`RedeNerd.Application`)
- Infrastructure: Implementations (`RedeNerd.Infrastructure`)
- Api: HTTP hosts, controllers, middleware (`RedeNerd.Api`)

**Dependency Direction:**
- Domain ← Application ← Infrastructure
- Api references all
- Tests reference Application + Infrastructure (+ Api for integration)

---

*Convention analysis: 2026-10-04*
