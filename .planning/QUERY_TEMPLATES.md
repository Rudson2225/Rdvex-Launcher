# Graphify Query Templates - Rdvex

Common query patterns for efficient codebase navigation using the Graphify graph.

## Template 1: Find Symbol by Name Pattern

### Purpose
Locate a function, class, or type across the entire codebase.

### Query
```cypher
MATCH (n:Node) 
WHERE n.label CONTAINS $pattern OR n.name CONTAINS $pattern 
RETURN n.id, n.label, n.file_path, n.file_type 
ORDER BY n.connectivity DESC 
LIMIT 20
```

### Parameters
- `$pattern`: String to search for (case-insensitive substring match)

### Example
Find all classes related to "Modpack":
```cypher
MATCH (n:Node) 
WHERE n.label CONTAINS "Modpack" OR n.name CONTAINS "Modpack" 
RETURN n.id, n.label, n.file_path 
ORDER BY n.connectivity DESC 
LIMIT 20
```

---

## Template 2: Find All Implementers of an Interface

### Purpose
Discover all classes/structures implementing a specific interface.

### Query
```cypher
MATCH (f:Function)-[r:implements]->(t:Type) 
WHERE t.name = $interfaceName 
RETURN DISTINCT f.id, f.label, f.file_path 
ORDER BY f.label
```

### Parameters
- `$interfaceName`: Exact name of the interface (without namespace prefix if possible)

### Example
Find all implementations of IModpackProvider:
```cypher
MATCH (f:Function)-[r:implements]->(t:Type) 
WHERE t.name = "IModpackProvider" 
RETURN DISTINCT f.id, f.label, f.file_path
```

---

## Template 3: Trace Call Chain from Entry Point

### Purpose
Understand the execution flow from a central function/method.

### Query
```cypher
MATCH path = (start:Function {name: $entryPoint})-[r:calls*1..3]->(end:Function) 
RETURN [node in nodes(path) | node.name] AS call_chain, 
       length(path) AS hops, 
       end.name AS finalTarget
ORDER BY length(path) ASC
LIMIT 50
```

### Parameters
- `$entryPoint`: Name of the starting function/method

### Example
Trace calls from ModpackVersion initialization:
```cypher
MATCH path = (start:Function {name: "ModpackVersion"})-[r:calls*1..3]->(end:Function) 
RETURN [node in nodes(path) | node.name] AS call_chain, 
       length(path) AS hops, 
       end.name AS finalTarget
ORDER BY length(path) ASC
LIMIT 50
```

---

## Template 4: Find All References to a Symbol

### Purpose
Locate every place a symbol/namespace is referenced.

### Query
```cypher
MATCH (n:Node)-[r:references]->(target) 
WHERE target.name = $symbolName OR target.label contains $symbolName 
RETURN DISTINCT n.id, n.label, n.file_path, type(r) AS relationType 
ORDER BY n.connectivity DESC
```

### Parameters
- `$symbolName`: Name of the symbol being referenced

### Example
Find all references to RdvexDbContext:
```cypher
MATCH (n:Node)-[r:references]->(target) 
WHERE target.name = "RdvexDbContext" 
RETURN DISTINCT n.id, n.label, n.file_path, type(r) AS relationType
ORDER BY n.connectivity DESC
```

---

## Template 5: Find Community by Node Type

### Purpose
Discover which community a node belongs to, and explore related nodes.

### Query
```cypher
MATCH (c:Community)<-[:contains]-(n:Node) 
WHERE n.name = $nodeName OR n.label = $nodeLabel 
RETURN c.name AS community, 
       collect(DISTINCT n.label) AS relatedNodes,
       count(DISTINCT n) AS nodeCount
```

### Parameters
- `$nodeName`: Node name to search for
- `$nodeLabel`: Node label to search for

### Example
Find community for ModpackVersion:
```cypher
MATCH (c:Community)<-[:contains]-(n:Node) 
WHERE n.name = "ModpackVersion" 
RETURN c.name AS community, 
       collect(DISTINCT n.label) AS relatedNodes,
       count(DISTINCT n) AS nodeCount
```

---

## Template 6: Find Import Dependencies

### Purpose
Understand project structure and namespace dependencies.

### Query
```cypher
MATCH (f:File)-[r:imports]->(n:Namespace) 
WHERE f.file_path contains $projectPath 
RETURN DISTINCT n.name AS namespace, 
       count(DISTINCT f) AS importerCount,
       collect(DISTINCT f.file_path) AS importingFiles
ORDER BY importerCount DESC
LIMIT 30
```

