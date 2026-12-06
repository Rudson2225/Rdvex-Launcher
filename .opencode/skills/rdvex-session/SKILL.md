---
name: rdvex-session
description: "Use when starting a new session, resuming work, or the user says 'nova sessão', 'retomar', 'session'. Triggers on: sessão, session, retomar, continuar, resume."
---

# Rdvex Session Start

## Steps

1. Leia `.planning/STATE.md` — não explore o repo
2. `git log --oneline -5` — confirmar último commit
3. `dotnet build Rdvex.sln -c Release` — confirmar baseline
4. Pergunte ao usuário qual tarefa da sessão atual

## Rules
- Máximo 3 shell calls de recon
- Não fazer find/grep exploratório
- A estrutura está no AGENTS.md global
