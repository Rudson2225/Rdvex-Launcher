# Phase 02: Real ILauncherApi + LauncherCore Integration - Pattern Map

**Mapped:** 2026-10-05
**Files analyzed:** 8 new/modified files
**Analogs found:** 6 / 8

## File Classification

| New/Modified File | Role | Data Flow | Closest Analog | Match Quality |
|-------------------|------|-----------|----------------|---------------|
| `apps/launcher/Rdvex.Launcher.Core/Abstractions/Api/HttpLauncherApi.cs` | service | request-response | `apps/launcher/Rdvex.Launcher.Core/Infrastructure/Downloads/HttpDownloadManager.cs` | exact |
| `apps/launcher/Rdvex.Launcher.Desktop/appsettings.json` | config | N/A | `src/Api/appsettings.json` (backend) | role-match |
| `apps/launcher/Rdvex.Launcher.Desktop/Program.cs` | config | N/A | `src/Api/Program.cs` | role-match |
| `apps/launcher/Rdvex.Launcher.Core/Application/Manifests/ManifestConversion.cs` (reuse) | service | transform | N/A (existing) | exact |
| `apps/launcher/Rdvex.Launcher.Core/Domain/Errors/LauncherApiException.cs` (new) | model | N/A | `apps/launcher/Rdvex.Launcher.Core/Domain/Errors/LauncherException.cs` | exact |
| `apps/launcher/Rdvex.Launcher.Core/Abstractions/Api/LauncherApiException.cs` (new, if needed) | model | N/A | `apps/launcher/Rdvex.Launcher.Core/Domain/Errors/LauncherException.cs` | exact |
| Test: `tests/Integration/HttpLauncherApiTests.cs` | test | request-response | `tests/Integration/ModpackCatalogueTests.cs` | role-match |
| Test: `tests/Integration/LauncherCoreIntegrationTests.cs` | test | request-response | `tests/Integration/ModpackCatalogueTests.cs` | role-match |

## Pattern Assignments

### `apps/launcher/Rdvex.Launcher.Core/Abstractions/Api/HttpLauncherApi.cs` (service, request-response)

**Analog:** `apps/launcher/Rdvex.Launcher.Core/Infrastructure/Downloads/HttpDownloadManager.cs`

**Imports pattern** (lines 1-6):
```csharp
using System.Net.Http;
using System.Text.Json;
using Rdvex.Launcher.Core.Abstractions.Api;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Manifest;
```

**Core Pattern - Typed HttpClient with DI** (constructor + methods):
```csharp
public sealed class HttpLauncherApi : ILauncherApi
{
    private readonly HttpClient _httpClient;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ILauncherLog _log;

    public HttpLauncherApi(HttpClient httpClient, IOptions<HttpLauncherApiOptions> options, ILauncherLog log)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);

        _httpClient = httpClient;
        _log = log;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };
        
        // BaseAddress set via options
    }
}
```

**Error Handling Pattern** (from LauncherException.From, lines 90-143 in LauncherException.cs):
```csharp
private static LauncherException MapHttpError(HttpRequestException http, string operation)
{
    return new LauncherException(
        LauncherErrorCode.NetworkError,
        $"{operation}: falha de rede.",
        new Dictionary<string, string>
        {
            ["operation"] = operation,
            ["status"] = http.StatusCode?.ToString() ?? "unknown"
        },
        http);
}
```

**Retry Pattern** (D-08: exactly one retry with jitter on 5xx/timeout/429):
```csharp
private async Task<T> ExecuteWithRetryAsync<T>(
    Func<Task<T>> action,
    string operation,
    CancellationToken cancellationToken)
{
    const int maxRetries = 1;
    const int baseDelayMs = 500;
    
    for (int attempt = 0; attempt <= maxRetries; attempt++)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (attempt < maxRetries && IsTransient(ex))
        {
            var delay = TimeSpan.FromMilliseconds(baseDelayMs * Math.Pow(2, attempt) + Random.Shared.Next(0, 200));
            _log.Warning("api", $"{operation}: transient failure (attempt {attempt + 1}), retrying in {delay.TotalMilliseconds}ms: {ex.Message}");
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }
    
    throw; // Last attempt failed
}

private static bool IsTransient(HttpRequestException ex) =>
    ex.StatusCode is >= System.Net.HttpStatusCode.InternalServerError or System.Net.HttpStatusCode.TooManyRequests
    || ex.StatusCode == null; // timeout
```

