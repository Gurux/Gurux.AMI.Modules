# Gurux.DLMS.AMI.Flag

Scheduled DLMS FLAG ID manufacturer directory for Gurux AMI. All module source, tests and documentation are self-contained in this directory.

## Build and installation

```powershell
dotnet test .\Tests\Gurux.DLMS.AMI.Flag.Tests.csproj
dotnet publish .\Gurux.DLMS.AMI.Flag.csproj -c Release
```

Install the published module ZIP using AMI module management. Module ID: `Gurux.DLMS.AMI.Flag`. The module uses the existing `Gurux.DLMS.AMI.Module` package, version `5.0.2611.1101`, and .NET 10. No solution or module-catalog changes are required for independent build and installation.

Configure a cron schedule for this module using AMI's existing scheduling UI. For example, choose a daily refresh using the host's supported cron format. The module exposes `CanSchedule` and refreshes in `ExecuteAsync`; it does not create or change the host schedule. An empty installation is populated by the first successful cron run or by selecting **Check manually** in the directory page. Later startups load the saved catalog from the settings snapshot supplied by the host, without a source download or an additional database query.

## Administrator view

The module navigation entry **FLAG ID directory** opens `/addin/Gurux.DLMS.AMI.Flag` and requires `module.edit`. The previous `/addin/Gurux.DLMS.AMI.Flag/flag-directory` address remains supported. The short address requires the updated AMI client. GXTable shows one collapsible summary per FLAG ID, initially 50 FLAG IDs per page, with the default manufacturer, selection origin and manufacturer count. Open a group to view its alternatives and individual Edit/Remove context menus. Groups remain intact across pages. **Only FLAG IDs with multiple manufacturers** restricts the directory to shared identifiers. Column text filters automatically open matching groups while retaining all their alternatives. Outer headings sort groups; nested headings sort their manufacturers. Radio buttons select the default manufacturer; selecting a different radio saves immediately. **Use automatic selection** clears the administrator override. **Check manually** downloads the directory immediately.

Select a row and use **Edit** or **Remove** in its context menu. Both open a GXDialog: edits are saved only with **Save**, and removal requires confirmation. Cancel discards the pending operation. Local detail edits and removal markers survive downloads and restarts. A local name edit preserves the original source identity. Removing the default selects the best remaining alternative; removing the last alternative makes lookup return 404.

The view shows last refresh attempt, last successful refresh and refresh errors. Cron errors also propagate to the host's scheduled execution reporting.

## Anonymous manufacturer lookup

The module declares one read-only public endpoint. On AMI versions supporting module-owned anonymous approvals, an administrator must approve `GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/lookup` using the module list's **Anonymous access** action. Until approval, the host requires authentication. Older hosts can opt in by adding the exact entry to `Modules:AnonymousEndpoints` and restarting the host/module. This does not open the administrator listing, refresh or mutation endpoints.

Supply exactly one query parameter:

```http
GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/lookup?flagId=TII
GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/lookup?name=Pal%20Mohan%20Electronics%20Pvt%20Ltd
```

Both return a JSON array of manufacturer objects with the same public fields shown below. FLAG lookup returns the current effective default as a one-element array. Name lookup returns all current records whose complete company name matches, ordered by FLAG ID and stable manufacturer identity. Matching ignores case, normalizes Unicode compatibility characters and collapses whitespace; it does not perform substring matching. A company can match multiple FLAG IDs, including nondefault alternatives. Encode names as URL query values.

Missing, repeated or simultaneous `flagId` and `name` criteria return 400. Names must contain 1–4096 characters and cannot be blank. Invalid FLAG IDs return 400; valid criteria without matches return 404; an uninitialized catalog returns 503. Lookups use immutable in-memory indexes, perform no persistent-state reads or downloads, and exclude removed records. Successfully saved local name edits and defaults become visible immediately; failed writes preserve the previous indexes. The public response excludes administrator selection and refresh diagnostics.

## Client lookup

Use the host's existing authentication and a principal with `module.view`:

```http
GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/TII
```

The response is a single manufacturer, for example:

```json
{
  "id": "<stable manufacturer identifier>",
  "flagId": "TII",
  "name": "Pal Mohan Electronics Pvt Ltd",
  "address1": "Mohan Plaza, 40-DLF Industrial Area, Kirti Nagar",
  "address2": "",
  "postalCode": "110015",
  "city": "New Delhi",
  "countryRegion": "",
  "country": "India",
  "region": "Asia",
  "url": "",
  "status": "active"
}
```

Names and addresses above illustrate a source entry, not a guaranteed automatic choice. IDs are case-insensitive; surrounding whitespace is trimmed. Invalid IDs return 400; unknown valid IDs return 404; requests before startup initialization completes return 503. A successfully initialized empty directory returns 404 until cron populates it. No lookup reads or deserializes database JSON.

