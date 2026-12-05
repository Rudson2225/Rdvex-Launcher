# Quick Reference Card - Graphify Navigation

## Primary Edge Types (by frequency)

| Symbol | Count | Use |
|--------|-------|-----|
| `references` | 4474 | Find all usages of a symbol |
| `imports` | 1435 | Project structure, namespace deps |
| `calls` | 2410 | Execution flow, call graph |
| `defines` | 1452 | Type/class definitions |
| `method` | 1699 | Method definitions |
| `implements` | 120 | Interface implementation |
| `contains` | 942 | Hierarchical containment |
| `inherits` | 51 | Class inheritance |
| `case_of` | 248 | Switch/case patterns |
| `dispatches_to` | 164 | Event dispatch |

## Top Hub Nodes (by connectivity)

| Node Label | Connections | Primary Use |
|------------|-------------|-------------|
| **ModpackVersion** | 96 | Version management |
| **Rdvex.Domain.Modpacks** | 73 | Domain layer |
| **DownloadItem** | 59 | Download handling |
| **.AddInfrastructure()** | 56 | Setup infrastructure |
| **LauncherManifest** | 55 | Launcher config |
| **RdvexDbContext** | 54 | Database context |
| **LauncherException** | 53 | Error handling |
| **UserEntity** | 48 | User management |
| **InstanceManager** | 43 | Instance lifecycle |
| **Rdvex.Launcher.Core.Abstractions** | 43 | Abstractions layer |

## Query Shortcuts

### Find a symbol anywhere
```
search_graph(name_pattern="symbolName")
```

### Find who calls a function
```
trace_path(function_name="functionName", direction="outbound")
```

### Find all implementations
```
MATCH (f:Function)-[r:implements]->(t:Type) WHERE t.name="IInterface"
```

### Find all references
```
MATCH (n:Node)-[r:references]->(t) WHERE t.name="SymbolName"
```

### Find community of a node
```
MATCH (c:Community)<-[:contains]-(n {name:"NodeName"}) RETURN c.name
```

### Find imports from a project
```
MATCH (f:File)-[r:imports]->(n:Namespace) WHERE f.file_path contains "ProjectName"
```

## Token-Efficient Workflow

```
1. search_graph(name_pattern="...")    → ~500 tokens
    ↓
2. trace_path(function_name="...")     → ~500 tokens  
    ↓
3. get_code_snippet(qualified_name="...") → ~200-500 tokens
    ↓
4. Only read full files when step 3 doesn't answer the question
```

## When to Use Each Approach

| Scenario | Best Tool | Token Cost |
|----------|-----------|------------|
| "Where is X defined?" | `search_graph` | ~500 |
| "What calls X?" | `trace_path` | ~500 |
| "Show me the code for X" | `get_code_snippet` | ~300 |
| "What files import Y namespace?" | `search_graph` + Template 6 | ~600 |
| "What's the execution flow from Z?" | `trace_path` with depth | ~700 |
| "Explore entire project structure" | Read GRAPH_REPORT.md + communities | ~1000 |

## Commands to Remember

```bash
# Run graphify update after code changes (zero cost)
graphify update .

# Check graph status
graphify status

# List projects
graphify list-projects
```

## Anti-Patterns to Avoid

❌ **Don't** read entire files to find one symbol
❌ **Don't** use grep across 100+ files when graph queries exist
❌ **Don't** ignore the community structure - it's there for a reason
❌ **Don't** forget to run `graphify update .` after changes