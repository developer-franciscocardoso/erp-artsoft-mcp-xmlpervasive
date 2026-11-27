# Service and PDF diagnostics

Use actual service configuration, process state and recent logs before changing
anything. Keep diagnosis separate from restarting services or changing CFGs.

## Pervasive / Actian startup

List all engine services, their executable paths, arguments, accounts and
startup modes. Check running engine processes and dependent applications.
A service-specific numeric error must be interpreted using the product's
version-matched documentation; a Windows message for the same number can be
misleading. Investigate duplicate engine launches before increasing timeouts.
Do not terminate a database engine or edit all service configurations merely
because two entries look similar.

## Document export

Confirm a real document in the selected company/year before requesting export.
Inspect the existing project's endpoint and XML contract. HTTP 200 with a
nonzero `rc` is an ERP failure, not a PDF. Validate the expected response shape,
strict base64 decoding and PDF header before reporting success.

Missing report-language/runtime modules point to the installed report engine
and its search path. Inspect the active service's CFG, executable, account,
loaded plugin list and installed module versions. A similarly named historical
CFG is not evidence of the active service's settings. Adding a print plugin
does not establish that a missing runtime file is fixed.

Archive/status options may have side effects. Use the requested export contract,
do not add archive flags by default or blindly retry an uncertain request.
When changes are authorized, preserve encoding, unrelated settings and backups;
report access-denied files separately and verify with a new real export.
Never claim successful PDF delivery based solely on mocked tests.