## Administrator API and defaults

These endpoints require `module.edit`:

```http
GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers
```

Returns `entries`, `lastAttempt`, `lastSuccess` and `lastError`. Each entry has `flagId`, its effective `defaultManufacturerId`, `administratorSelected` and its `manufacturers` array. Copy a manufacturer's `id` from that array to select it:

```http
PUT /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/TII/default
Content-Type: application/json

{"manufacturerId":"<id from the administrator listing>"}
```

Restore automatic selection:

```http
PUT /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/TII/default
Content-Type: application/json

{"manufacturerId":null}
```

Manual synchronization and manufacturer mutations also require `module.edit`:

```http
POST /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/refresh
PUT /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/TII/items/{manufacturerId}
DELETE /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/TII/items/{manufacturerId}
```

PUT accepts manufacturer detail fields (`name`, `address1`, `address2`, `postalCode`, `city`, `countryRegion`, `country`, `region`, `url`, `status`) as JSON. It replaces these details and preserves the existing source identity and FLAG ID. The name is required and each field is limited to 4096 characters; the request body is limited to 65536 UTF-8 bytes. These operations return the committed administrator view. Removed records cannot be edited or reselected as defaults and are excluded from later downloads. There is no restore endpoint.

Default updates return the current administrator view. Invalid selections return 400; an unknown FLAG ID returns 404; database failure returns 503 and leaves the previous default in use. The update body is limited to 4096 bytes. The manufacturer must belong to that FLAG ID. Only the separate `GET manufacturers/lookup` endpoint is declared anonymous; all endpoints in this administrator section remain policy-protected.

## Storage and synchronization

The host supplies catalog JSON through the activation settings snapshot (`Settings.Value`), and `UpdateStateAsync<FlagState>` persists changes in the existing Module Properties table under module-managed `$state`. No new database table is created. State contains manufacturers, explicit `DefaultManufacturerId` overrides and refresh metadata. The effective default is exposed in the admin API even when selection is automatic.

On startup the module parses this supplied JSON once and builds immutable FLAG ID and normalized-name indexes. A new installation has no saved state: the cache starts empty without requiring the module database record to exist before the host commits installation. Refreshes, detail edits, removals and default changes are serialized. The indexes are replaced only after a successful database commit. Existing requests see the previous complete snapshot during updates. Independent host processes have independent caches; each must refresh through its schedule or restart to load changes made elsewhere.

The data source is the public JSON feed used by [DLMS FLAG ID directory](https://www.dlms.com/flag-id-directory/): `https://www.dlms.com/srv/FlagIdLoader.php?internal=false&langId=0`. Downloads have a 60-second deadline and an 8 MiB bound. Invalid, empty and explicitly partial responses are rejected, retaining prior manufacturers.

The source contains duplicate FLAG IDs and has no creation/update timestamps. Automatic selection therefore chooses the most complete record (nonempty address lines, postal code, city, country region, country, region and URL). Ties are deterministic and independent of source order. The module does not label that selection as the newest record.

Company names are normalized for casing, Unicode compatibility and whitespace. Same-name duplicates for an ID collapse to their most complete record. Different names remain selectable alternatives. Manufacturer identity does not depend on address, so an address change preserves an administrator override. A company-name change creates another identity and retains the old selection until an administrator changes it. Previously known manufacturers absent from a refresh are retained.

## Embedded Help

The module registers `IGXHelpProvider` through the same `AddHelp` mechanism as the other AMI modules. English Markdown guides are embedded in the assembly, so help is available without external files or internet access. Unknown topics return 404, cancellation propagates, and the host enforces `module.view` on:

```http
GET /api/modules/Gurux.DLMS.AMI.Flag/help?topic=module%3AGurux.DLMS.AMI.Flag
```

Topics: `module:Gurux.DLMS.AMI.Flag` for overview, `module:Gurux.DLMS.AMI.Flag:view` and `module:Gurux.DLMS.AMI.Flag:page:flag-directory` for administrator instructions. Requested cultures and versions fall back to the embedded English guides.

## Icon and assets

The current asset is [FlagIcon.svg](assets/FlagIcon.svg): the manufacturer-registry factory design from proposal 3. It uses the same 32 × 32 view box, blue `#1976D2`, rounded strokes and white details as the SMTP and Device Importer module icons. The module's `Icon` property loads the embedded SVG once for host navigation.

[Original three-proposal preview at 96 and 32 pixels](docs/icon-proposals.png).

The selected SVG is embedded in the assembly and copied to the output/publish `assets` directory. The workspace's selected asset is preserved; the removed proposal files are not recreated.
## Source conventions

The project generates XML API documentation with compilation and stores localizable UI and validation text in `Properties/Resources.resx`. MSBuild generates strongly typed accessors in `obj` through its standard resource-generation task; do not edit the generated designer. Add translated resource files using the same resource base name when needed.
