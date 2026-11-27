# ARTSOFT XML / Pervasive MCP

A reusable stdio MCP server and Codex skill for investigating ARTSOFT contracts,
validating XML/JSON, recording evidence, and executing reviewed queries through
an existing project connector or a configured Pervasive ODBC connection.

No customer credentials, database contents or proprietary ARTSOFT binaries are
included. Execution is disabled by default. This is not an ARTSOFT installation
or a replacement for its licensed drivers and report engine.

## Install

Requirements: .NET **10 SDK**, Python **3.10+**, and an MCP-capable client.
The built-in Laravel adapter also needs the project's PHP runtime and dependencies.
The standalone MCP does not require PHP unless a PHP adapter is used.

```sh
git clone https://github.com/developer-franciscocardoso/erp-artsoft-mcp-xmlpervasive.git
cd erp-artsoft-mcp-xmlpervasive
python scripts/setup.py install --register-codex
```

Omit `--register-codex` for another client. The installer writes `mcp.json`
(generic `mcpServers` format) and `vscode.mcp.json` (`servers` format). Merge the
single server entry into your client's configuration; preserve other servers.
The generated command uses absolute paths and does not depend on your working
directory. Restart the client after installing or registering a project.

Add `--with-odbc` on Windows if you need the bundled **32-bit** ODBC worker.
Install a compatible licensed 32-bit Pervasive/Actian driver and DSN separately.
The XML/offline paths also work without this worker.

Options:

- `--data-dir PATH`: configuration, knowledge database and versioned binaries.
  Defaults to `%LOCALAPPDATA%/ServiceQueryEngine` on Windows or
  `~/.local/share/ServiceQueryEngine` elsewhere.
- `--codex-home PATH`: skill destination, default `$CODEX_HOME` or `~/.codex`.
- Existing settings and the knowledge database are preserved on reinstall.
  Previous binaries are retained; existing skills are backed up under
  `skill-backups`. Re-register the previous command to roll back the client.
  Keep a separate backup of the knowledge database before upgrades.
- This version binds contexts to the registered root, adapter and source
  fingerprint. Re-resolve old contexts and renew context-bound reviews after
  upgrading; earlier approvals are not silently transferred to a new project.

## Connect a project

The built-in adapter supports the existing Laravel contract with
`App\Models\XmlServiceConfiguration`, `template.xml_service_enabled`, and
`App\Services\ARTSOFT\ArtsoftService($company, $timeout)`.
It does **not** infer arbitrary application classes or connection rules.

```sh
python scripts/setup.py register --id my-project --project-root /absolute/project/path --environment test
```

Use `--environment production` only for a production connection. Registration
neither enables environments nor makes an ERP request. `--php` selects the
project's PHP executable. `--default-company-config-key` is optional and must
refer to a real configuration key; no default company is invented.
Use `--replace` to explicitly update an existing registration with a backup.

For **any other framework or connector layout**, register a project-owned
adapter executable using the [JSON-lines adapter contract](docs/adapters.md).
Credentials stay in that project. The same MCP and skill can be used unchanged:

```sh
python scripts/setup.py register --id another-project --project-root /absolute/project/path --environment test --adapter-executable python --adapter-argument tools/artsoft_adapter.py --adapter-source tools/artsoft_adapter.py
```

The adapter must actually implement the contract; the command above does not
generate a connector. There is no universal ARTSOFT schema or company selector.

## First use

Ask Codex to use `$service-query-engine` for the registered project. The skill
is also available for automatic selection when relevant.

1. List projects and resolve the explicit company/year/environment.
2. Search/import sanitized evidence and inspect operation schemas.
3. Prepare and review the actual inventory, schema and query contracts.
4. Use the reviewed project context to refresh the catalog and execute reads.

A fresh install has **no verified ERP operations**. Discovery can report
`discovery_contract_required`; this is not an installation error. See
[contract review and operation](docs/operations.md). Local parsing, validation,
search and MCP discovery work without a live ERP.

## Test

```sh
dotnet restore --locked-mode
dotnet test -c Release --no-restore
python -m unittest discover -s tests/installer -v
php -l src/ServiceQueryEngine/bridge/project.php
```

Tests use temporary databases, synthetic ERP responses and real stdio/PHP
processes; they do not contact customer systems. They cover context isolation,
authorization gates, XML safety, response limits, pagination/collection,
custom adapters, process restarts, and installation preservation/failure paths.
CI runs on Windows and Ubuntu, publishes the server and skill as downloadable
workflow artifacts, and exercises a fresh installation in temporary directories.
Passing fixtures does not establish live ERP compatibility.

## Structure

- `src/ServiceQueryEngine`: MCP server, knowledge store and project bridge.
- `src/ServiceQueryEngine.OdbcWorker`: Windows x86 ODBC read worker.
- `skill/service-query-engine`: portable Codex skill and focused references.
- `scripts/setup.py`: installer and project registration, standard library only.
- `tests`: .NET and installer tests.
- `settings.example.json`: disabled, credential-free starting configuration.

Dependencies remain locked in `packages.lock.json`. Keep private `.env` files,
`*.local.json`, databases, logs, backups and customer captures out of Git.
