# Plan for Reducing Token Consumption Using Graphify

## Current State
- Graphify graph: 5684 nodes, 12920 edges, 251 communities
- Token cost currently high due to full file browsing
- Graph already organized in communities for navigation

## Strategies

### 1. Community-Based Navigation
- Use the 251 existing communities to navigate instead of individual files
- Each community represents a logical grouping (project, feature, namespace)
- Reduces scope from 5684 nodes to ~251 communities per query

### 2. Targeted Traversal via Edge Types
Instead of browsing all files, traverse using specific edge types:

| Edge Type | Count | Use Case |
|-----------|-------|----------|
| `references` | 4474 | Find usages, dependencies |
| `imports` | 1435 | Project structure, namespace traversal |
| `calls` | 2410 | Call graph, execution flow |
| `contains` | 942 | Hierarchical navigation |
| `defines` | 1452 | Symbol definitions |

### 3. Community Entry Points
Identify community hubs as entry points for exploration:

Key communities (from GRAPH_REPORT.md):
- `Rdvex.Domain` - Domain layer
- `Rdvex.Application` - Application layer
- `Rdvex.Infrastructure` - Infrastructure layer
- `Rdvex.Api` - API layer
- `Rdvex.UnitTests` - Unit tests
- `Rdvex.IntegrationTests` - Integration tests

### 4. Graph-Based Queries (instead of file reads)
Use `search_graph` with patterns instead of reading files:

```cypher
-- Find all functions calling a specific method
MATCH (f:Function)-[r:calls]->(m:Method) WHERE m.name = "SomeMethod" RETURN f.name

-- Find all files importing a namespace
MATCH (f:File)-[r:imports]->(n:Namespace) WHERE n.name = "SomeNamespace" RETURN f.name

-- Find communities containing specific code
MATCH (c:Community)<-[:contains]-(n:Node) WHERE n.label contains "SomePattern" RETURN c.name
```

### 5. Reduce Read Scope
- Before reading a file, use graph to locate it
- Use `search_graph(name_pattern="...")` to find exact symbols
- Use `trace_path(function_name="...")` to understand callers/callees

### 6. Community Summary Files
Create summary files per community that capture:
- Main types/interfaces
- Key functions/classes
- Inter-community dependencies
- Without listing every single file

## Implementation Plan

### Phase 1: Graph Analysis (completed)
- ✓ Graph structure understood
- ✓ Communities identified
- ✓ Edge types catalogued

### Phase 2: Community Summaries
For each of the 251 communities, generate a summary containing:
- Top 5-10 most important nodes
- Primary edge types within community
- Main responsibilities/purpose
- Dependency boundaries

### Phase 3: Indexed Queries
Set up indexed search patterns for common queries:
- "Find all classes implementing X interface"
- "Find all files referencing Y namespace"
- "Trace execution flow from Z method"

### Phase 4: Navigation Workflow
New workflow for subagents:
1. **Search graph** for entry point or symbol
2. **Trace path** to understand relationships
3. **Navigate by community** rather than file list
4. **Read targeted snippets** using `get_code_snippet` instead of full file reads

### Phase 5: Token Savings Estimation
- Current: Full file reads for exploration
- New: Graph queries (~500 tokens) + targeted reads
- Estimated savings: 80-90% reduction in exploration tokens

## Risks and Mitigations

| Risk | Mitigation |
|------|-----------|
| Graph becomes stale after code changes | Run `graphify update .` after changes (no API cost) |
| Missing edges/nodes in graph | Periodic verification with `check_index_coverage` |
| Over-reliance on graph structure | Always verify with actual code when making changes |

## Immediate Actions
1. Generate community summaries for top 20 hubs
2. Set up graph-based query templates
3. Train subagents on graph navigation workflow
4. Monitor token usage before/after implementation