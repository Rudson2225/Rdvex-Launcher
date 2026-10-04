---
last_mapped_commit: 754ab5481510dfb07535dfee8daf0e1059f5594b
last_mapped_at: 2026-10-04
---
# Testing Patterns

**Analysis Date:** 2026-10-04

## Test Framework

**Runner:**
- xUnit v3 (`xunit.v3` package)
- Native Microsoft.Testing.Platform runner (no VSTest bridge)
- `<OutputType>Exe</OutputType>` in all test projects
- `dotnet test` executes test assemblies directly

**Assertion Library:**
- FluentAssertions (`FluentAssertions` package)
- Syntax: `result.Should().BeEquivalentTo(expected)`, `action.Should().ThrowAsync<InvalidOperationException>()`

**Mocking:**
- NSubstitute (`NSubstitute` package) for interface mocks
- Custom stubs/fakes for infrastructure (see `StubHttpMessageHandler`, `FakeDownloadManager`, `LocalArtifactServer`)

**Test Data Generation:**
- Bogus (`Bogus` package) available in Unit/Integration tests
- Inline data via `[Theory]`/`[InlineData]` for deterministic cases
- Hand-crafted domain objects for complex scenarios

**Run Commands:**

```bash

# All tests

dotnet test RedeNerd.sln

# Unit tests only

dotnet test tests/Unit/RedeNerd.UnitTests.csproj

# Integration tests only

dotnet test tests/Integration/RedeNerd.IntegrationTests.csproj

# Launcher Core tests

dotnet test tests/Launcher/RedeNerd.Launcher.Core.Tests/RedeNerd.Launcher.Core.Tests.csproj

# Contract tests

dotnet test tests/Contracts/RedeNerd.ProviderContractTests.csproj

# Watch mode (via test.sh)

./scripts/test.sh --watch

# Coverage (requires coverlet)

dotnet test --collect:"XPlat Code Coverage"
```

## Test File Organization

**Location:**
- Unit: `tests/Unit/{Layer}/{Feature}/` (e.g., `tests/Unit/Instances/JavaRuntimeResolverTests.cs`)
- Integration: `tests/Integration/` (shared fixtures, collection-scoped)
- Contracts: `tests/Contracts/` (provider contract verification)
- Launcher: `tests/Launcher/RedeNerd.Launcher.Core.Tests/{Feature}/`

**Naming:**
- `{Type}Tests.cs` for unit tests (`JavaRuntimeResolverTests.cs`)
- `{Feature}GateTests.cs` / `{Feature}Tests.cs` for integration (`ModLoaderGateTests.cs`, `AuthenticationFlowTests.cs`)
- `{Provider}ContractTests.cs` for contracts (`ModpackProviderContract.cs`)

**Structure:**

```
tests/
├── Unit/
│   ├── Instances/
│   ├── Providers/
│   ├── Domain/
│   └── Identity/
├── Integration/
│   ├── Harness.cs              # Shared test infrastructure
│   ├── AuthApiFixture.cs       # API + DB fixture
│   ├── PostgresFixture.cs      # PostgreSQL lifecycle
│   ├── RateLimitFixture.cs     # Rate limiting test support
│   └── *.cs                    # Test classes
├── Contracts/
│   ├── ModpackProviderContract.cs
│   ├── NetworkProviderContract.cs
│   └── ReferenceProviderContractTests.cs
└── Launcher/
    └── RedeNerd.Launcher.Core.Tests/
        ├── Support/
        │   ├── TestWorkspace.cs
        │   ├── StubPlatform.cs
        │   ├── FakeDownloadManager.cs
        │   └── TestData.cs
        └── {Feature}/
```

## Test Structure

**Suite Organization:**

```csharp
namespace RedeNerd.UnitTests.Instances;  // or RedeNerd.IntegrationTests

/// <summary>
/// Tests for <see cref="JavaRuntimeResolver"/> Java detection and Adoptium provisioning.
/// </summary>
public sealed class JavaRuntimeResolverTests
{
    [Fact]
    public async Task DetectRuntimesAsync_returns_empty_list_when_no_java_found()
    {
        // Arrange
        var resolver = CreateResolver(new StubHttpMessageHandler(), NoJavaOptions());

        // Act
        var result = await resolver.DetectRuntimesAsync(TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    // Private helpers at bottom
    private static JavaRuntimeResolver CreateResolver(...) { ... }
    private sealed class StubHttpMessageHandler : HttpMessageHandler { ... }
}
```