### `apps/launcher/Rdvex.Launcher.Desktop/appsettings.json` (config)

**Analog:** `src/Api/appsettings.json` (backend)

**Pattern:**
```json
{
  "Api": {
    "BaseUrl": "http://localhost:5000"
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  }
}
```

### `apps/launcher/Rdvex.Launcher.Desktop/Program.cs` (config)

**Analog:** `src/Api/Program.cs` (lines 78-84, 117-122 for JSON options; lines 34-38 for Options pattern)

**AddHttpClient Pattern** (lines 78-84 adapted):
```csharp
services.AddHttpClient<HttpLauncherApi>((sp, client) =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var baseUrl = config["Api:BaseUrl"] ?? Environment.GetEnvironmentVariable("RDVEX_API_URL") ?? "http://localhost:5000";
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(30);
})
.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});

services.Configure<HttpLauncherApiOptions>(config.GetSection("Api"));
```

**Replace NullLauncherApi registration** (line 56):
```csharp
// Before:
services.AddSingleton<ILauncherApi, NullLauncherApi>();

// After:
services.AddSingleton<ILauncherApi, HttpLauncherApi>();
```

### `apps/launcher/Rdvex.Launcher.Core/Domain/Errors/LauncherApiException.cs` (new model)

**Analog:** `apps/launcher/Rdvex.Launcher.Core/Domain/Errors/LauncherException.cs`

**Pattern:**
```csharp
namespace Rdvex.Launcher.Core.Domain.Errors;

public sealed class LauncherApiException : LauncherException
{
    public int StatusCode { get; }
    public string? Title { get; }
    public string? CorrelationId { get; }
    public string? Detail { get; }

    public LauncherApiException(int statusCode, string title, string? correlationId, string? detail)
        : base(LauncherErrorCode.NetworkError, $"API error: {title} (HTTP {statusCode})")
    {
        StatusCode = statusCode;
        Title = title;
        CorrelationId = correlationId;
        Detail = detail;
    }
}
```

## Shared Patterns

### JSON Serialization (camelCase + enum as string)
**Source:** `src/Api/Program.cs` lines 79-84, 117-122
**Apply to:** HttpLauncherApi, Desktop Program.cs
```csharp
new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
}
```

### Error Mapping (RFC 9457 ProblemDetails → LauncherApiException)
**Source:** `src/Api/Program.cs` lines 98-105 (ProblemDetails with correlationId)
**Apply to:** HttpLauncherApi.GetManifestAsync, SearchModpacksAsync, etc.
```csharp
// 404 → null for GetModpackAsync/GetVersionsAsync (nullable contract)
// Other non-2xx → LauncherApiException with ProblemDetails title/status/correlationId
```

### Typed HttpClient with AddHttpClient
**Source:** Standard .NET pattern, adapted from backend Program.cs DI setup
**Apply to:** Desktop Program.cs for HttpLauncherApi registration

### Configuration via IConfiguration + Environment Variable Override
**Source:** Standard .NET pattern, D-04 decision
**Apply to:** appsettings.json with Api:BaseUrl, RDVEX_API_URL env var

## No Analog Found

| File | Role | Data Flow | Reason |
|------|------|-----------|--------|
| `apps/launcher/Rdvex.Launcher.Core/Abstractions/Api/HttpLauncherApiOptions.cs` | config | N/A | Simple POCO for Api:BaseUrl - no existing pattern needed |

## Metadata

**Analog search scope:** apps/launcher/, src/Api/, tests/
**Files scanned:** ~25
**Pattern extraction date:** 2026-10-05