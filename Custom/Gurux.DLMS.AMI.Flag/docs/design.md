# FLAG ID module design

## Approved scope
Implement Gurux.DLMS.AMI.Flag under Custom/Gurux.DLMS.AMI.Flag. Fetch the public DLMS FLAG ID directory during host cron execution. Persist JSON in the existing Module Properties table. Serve HTTP lookup from a module-lifetime FLAG ID dictionary, never reading database JSON on client requests. Include an administrator UI and a durable default selection when an ID has multiple manufacturers. Modify no other projects, root solution, catalog or ignore rules.

## Architecture and approaches
The user chose Module Properties JSON instead of a module-local JSON file. The host activation snapshot Settings.Value contains module state persisted through GXModuleProperty; UpdateStateAsync<T> writes changes. Use these without new database tables or direct SQL. Do not call ReadStateAsync during startup: new module records are inserted only after StartAsync succeeds.

The user approved returning one default manufacturer instead of a list. Keep the alternatives for administration. Automatically select the most complete record until the administrator explicitly selects a DefaultManufacturerId. A null DefaultManufacturerId restores automatic selection. Display the effective default and whether it was administrator-selected.

Use a singleton FlagCatalog with complete immutable dictionary snapshots and a semaphore for mutations. Startup parses the host-provided activation state once, without requiring a database query. Source refresh and administrator updates save durable state before publishing the replacement snapshot; concurrent lookups continue using the last committed snapshot. No per-request settings contexts are retained by the singleton.

## Source data
Use the same public feed as https://www.dlms.com/flag-id-directory/ : https://www.dlms.com/srv/FlagIdLoader.php?internal=false&langId=0 . The observed feed returns its complete Items array despite inconsistent TotalItems/PageSize metadata. Reject a response explicitly advertising another page, malformed JSON, empty lists, invalid IDs and excessive response size. Apply a 60-second download deadline and an 8 MiB limit, including streamed responses.

Retain company name, two address lines, postal code, city, country region, country, world region, URL and status. Normalize FLAG IDs to three uppercase A-Z letters and trim whitespace. Manufacturer identity hashes the normalized FLAG ID and normalized company name, independent of source order and address changes. Collapse same-identity duplicates, retaining their most complete record. Keep different company names as alternatives, including LUP's spelling variants.

Completeness counts nonempty optional manufacturer information fields. Ties use a stable ID ordering and deterministic record ordering. This is not a claim that a record is chronologically newest: the source provides no timestamps and its order changes.

## Persistence and merging
Persist one FlagState as module server-managed JSON state. Entries map FLAG IDs to manufacturer lists and an optional admin override. Store last attempt, last success and a short failure message. Merge new and changed manufacturers by stable identity, retaining previously known manufacturers absent from a response. Preserve overrides through updates and restarts. Source name changes create a new identity and retain the old one, including its explicit default; the administrator may choose the new identity.

Downloads or database failures retain the previous usable cache and last-success time. Save failure metadata when the database is available, otherwise keep it in memory. Explicit caller cancellation propagates. Serialize refreshes and default edits to avoid publishing stale snapshots.

## Scheduling
GXAmiModuleBase.CanSchedule = true; ExecuteAsync performs refresh. Use the host cron configuration, without a second scheduler or an invented default cron expression. StartAsync loads the dictionary from the supplied activation settings snapshot (empty for a new install) and does not download the source or query the database.

## HTTP contract
Only relative routes are registered. Full routes:
- GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/{flagId}: module.view, returns one default manufacturer; 200 match, 400 invalid ID, 404 unknown valid ID, 503 uninitialized cache.
- GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers: module.edit, returns administrator entries, alternatives, effective defaults and status.
- PUT /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/{flagId}/default: module.edit; application/json with manufacturerId set to a known stable ID or null for automatic selection. Saves state then returns the current administrator view. Reject omitted fields, invalid IDs, invalid selections and bodies larger than 4096 bytes. Storage failures return 503.
No anonymous endpoints, host management endpoint changes or per-client database reads.

## Administrator UI
Register the flag-directory page under module.edit, consistent with reference module administrator policies. Show searchable, paged manufacturer records, full address, country, region, status, default radio buttons and an automatic-selection reset. Display record count, last attempt, last success and refresh error. View reload only reloads memory; source synchronization runs via host cron. Explain how to populate an empty catalog. Razor escapes source values as text.

## Scope limits
Independent AMI processes maintain independent caches; they load at startup and refresh on their own scheduled runs. No distributed invalidation. Existing historical records are retained. No edit of source manufacturer data, manual source-refresh endpoint or change to other projects. Changes remain in the requested directory, using CRLF and braces for control flow.

## Verification
Local representative feed tests cover parsing, identity, optional data, invalid/empty/partial data, bounds, HTTP failure and cancellation. Catalog tests cover defaults, restart, changed addresses, source reordering, historical retention, no database reads during lookups, commit failure and concurrent updates. Endpoint tests cover policies, lifecycle, request validation and HTTP behavior. bUnit tests exercise search and default selection through the real endpoint handlers. Build/publish separately and run a read-only live-feed probe; running-host integration is a deployment check.
