---
name: rdvex-validate
description: "Use when the user asks to validate, build, test, or check the health of the Rdvex launcher project. Triggers on: build, test, CI, validar, checar, health check."
---

# Rdvex Validation

## Steps

1. `dotnet build Rdvex.sln -c Release` — must be 0 errors
2. `dotnet test --filter "Category!=Jvm"` — all green
3. `dotnet list Rdvex.sln package --vulnerable --include-transitive` — report CVEs
4. `grep -rn "FileShare.None" --include="*.cs" . --exclude-dir=bin --exclude-dir=obj` — must be 0

## Output format

Report in table:
| Check | Status | Detail |
|-------|--------|--------|
| Build | ✅/❌ | N errors, M warnings |
| Tests | ✅/❌ | X/Y passed |
| CVEs | ✅/⚠️ | list or "none" |
| FileShare | ✅/❌ | N occurrences |

## Rules
- Do NOT run JVM E2E tests (requires Java + Minecraft download)
- Do NOT push or create PRs
- If build fails, show the first 5 errors and stop
EOF   
