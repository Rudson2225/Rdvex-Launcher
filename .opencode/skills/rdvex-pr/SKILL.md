---
name: rdvex-pr
description: "Use when the user asks to create a PR, push, or prepare for review. Triggers on: PR, push, review, merge, pull request."
---

# Rdvex PR

## Steps

1. `git status` — confirmar working tree limpo
2. `git log main..HEAD --oneline` — listar commits da branch
3. `dotnet build Rdvex.sln -c Release` — 0 erros
4. `dotnet test --filter "Category!=Jvm"` — todos verdes
5. `git push -u origin <branch>`
6. `gh pr create --base main --head <branch> --title "..." --body "..."`

## Rules
- 1 commit por tarefa (conventional commits)
- Não mergear sem permissão explícita
- Se CI falhar, reportar e parar
