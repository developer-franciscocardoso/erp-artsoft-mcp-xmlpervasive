# Contracts and operation

The client starts the installed DLL with `SQE_CONFIG` and `SQE_DATABASE` from
the generated MCP configuration. Use those same environment variables when
running administrative commands manually. Do not point development tests at
a live knowledge database.

Contracts and evidence are imported locally with:

```text
dotnet /path/to/ServiceQueryEngine.dll import-catalog /path/to/catalog.json
dotnet /path/to/ServiceQueryEngine.dll import /path/to/evidence.xml OPERATION capture
```

Inspect `Operation`, `KnowledgeContract` and related records in
`src/ServiceQueryEngine/Contracts.cs` for the exact
serialized schema. Tests contain synthetic examples, never verified production
contracts. Do not copy a fixture and mark it VERIFIED for a customer system.

The local operator reviews evidence and operations using `review-finding`,
`review-operation` and `review-project-operation`. These require an interactive
human review; the agent must not supply approval input on the user's behalf.
Use `get_operation_schema` and `get_evidence` to prepare reviewable inputs.

Project catalog contracts declare inventory/schema/query roles, actual XML
selectors, dependencies and response checks. Server-side filters must bound
requests; a client result limit does not limit work already done in the ERP.
Metadata has configurable TTLs, while data results are not reused as a cache.
A confirmed removal is absence in observed inventory, not physical deletion.

ODBC uses separately configured `reads.connections` and reviewed read contracts.
A connection specifies `dsn`, `company`, `year`, `environment`, `enabled`,
`usernameVariable` and `passwordVariable`. Set credential environment variables
in the MCP process environment; never store their values in a committed file.
ODBC read_page is paginated observation, not a consistent full snapshot.
A full collection uses a locally confirmed read window, begin_read/read_batch,
and acknowledgment cursors. Close abandoned sessions with close_read.

Mutations remain disabled unless explicitly configured. Each permitted write
requires a concrete request, local operator approval and single-use execution.
Stop on an uncertain outcome and reconcile state instead of retrying blindly.

The local account, configuration, executable and knowledge database are trusted
boundaries. Restrict directory access using the operating system, particularly
on shared machines. The application cannot defend against someone who can edit
its database or code directly.