**Patterns:**
- `sealed` test classes (no inheritance)
- Descriptive names: `MethodName_Scenario_ExpectedResult`
- `TestContext.Current.CancellationToken` for async operations
- `IAsyncLifetime` for async setup/teardown (`InitializeAsync`, `DisposeAsync`)
- Collection fixtures for shared expensive resources (`[Collection(ApiTestGroup.Name)]`)

**Setup/Teardown:**
- Unit: Inline in test or private factory methods (`CreateResolver`, `NoJavaOptions`)
- Integration: Fixtures implementing `IAsyncLifetime` (`AuthApiFixture`, `PostgresFixture`)
- Per-test isolation: `ResetAsync` clears DB, reseeds reference data
- Temp directories: Created in constructor, cleaned in `Dispose()` with exception swallowing

## Mocking

**Framework:** NSubstitute + custom stubs

**Patterns:**

1. **Interface Mocks (NSubstitute):**
   ```csharp
   var logger = NullLogger<JavaRuntimeResolver>.Instance;  // or Substitute.For<ILogger<T>>()
   var options = Options.Create(new JavaResolverOptions { ... });
   var httpClient = new HttpClient(Substitute.For<HttpMessageHandler>());
   ```

2. **Custom Stub Classes (preferred for complex behavior):**
   - `StubHttpMessageHandler` (lines 234-256 in `JavaRuntimeResolverTests.cs`): Tracks request count, configurable status code
   - `FakeDownloadManager` (`TestWorkspace.cs`): In-memory file serving via `Dictionary<string, string>`
   - `LocalArtifactServer` (`Harness.cs`): HTTP server serving test artifacts with controlled responses
   - `SingleProjectRegistry` / `StubProvider` (`Harness.cs` lines 329-390): Implements `IModpackProviderRegistry`/`IModpackProvider` with canned data

3. **Real Implementations (preferred when fast/reliable):**
   - Real `FileDownloadCache` on temp directory
   - Real `PhysicalFileSystem` / `SystemFileSystem`
   - Real `HashingService` / `StreamingHashVerifier`
   - Real `DownloadManager` with real queue/downloader
   - Real PostgreSQL via `PostgresFixture` (Testcontainers)

**What to Mock:**
- External HTTP calls (providers, Adoptium API)
- Time (`IClock` / `TestClock` for deterministic time)
- File system only when testing path logic, not IO behavior
- External processes (`SystemProcessExecutor` → `StubProcessExecutor`)

**What NOT to Mock:**
- Domain logic (test real `VersionComparer`, `ModpackId`, `DependencyResolver`)
- Database (real PostgreSQL in integration tests)
- Download engine (real implementation with `LocalArtifactServer`)
- Crypto (`SHA512`, `Argon2id` — test real implementations)

## Fixtures and Factories

**Test Data:**

```csharp
// Inline theory data
[Theory]
[InlineData("1.0.0", "1.0.0", 0)]
[InlineData("1.10.2", "1.9.4", 1)]
public void Compare_orders_versions_numerically(string a, string b, int expected)

// Hand-crafted domain objects
var fabricApi = new ModpackVersion
{
    ProjectId = ModpackId.Create(ModpackSource.Network, "fabric-api", "network"),
    ExternalVersionId = "0.98",
    // ...
};

// TestClock for time control (tests/Unit/Providers/TestClock.cs)
var clock = new TestClock(DateTimeOffset.UtcNow);
```

**Fixtures Location:**
- `tests/Integration/PostgresFixture.cs` — Testcontainers PostgreSQL, unique DB per test run
- `tests/Integration/AuthApiFixture.cs` — `WebApplicationFactory<Program>` + DB, per-test reset
- `tests/Integration/RateLimitFixture.cs` — Rate limiting test helpers
- `tests/Contracts/PostgresFixture.cs` — Separate instance for contract tests
- `tests/Launcher/.../Support/TestWorkspace.cs` — Full launcher service graph on temp directory

**Fixture Pattern (AuthApiFixture):**

