---
name: rdvex-commit
description: "Use when the user asks to commit, stage, or organize commits. Triggers on: commit, stage, git add, conventional commit."
---

# Rdvex Commit

## Format

Conventional commits, 1 por tarefa:
- `feat(scope): descrição`
- `fix(scope): descrição`
- `chore: descrição`
- `docs: descrição`

## Rules
- Nunca commitar bin/, obj/, .pgdata, *.bak
- Máximo 10 arquivos por commit (se mais, dividir)
- Mensagem em inglês, imperativo
- Não usar --amend em branch compartilhada
EOF   
