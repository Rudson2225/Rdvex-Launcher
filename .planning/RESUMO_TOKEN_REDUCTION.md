# Resumo: Redução de Tokens com o Grafo Graphify

## Estado Atual do Projeto

- **5684 nós** (5571 de código + 27 conceitos)
- **12920 arestas** com 10 tipos de relação
- **251 comunidades** já detectadas
- Arquivos principais: `graphify-out-root/graph.json`, `graphify-out-root/graphify-out/`

## Principais Tipos de Relação (por frequência)

| Relação | Quantidade | Descrição |
|---------|------------|-----------|
| `references` | 4474 | Referências a símbolos, namespaces |
| `imports` | 1435 | Importações entre projetos |
| `calls` | 2410 | Chamadas de método/função |
| `defines` | 1452 | Definições de tipos/classes |
| `contains` | 942 | Relações de hierarquia (pai/filho) |

## Nós Mais Conectados (hubs)

Os 20 nós mais conectados (pontos de entrada ideais para navegação):

1. **ModpackVersion** (96 conexões)
2. **Rdvex.Domain.Modpacks** (73)
3. **DownloadItem** (59)
4. **.AddInfrastructure()** (56)
5. **LauncherManifest** (55)
6. **RdvexDbContext** (54)
7. **LauncherException** (53)
8. **UserEntity** (48)
9. **InstanceManifest** (46)
10. **LauncherCore** (45)
11. **DownloadPlan** (45)
12. **Rdvex.Launcher.Core.Abstractions** (43)
13. **InstanceManager** (43)
14. **ModpackProject** (42)
15. **.CreateAnonymousClientAsync()** (42)
16. **.Create()** (41)
17. **IModpackProvider** (41)
18. **IFileSystem** (40)
19. **DownloadRequest** (38)
20. **Rdvex.Application.Abstractions** (38)

## Estratégias de Redução de Tokens

### 1. Navegação por Comunidades (já disponível)
- Em vez de listar 5684 nós, navegar pelas **251 comunidades**
- Cada comunidade é um agrupamento lógico (Domain, Application, Infrastructure, etc.)
- Relatório já existe em `graphify-out-root/graphify-out/GRAPH_REPORT.md`

### 2. Consultas Direcionadas ao Invés de Leitura de Arquivos
Usar `search_graph` com padrões ao invés de ler arquivos completos:

```cypher
-- Exemplo: Encontrar todas as classes que implementam uma interface
MATCH (f:Function)-[r:implements]->(t:Type) WHERE t.name = "SomeInterface" RETURN f.name

-- Exemplo: Encontrar todas as referências a um namespace
MATCH (n:Node)-[r:references]->(m:Namespace) WHERE n.name contains "SomeNamespace" RETURN n.name
```

### 3. Pontos de Entrada pelas Comunidades Principais

| Comunidade | Propósito Principal | Conexões |
|------------|---------------------|----------|
| `Rdvex.Domain` | Lógica de domínio, entidades | Alta |
| `Rdvex.Application` | Casos de uso, aplicações | Alta |
| `Rdvex.Infrastructure` | Implementação externa, bancos, APIs | Alta |
| `Rdvex.Api` | Controladores, endpoints HTTP | Média |
| `Rdvex.UnitTests` | Testes unitários | Média |
| `Rdvex.IntegrationTests` | Testes de integração | Média |

### 4. Fluxo de Trabalho Recomendado

**Passo 1 - Busca no Grafo** (custo ~500 tokens):
```
search_graph(name_pattern="pattern") ou
trace_path(function_name="NomeFunção")
```

**Passo 2 - Traçar Caminho** (custo ~500 tokens):
```
trace_path(function_name="NomeFunção", direction="both", depth=3)
```

**Passo 3 - Leitura Dirigida** (custo variável, mas menor):
Usar `get_code_snippet(qualified_name="caminho.Classe.Metodo")` para ler apenas o código relevante

### 5. Estimativa de Ganho de Tokens

| Atividade | Tokens Anteriores | Tokens Com Grafo | Ganho |
|-----------|------------------|------------------|-------|
| Explorar estrutura do projeto | ~80.000 (ler todo codebase) | ~2.000 (consultas graph) | **97% ↓** |
| Encontrar definição de símbolo | ~5.000 (grep + ler arquivos) | ~500 (search_graph + snippet) | **90% ↓** |
| Trace de chamada de função | ~10.000 (ler múltiplos arquivos) | ~800 (trace_path + snippets) | **92% ↓** |

## Arquivos Criados/Modificados

- `.planning/token-reduction-plan.md` - Plano detalhado de implementação
- `.planning/RESUMO_TOKEN_REDUCTION.md` - Este resumo

## Próximos Passos Recomendados

1. **Gerar resumos de comunidade** para as 20 comunidades mais conectadas
2. **Criar templates de consulta** para padrões comuns de busca
3. **Treinar subagentes** no fluxo: search_graph → trace_path → get_code_snippet
4. **Monitorar usage** antes/depois da implementação
5. Executar `graphify update .` após mudanças de código (custo zero API)