```csharp
public sealed class AuthApiFixture : IAsyncLifetime
{
    public PostgresFixture Postgres { get; } = new();
    public ApiFactory Factory { get; private set; }
    public HttpClient Client { get; private set; }

    public async ValueTask InitializeAsync()
    {
        await Postgres.InitializeAsync();
        ApiFactory.PublishConfiguration(Postgres.ConnectionString);
        Factory = new ApiFactory();
        Client = Factory.CreateClient();
        await ResetAsync();
    }

    public async ValueTask DisposeAsync() { /* dispose client, factory, postgres */ }

    public async Task ResetAsync()
    {
        await Postgres.ResetAsync();  // Respawn truncates all tables
        await Factory.SeedReferenceDataAsync();  // Re-seed provider states
        Client.DefaultRequestHeaders.Remove("Authorization");
    }

    // Helper methods: CreateAnonymousClientAsync, CreateSignedInClientAsync, RegisterAsync, LoginAsync...
}
```

## Coverage

**Requirements:** None enforced in CI (no coverage threshold in `.csproj` or build scripts)

**View Coverage:**

```bash

# Generate coverage report

dotnet test --collect:"XPlat Code Coverage" --results-directory ./coverage

# ReportGenerator (if installed)

reportgenerator -reports:"./coverage/**/coverage.cobertura.xml" -targetdir:"./coverage/report"
```

## Test Types

**Unit Tests:**
- Scope: Single class/method, fast (< 100ms)
- Dependencies: Mocked/stubbed (NSubstitute, custom stubs)
- Location: `tests/Unit/`
- Examples: `JavaRuntimeResolverTests`, `VersionComparerTests`, `TokenBucketRateLimiterTests`

**Integration Tests:**
- Scope: Multiple layers, real infrastructure
- Dependencies: Real PostgreSQL (Testcontainers), real HTTP pipeline (`WebApplicationFactory`), real download engine
- Location: `tests/Integration/`
- Collection: `[Collection(ApiTestGroup.Name)]` shares `AuthApiFixture` (one DB, one host per test class)
- Examples: `AuthenticationFlowTests`, `ModLoaderGateTests`, `DownloadEngineTests`

**Contract Tests:**
- Scope: Provider implementations against shared contract
- Dependencies: Real providers (CurseForge, Network) or reference implementation
- Location: `tests/Contracts/`
- Pattern: `ModpackProviderContract` abstract base, concrete `ReferenceProviderContractTests`, `CurseForgeProviderContractTests` (if exists)
- Examples: `ReferenceProviderContractTests.cs`, `ModpackProviderContract.cs`

**E2E Tests:**
- Not a separate category; covered by integration tests with full stack
- Launcher Core tests (`tests/Launcher/`) are E2E for desktop app logic

**Architecture Tests:**
- None detected (no NetArchTest or similar)

## Common Patterns

**Async Testing:**

```csharp
[Fact]
public async Task MethodName_Scenario_ExpectedResult()
{
    var ct = TestContext.Current.CancellationToken;
    var result = await sut.MethodAsync(ct);
    result.Should().BeEquivalentTo(expected);
}
```

**Error Testing:**

```csharp
[Fact]
public async Task Method_Throws_WhenCondition()
{
    var act = async () => await sut.MethodAsync(badInput, ct);
    await act.Should().ThrowAsync<InvalidOperationException>()
        .WithMessage("*expected message*");
}
```

**Exception Message Verification:**

```csharp
var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(ct);
Assert.Equal("reuso-detectado", problem!.Type?.Split('/').Last());
```

**Collection Fixtures (shared context):**

```csharp
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ApiTestGroup : ICollectionFixture<AuthApiFixture>
{
    public const string Name = "API tests";
}
```

**Test-Specific Subclasses (Harness pattern):**

```csharp
private sealed class Harness : IDisposable
{
    public Harness() { /* wire real services on temp dir */ }
    public ModLoaderInstaller Installer { get; }
    public string Destination { get; }
    public void Dispose() { /* cleanup temp dir */ }
}
```

**Database Verification:**

```csharp
await fixture.Factory.WithDbAsync(async db =>
{
    var user = await db.Users.SingleAsync(ct);
    Assert.Equal("ana", user.UserName);
});
```

**Cookie/Token Handling:**

```csharp
// Browser-like client (keeps cookies)
var browserClient = fixture.CreateBrowserClient();

// Anonymous client (no cookies, no redirects)
var anonClient = fixture.CreateAnonymousClientAsync();

// Manual cookie extraction for replay tests
var cookie = AuthApiFixture.ReadRefreshCookie(response);
await AuthApiFixture.RefreshAsync(attackerClient, cookie, ct);
```

---

*Testing analysis: 2026-10-04*
