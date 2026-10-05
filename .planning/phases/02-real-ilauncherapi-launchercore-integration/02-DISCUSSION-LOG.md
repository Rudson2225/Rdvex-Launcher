# Phase 2: Real ILauncherApi + LauncherCore Integration - Discussion Log

> **Audit trail only.** Do not use as input to planning, research, or execution agents.
> Decisions are captured in CONTEXT.md — this log preserves the alternatives considered.

**Date:** 2026-10-05
**Phase:** 02-real-ilauncherapi-launchercore-integration
**Areas discussed:** HTTP client design & placement, Backend URL configuration, Unimplemented endpoints behavior, Resilience & error mapping

---

## HTTP client design & placement

| Option | Description | Selected |
|--------|-------------|----------|
| Typed client in Core/Api bindings (Recommended) | Constructor-injected HttpClient (AddHttpClient not wired in Desktop Program.cs yet — would add Microsoft.Extensions.Http). Centralizes BaseAddress/JSON options; standard testable pattern. | ✓ |
| Self-contained, own HttpClient | HttpLauncherApi news its own HttpClient with a static/instance field. Fewer DI pieces, but risks socket exhaustion and makes lifetime/config implicit. | |
| Extra transport abstraction layer | HttpLauncherApi only knows ILauncherApi; an abstractions decouple client entirely. More ceremony, benefits unclear for one backend. | |

**User's choice:** Typed client in Core/Api bindings (Recommended)
**Notes:** Architecture doc §7 says the HTTP adapter is the only place that knows routes/JSON shape; Desktop already creates a raw HttpClient for downloads. Typed client is the standard .NET choice.

---

## Backend URL configuration

| Option | Description | Selected |
|--------|-------------|----------|
| appsettings.json + env override (Recommended) | appsettings.json (e.g. http://localhost:5000) bundled with Desktop, overridable by REDENERD_API_URL env var. Simple, testable, one config knob. Recommended — introduces the config story this phase needs anyway. | ✓ |
| Hardcoded localhost | Just hardcode http://localhost:5000 in HttpLauncherApi for now. Zero files, but ships a baked-in dev URL and complicates any non-dev run. | |
| Full Options + ValidateOnStart | Full Microsoft.Extensions.Configuration + Options pattern (LauncherApiOptions with ValidateOnStart). Matches backend conventions but heavier than Desktop needs right now. | |

**User's choice:** appsettings.json + env override (Recommended)
**Notes:** Desktop has no config file today; this phase introduces the first one. Default dev backend appears to be localhost.

---

## Unimplemented endpoints behavior

| Option | Description | Selected |
|--------|-------------|----------|
| Return empty lists (Recommended) | Match NullLauncherApi semantics — callers see an empty catalogue UI, no errors thrown. Keeps v1 UI-testable without crashing on unimplemented backend surface. | ✓ |
| Throw NotSupportedException | Fail loudly so nothing silently pretends to work. Risks crashing Phase 4 UI flows that call these before v2 exists. | |
| Return null | Return null. Breaks IReadOnlyList expectations; forces null checks everywhere for a temporary gap. | |

**User's choice:** Return empty lists (Recommended)
**Notes:** What should HttpLauncherApi return for GetNewsAsync / GetServersAsync / GetCommunityLinksAsync (no backend endpoints until v2; NullLauncherApi currently returns empty lists)?

---

## Resilience & error mapping

| Option | Description | Selected |
|--------|-------------|----------|
| 404 → null, else typed exception (Recommended) | 404 → null for GetModpackAsync / GetVersionsAsync (matches natural absence); other non-2xx and timeouts → typed LauncherApiException carrying ProblemDetails title/status. Simple contract for callers. | ✓ |
| Result types throughout | Result<T> types everywhere (matches backend CONVENTIONS.md error handling). More ceremony across the ILauncherApi contract; changes the interface signature. | |
| Let exceptions bubble | Raw HttpRequestException / JsonException bubble up. Least code but leaks transport concerns past the binding layer the architecture doc set up. | |

**User's choice:** 404 → null, else typed exception (Recommended)
**Notes:** GetModpackAsync/GetVersionsAsync are nullable-returning, so 404→null is natural; RFC 9457 ProblemDetails is published.

---

## Resilience (follow-up)

| Option | Description | Selected |
|--------|-------------|----------|
| Timeout + 1 retry, no Polly (Recommended) | HttpClient timeout (~30s) + single retry with jitter on transient (5xx/timeout/429) only. No Polly dependency yet — a 20-line loop suffices. Backend ProviderExecutor already handles provider flakiness. | ✓ |
| Polly policies | Microsoft.Extensions.Http.Polly with exponential backoff + circuit breaker. More robust but adds a dependency and policy machinery for one client. | |
| None | Default HttpClient behavior (100s timeout, no retry). Phase 3 launch flow will suffer silently on flaky networks. | |

**User's choice:** Timeout + 1 retry, no Polly (Recommended)
**Notes:** The download path already has its own HttpClient concerns; this is only for the 4 catalogue calls.

---

## the agent's Discretion

- Exact JSON property mapping for GetManifestAsync response (backend already returns LauncherManifest shape)
- HttpLauncherApi file placement (Api/ vs Infrastructure/Api/) — both satisfy abstraction boundary
- Exact retry jitter formula (exponential backoff with Random jitter, bounded)

---

## Deferred Ideas

- Polly-based resilience — add if operations team reports flakiness
- Response caching (ETag) — needs caching infra
- News/Servers/Community real implementations — v2 (CAT-07..09)
- Auth header injection on catalogue — only if Player policy is ever required
- Full Options-pattern ceremony in Desktop — not needed for single config value