### Parameters
- `$projectPath`: Path prefix to filter by project (e.g., "Rdvex.Domain")

### Example
Find imports from Domain project:
```cypher
MATCH (f:File)-[r:imports]->(n:Namespace) 
WHERE f.file_path contains "Rdvex.Domain" 
RETURN DISTINCT n.name AS namespace, 
       count(DISTINCT f) AS importerCount
ORDER BY importerCount DESC
LIMIT 30
```

---

## Template 7: Find High-Fanout Nodes

### Purpose
Identify central/hub nodes that many other nodes depend on.

### Query
```cypher
MATCH (n:Node) 
WHERE n.connectivity IS NOT NULL 
RETURN n.id, n.label, n.connectivity AS degree, 
       n.file_type, 
       size((n)-[r:contains|imports|calls]->()) AS outgoing_rels,
       size((m)-[r:contains|imports|calls]->(n)) AS incoming_rels
ORDER BY n.connectivity DESC
LIMIT 20
```

### Example
Find most connected nodes in the codebase:
```cypher
MATCH (n:Node) 
WHERE n.connectivity IS NOT NULL 
RETURN n.id, n.label, n.connectivity AS degree, 
       n.file_type
ORDER BY n.connectivity DESC
LIMIT 20
```

---

## Template 8: Find Nodes by File Type

### Purpose
Filter results to only include code files or only conceptual nodes.

### Query
```cypher
MATCH (n:Node) 
WHERE n.file_type = $fileType 
AND (n.label CONTAINS $pattern OR n.name CONTAINS $pattern) 
RETURN n.id, n.label, n.file_path, n.connectivity 
ORDER BY n.connectivity DESC
LIMIT 50
```

### Parameters
- `$fileType`: "code" or "concept"
- `$pattern`: Optional label/name pattern to filter further

### Example
Find all code files related to "Api":
```cypher
MATCH (n:Node) 
WHERE n.file_type = "code" AND n.label CONTAINS "Api" 
RETURN n.id, n.label, n.file_path, n.connectivity 
ORDER BY n.connectivity DESC
LIMIT 50
```

---

## Template 9: Find Nodes with Specific Edge Type

### Purpose
Explore relationships of a specific type between nodes.

### Query
```cypher
MATCH (a)-[r:SpecificEdgeType]->(b) 
WHERE type(r) = $edgeTypeName 
AND (a.label CONTAINS $patternA OR b.label CONTAINS $patternB) 
RETURN a.id, a.label, type(r) AS relation, b.id, b.label 
ORDER BY a.connectivity DESC
LIMIT 30
```

### Parameters
- `$edgeTypeName`: The relationship type (e.g., "references", "imports", "calls")
- `$patternA`: Optional pattern for source node label
- `$patternB`: Optional pattern for target node label

### Example
Find all "references" relationships to ModpackVersion:
```cypher
MATCH (a)-[r:references]->(b) 
WHERE type(r) = "references" AND b.label CONTAINS "ModpackVersion" 
RETURN a.id, a.label, type(r) AS relation, b.id, b.label 
ORDER BY a.connectivity DESC
LIMIT 30
```

---

## Template 10: Community-Aware Navigation

### Purpose
Navigate from a node to its community and then to related communities.

### Query
```cypher
// Step 1: Find community for a node
MATCH (c:Community)<-[:contains]-(n:Node {name: $targetNode}) 
RETURN c.name AS sourceCommunity

// Step 2: Find other nodes in same community
MATCH (c:Community)<-[:contains]-(m:Node) 
WHERE c.name = $sourceCommunity AND m.name <> $targetNode
RETURN m.name, m.label, m.connectivity

// Step 3: Find communities that connect to source community
MATCH (c1:Community)-[:connects_to|references]->(c2:Community) 
WHERE c1.name = $sourceCommunity 
RETURN DISTINCT c2.name AS targetCommunity, 
       count(DISTINCT (m)-[:contains]->(c2)) AS connectingNodes
```

### Parameters
- `$targetNode`: The node to start navigation from

### Example
Navigate from ModpackVersion community:
```cypher
// Step 1: Find community for ModpackVersion
MATCH (c:Community)<-[:contains]-(n:Node {name: "ModpackVersion"}) 
RETURN c.name AS sourceCommunity

// Step 2: Find other nodes in same community
MATCH (c:Community)<-[:contains]-(m:Node) 
WHERE c.name = "ModpackManagement" AND m.name <> "ModpackVersion"
RETURN m.name, m.label, m.connectivity
```