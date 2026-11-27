# Project-owned adapters

Use this when the built-in Laravel contract does not match your project.
The adapter is trusted local code, explicitly registered in settings, not code
or a shell command supplied through an MCP tool. It reuses your project's
existing ERP service and credentials. Never expose credentials in replies.

## Process contract

`adapterExecutable` is started without a shell, with `adapterArguments` passed
as separate arguments and the project root as its working directory. There are
no implicit arguments. List the adapter and connector/configuration source
files in `adapterSourceFiles`; changes restart the process. Relative source
paths are resolved against the project root. Do not put secrets in arguments.
The MCP adds its own registration/source fingerprint to exposed revisions,
so replacing a root or adapter invalidates earlier contexts and approvals.
The adapter itself receives and echoes only its native revision.

Read one UTF-8 JSON object per stdin line and write exactly one UTF-8 JSON object
per stdout line. Flush after each reply. Reserve stdout for the protocol;
stderr is drained but not persisted because application logs can contain secrets.
Keep one process/session alive for repeated reads. The MCP enforces an overall
timeout, output bounds and kills failed processes. The adapter must also enforce
its connector timeout and response limits.

Inventory request:

```json
{"action":"list"}
```

Reply (illustrative metadata, not a real connection):

```json
{"success":true,"inventory":{"connections":[{"code":"demo","name":"Demo","year":2026,"enabled":true,"revision":"opaque-revision"}],"defaultCompany":null}}
```

Read request:

```json
{"action":"read","company":"demo","year":2026,"revision":"opaque-revision","service":"ArtDB/_DbTables","payload":"<root/>","timeout":15}
```

Reply:

```json
{"success":true,"company":"demo","revision":"opaque-revision","data":"<root/>"}
```

The XML here is only protocol illustration. Real endpoint, payload and response
selectors must come from reviewed evidence for the selected connection.

Failure:

```json
{"success":false,"error":"context_changed","transient":false}
```

Use a stable non-sensitive error code. Mark only known transient read failures
as transient; mutations must never be retried through this adapter.

## Required invariants

- Inventory reads the project's actual configured connections. Do not choose
  the first company, parse company names for years or fabricate a default.
- Revision must change when credentials, endpoint, company, options, source or
  other relevant connection semantics change. It is an opaque fingerprint,
  never the original secret. Include data-backed configuration changes, not
  just source timestamps. The built-in adapter already does this.
- Before and after a read, validate company, year, enabled state and revision.
  Reject stale or ambiguous selections. Echo the exact canonical company and
  revision; the MCP rejects mismatches.
- Validate and allowlist supported read services locally. Never dispatch
  arbitrary methods, shell commands or writes. The project MCP review gate
  still applies before it sends a request.
- Bound XML/request/response sizes, reject DTDs, apply timeouts and distinguish
  transport success from ERP functional errors.
- Never return authentication material, raw exception traces or sensitive logs.

`tests/ServiceQueryEngine.Tests/PortableAdapterTests.cs` contains an executable
synthetic adapter for protocol testing; it is not a production ERP connector.
