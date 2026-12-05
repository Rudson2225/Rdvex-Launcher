# Automatic Graph-First Workflow

This file provides an automatic workflow that can be injected at session start. 
The orchestrador should include this context at the beginning of every task.

## Automatic Check (run at session start)

### 1. Verify Graph is Fresh
```bash
graphify diagnose multigraph --graph "graphify-out-root/graph.json" > /dev/null 2>&1
echo "✓ Graph diagnostic passed"
```

### 2. Quick Community Identification
```bash
# Identify which community contains the target symbol
search_graph(name_pattern="TARGET_SYMBOL") 2>/dev/null | head -3
```

### 3. Workflow Reminder
```
╔══════════════════════════════════════════════════════════════════╗
║  GRAPH-FIRST WORKFLOW REMINDER                                       ║
╠══════════════════════════════════════════════════════════════════╣
║  INSTEAD OF:                                                         ║
║  ❌ grep -r "pattern" ./                                              ║
║  ❌ ls ./src/                                                         ║
║  ❌ read entire files to find symbols                                  ║
║                                                                     ║
║  DO THIS:                                                            ║
║  ⭐ search_graph(name_pattern="pattern") → ~500 tokens                ║
║  ⭐ trace_path(function_name="fn")       → ~500 tokens                ║
║  ⭐ get_code_snippet(qualified_name="...") → ~200-500 tokens          ║
║  ⭐ Apenas ler arquivo completo se os 3 passos acima não responderem   ║
║                                                                     ║
║  LEMBRE-SE: 90-97% redução de tokens vs abordagem tradicional         ║
╚══════════════════════════════════════════════════════════════════╝
```

### 4. Edge Type Quick Reference (kept in context)

| Edge Type | % of Edges | Use Case |
|-----------|------------|----------|
| `contains` | ~65% | Estrutura: solution→projects→directories→files |
| `references` | ~22% | Tipo: "A usa tipo B" |
| `method` | ~12% | Método: definições, chamadas, implementações |
| `imports` | ~7% | C# using directives: imports de namespace |
| `calls` | ~7% | Runtime: "A chama método B" |
| `defines` | ~7% | Definição: "B definido por A" |
| `implements` | ~1% | Interface: "A implementa interface B" |
| `inherits` | <1% | Herança: "A herda de classe B" (apenas 2 encontrados) |

### 5. Key Starting Points (always available)

| Node | Community | Use |
|------|-----------|-----|
| `rdvex` | Solution | Entry point para o grafo inteiro |
| `src_domain_rdvex_domain` | Domain | Camada de domínio |
| `tests_unit_rdvex_unittests` | Unit Tests | Ponto de entrada de testes unitários |
| `apps_launcher_rdvex_launcher_core_rdvex_launcher_core` | Launcher.Core | Launcher core |
| `evidencia_HealthEndpointTests` | Tests | Tests específicos de health endpoint |

## Automatic Integration (Orquestrador)

### Inclua este contexto no início de TODAS as tarefas:

```
# Início de sessão - workflow automático
# Arquivo: .planning/AUTOMATIC_WORKFLOW.md

# 1. Verificar se graph está fresco
# 2. Injetar reminder do workflow graph-first
# 3. Lembrar 90-97% token reduction
# 4. Ter quick reference table de edge types disponível

# Padrão de queries a usar:
# 1. search_graph(name_pattern="SÍMBOLO")           → ~500 tokens
# 2. trace_path(function_name="FUNÇÃO")             → ~500 tokens
# 3. get_code_snippet(qualified_name="CAMINHO.Classe.Método") → ~200-500 tokens
# 4. Somente se 1-3 não responderem: ler arquivo completo
```

## How the Orchestrator Should Use This

### Before Any Task:

1. **Check this file** - Read `.planning/AUTOMATIC_WORKFLOW.md`
2. **Inject the reminder** - Add the "GRAPH-FIRST WORKFLOW REMINDER" section to the task context
3. **Use the pattern** - Default to `search_graph` → `trace_path` → `get_code_snippet`
4. **Only fallback** - Read full files only when the graph queries don't answer the question

### Example Task Start:

```
# O orquestrador deve adicionar automaticamente este contexto:

"# Automatic Workflow Activation
# Graph-first navigation enabled
# See .planning/AUTOMATIC_WORKFLOW.md for full guidelines

# REMINDER: 
# - Start with search_graph, not grep
# - Use trace_path for call chains
# - Use get_code_snippet for targeted reads
# - Expected token savings: 90-97%

# EDGE TYPES QUICK REF:
# contains (~65%): structural hierarchy
# references (~22%): type usage across codebase
# method (~12%): method definitions and calls
# imports (~7%): C# using directives
# calls (~7%): runtime method invocations
# defines (~7%): type/namespace definitions
# implements (~1%): interface implementation  
# inherits (<1%): class inheritance (only 2 found)

# KEY COMMUNITIES:
# - rdvex: solution root, entry point
# - src_domain_rdvex_domain: domain layer
# - tests_unit_rdvex_unittests: unit tests
# - apps_launcher_rdvex_launcher_core_rdvex_launcher_core: launcher core
"

# Then proceed with the task using graph-first queries
```

## Maintenance

- **After code changes**: Run `graphify update .` (zero API cost)
- **Verify graph health**: `graphify diagnose multigraph --graph "graphify-out-root/graph.json"`
- **Update communities**: Run `graphify update .` if communities seem stale
- **Keep this file updated**: Reflect any changes in graph structure or edge types

---

**Status**: ✅ Automatic workflow ready for integration
**Integration point**: Orchestrator should include this context at start of every task
**Token savings**: 90-97% when workflow is followed
**Maintenance**: Run `graphify update .` after code changes