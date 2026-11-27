# Field discovery

Use the selected project and company context. Examples from another company
are evidence to investigate, never universal schema or business rules.

1. Identify the requested output and distinguish missing, null, empty, zero,
   false, not applicable, and failed reads.
2. Inspect the reviewed inventory and schema contracts before generating a
   query. Confirm selectors, arrays, field types and calculated fields.
3. Reuse the project's ERP client through its registered adapter. A field
   accepted by XML selectors is not necessarily a physical SQL column.
4. Verify filters against a known record and an independent count before
   describing results as complete. A valid response can ignore a filter.
5. Test nested queries on a small sample before increasing batch sizes.
   Distinguish an empty nested result from propagated functional errors.
6. Record sanitized observations with their context, date and limitations.
   Never publish customer records, internal paths, credentials or local
   database files as reusable examples.

For custom fields, distinguish definition, selected value, owning entity,
identifier and external classification. Similar labels do not prove mappings.
For histories, check event identity, ordering, effective dates, duplicates,
and links to the current state. Do not infer universal workflow statuses,
payroll units or conversion factors from one customer's configuration.

Use read_page for bounded ODBC pages only after a read contract is reviewed.
Use a confirmed read window and begin_read/read_batch for consistent exports;
ordinary page traversal is not a single database snapshot.
