# Gurux AMI Device Importer

Import meters from CSV/TXT files or pasted text into Gurux AMI using an existing
device template. Confirm import checks the input automatically; Preview import is optional.

The module ID is `Gurux.AMI.Device.Importer`. It uses the host application's
device repositories, policies and shared `GXModuleOperation` storage. It creates
no module-specific table and does not add or remove authorization policies.

## Requirements and permissions

Use an AMI host compatible with the Gurux module and shared contracts referenced
in [Gurux.AMI.Device.Importer.csproj](Gurux.AMI.Device.Importer.csproj).
The current project uses NuGet packages for Module, Shared, Services, Http and UI Components.
The host must provide compatible IGXAmiModuleStorage and IGXAmiAtomicOperation contracts,
including serializable transactions and notification attribution. Deploy matching host
contracts before installing the updated module.
Create a device template in AMI before importing.

| Operation | Required policy |
| --- | --- |
| Open the import view, preview, and import devices | `device.add` and `device.view` |
| Update accessible existing devices by name | `device.edit`, in addition to the import policies |
| Load accessible existing groups | `devicegroup.view` |
| Create an optional batch group | `devicegroup.add` |

The host also enforces access to device templates, devices, and groups through
its existing APIs and repositories. Preview and import endpoints use services
from the authenticated host scope through `AmiModuleContext.HostServices`.

## Help

The module registers embedded Markdown help using the same host integration as
SMTP, Scalar, and Swagger. Open Help while the import view is active to read the
import guide. Hiding or closing the view restores the previous help context.

Topics are `module:Gurux.AMI.Device.Importer` and
`module:Gurux.AMI.Device.Importer:view`. The module provides only a user-facing
extension view, with no separate module configuration view. English content is
used when another culture is requested.
The host exposes `GET /api/modules/Gurux.AMI.Device.Importer/help`; reading help
requires `module.view`. The existing import permissions still apply to device operations.

## Import workflow

The view uses separate **Import**, **Preview**, and **Server imports** tabs.
The Preview tab contains the proposed create/update actions; Server imports shows
accepted background jobs, cancellation and downloadable reports.

1. After installing the module, open its **Extension** view and select the **Import** tab.
2. Search for and select a device template in the searchable dropdown. Its DLMS settings determine the
   applicable columns; client system title, authentication key and block cipher key are optional overrides.
3. Select a batch size. The UI offers 10, 50, 100, 500, and 1000 devices per request;
   the server accepts 1 through 1000. The default is 100.
4. Enable **Serial number**, **Meter establishes the connection**, or
   **Update accessible existing devices by name** as needed.
5. Optionally search for and select an existing batch group in the group dropdown,
   or enter a name for a new group. A new group is created only after confirmation.
   Selecting an existing group clears the new group name.
6. Upload a CSV/TXT file of up to 10 MiB, or paste rows into the text field.
7. Optionally click **Preview import** to open the **Preview** tab and review the 50-row pages of device names, create/update actions, counts,
   and existing device IDs. The preview does not save devices or groups and does
   not display security keys.
8. On the **Import** tab, click **Confirm import**. If no unchanged preview is available, all batches are checked automatically before the job is submitted to the server. Validation errors or cancellation during checking stop submission without creating an import job. After acceptance, the server saves devices in batches independently of this page.

An unchanged manual preview is reused. Changing the input or import settings causes
Confirm import to check the updated input automatically. Immediately before
saving, the server checks that the create/update actions and target IDs still
match the checked plan. A changed plan returns HTTP 409; review the affected devices
and use Preview import before confirming again. An uncertain submission retry
retains its original job identifier and preview tokens instead of creating a new job.
Final lookup, action checks, device writes and the durable result receipt run inside
one serializable host transaction through `IGXAmiAtomicOperation`. Preview itself
does not reserve records. Hosts without this contract are not supported.

## Input format

Do not include a header row. Use commas or semicolons as delimiters. Quoted
fields can contain either delimiter and line breaks. Escape a quotation mark
inside a quoted field by doubling it. Blank lines and comment lines beginning
with `#` are ignored.

Column order is significant:

| Column | When to include it | Format |
| --- | --- | --- |
| Device name | Always | Nonempty name, unique within the input |
| Host | Unless the meter establishes the connection | Nonempty host name or IP address |
| Port | Unless the meter establishes the connection | Integer from 1 through 65535 |
| Serial number | When **Serial number** is enabled | Positive 64-bit signed integer, used as the DLMS physical address |
| Server system title | Security enabled and `PreEstablished` enabled in the template | 8 bytes in hexadecimal |
| Client system title | Optional override when security is enabled | 8 bytes in hexadecimal when supplied |
| Authentication key | Optional override when security is enabled | 16 bytes, or 32 bytes for security suite 2, in hexadecimal when supplied |
| Block cipher key | Optional override when security is enabled | 16 bytes, or 32 bytes for security suite 2, in hexadecimal when supplied |

Hexadecimal values may contain spaces, colons, or hyphens. Omit host, port,
serial number and server system title columns when their corresponding options
do not apply. Optional client system title and key columns may be omitted from
the end of the row, or left blank when a later optional field is supplied.
Omitted or blank overrides retain template values; these values may be unset.
Nonempty supplied or inherited security values must have valid lengths. Device names are compared
ordinally and case-sensitively; duplicate names in the input are rejected.

### Examples

Basic import using template security values, with serial numbers and pre-established connections disabled:

```text
# name;host;port
Test-1234,localhost,4059
meter-001;192.0.2.10;4059
"Meter, west wing";192.0.2.11;4059
"Meter ""main""";192.0.2.12;4059
```

With **Serial number** enabled:

```text
meter-001;192.0.2.10;4059;12345678
```

When the meter establishes the connection and security is disabled:

```text
meter-001
```

With security enabled, security suite 0 or 1, and `PreEstablished` disabled
(illustrative values; replace them with the meter's configured values):

```text
meter-001;192.0.2.10;4059;0011223344556677;00112233445566778899AABBCCDDEEFF;FFEEDDCCBBAA99887766554433221100
```

For `PreEstablished`, insert the server system title immediately before the
client system title. When serial numbers are enabled, insert the serial number
after the port, or after the name when host and port are omitted.

## Updating existing devices

**Update accessible existing devices by name** searches only devices accessible
to the current user. A single exact name match is updated; no match creates a
new device. Multiple accessible matches reject the affected batch before it is
written.

Even create-only imports check accessible device names. If a name already exists,
the import is rejected rather than creating a duplicate. Enable updates or choose
another name and preview again. This duplicate check requires `device.view` for
all imports and does not inspect devices inaccessible to the user.

Updates include only the device name, DLMS settings, wait time, resend count, media
type, and media settings. The selected template is used for new devices; existing
device template assignments are retained. Existing groups and other fields are
preserved; an optional batch group is associated through the host repository.
Imports use late binding, allowing device objects to be created when read from
the meter.

## Errors and cancellation

Input rows are parsed and validated before the UI sends any write requests.
The server validates each batch again, including system title lengths, security
suite, authentication and block cipher keys, and any dedicated key. These checks
also apply to direct HTTP requests. Errors are reported through AMI's
`IGXNotificationService`, as in the SMTP module. Unexpected server errors are
logged; clients receive a generic error message instead of internal details.

**Cancel** stops subsequent batches and requests cancellation of the current
request. Previously saved batches remain. The current component retains batch
tokens and confirmed counts so **Resume import** can retry the unconfirmed batch
with the same token and skip already confirmed batches. A successful retry receipt
confirms a previous save without writing it again.

An optional batch group created before a failed or cancelled import also
remains. Once its creation is confirmed, the component selects that group and
reuses it on resume. If the group creation response is lost, further creation is
blocked: search for and select the group, and create a new preview.
The module does not automatically delete groups that may contain useful data.

### Retry scope and limits

Preview plans and committed results are owner-scoped `GXModuleOperation` records,
accessed only through `IGXAmiModuleStorage`. Tokens retain their original one-hour
expiry. Each account can retain at most 2000 unexpired batch tokens, including
completed batches. Stored payloads contain only names, action/ID snapshots,
fingerprints and confirmed identifiers; device settings and security keys are excluded.

The host serializable transaction commits device writes and the completed result
together. Identical concurrent retries cannot write the same batch twice. A failed
or cancelled transaction rolls back its changes and leaves the original preview
available for a safe retry. A lost response after commit returns the saved result.
All retries recheck current policies, visibility and group associations.

Changed input, changed device actions, changed group associations after commit,
unknown or expired tokens and malformed stored metadata return HTTP 409. Malformed
metadata affects only its own token. Use a new preview when the plan has changed.

Multiple AMI instances share these operations through the same database. Preview
files, file locks, sticky routing and `DeviceImporter:ReceiptDirectory` are no longer
used. Old preview files and module-specific receipt tables are neither read nor
migrated. Create a new preview after upgrading; existing devices and groups remain.

### Checkpoints and reports

After preview, use **Save checkpoint** before importing. Select an existing group
or omit group creation to make this available. A new group request cannot be
checkpointed until its creation has been confirmed and selected; this prevents
blind group duplication after a lost response.

After a page reload or module restart, load the original device input, ensure the
original template is available, then load the checkpoint JSON file. It restores
the template, options, existing group selection, and original batch tokens. Input
and template fingerprints must match. **Resume import** sends every restored
batch to the authenticated host; cached successful receipts confirm prior writes
without writing twice. A checkpoint never authorizes a write or proves success.

**Download import report** exports device names, IDs, proposed create/update
actions, and pending, confirmed, or uncertain outcomes. Reports remain available
after completion or interruption. Checkpoints and CSV reports exclude device
settings and security keys. Keep the original source file separately and resume
within the original one-hour token lifetime.

### Host integration and notifications

The module uses the shared `IGXAmiAtomicOperation` contract. Its lookup reads only
candidate IDs from the active connection, then filters them with public
`IDeviceRepository.ListAsync` Included queries of at most 500 IDs. Device view
policies, group membership and record visibility remain enforced by the host
repository; inaccessible candidates cannot influence the import plan.

The module supplies `GXAmiAtomicOperationOptions` to attribute only source-free
`device.add` and `device.edit` notifications to this importer. The host contains
no importer-specific keyed delegates, name lookup or notification decoder.
General repository transactions and the versioned notification batch transport
remain reusable by other modules.

The importer subscribes through the existing module event hub to
`(string Channel, List<GXTarget> Notifications)` events with the channel
`client.notifications`. The host publishes a separate list for each already
authorized recipient before SignalR delivery. The subscription is released on
module stop and is also owned by the module generation.

Only SignalR device notifications produced by the importer are compacted, per
recipient and action, during the normal flush interval. Version-one summaries use
`batchVersion: 1` with authorized GUID `ids`; the generic Client decoder expands edit IDs
for existing detail-view subscriptions. Workflow events, email, push, and other
users' unrelated updates retain their original events. Each committed batch can
refresh the UI even when a later batch is cancelled or fails.

## Progress reporting

The component uses the host's `Gurux.UI.Components.IGXProgress` service for
confirmed device counts, busy state, and cancellation. Set its optional
`ImportProgress` parameter to use another `IGXProgress` service instead.
The operation starts with the confirmed count (including completed batches when
resuming) and updates after each successful batch response. `Total` is the number
of devices in the entire import. Subscribe to `Changed` and read `Items` to
observe the counts. The operation is removed when its scope is disposed.

```razor
<DeviceImporterExtension ImportProgress="_importProgress" />

@code {
    private readonly GXProgressService _importProgress = new();
}
```

For direct repository-based imports, use the `DeviceImportWriter.WriteAsync`
overload with a final `IGXProgress? progress` argument. Its operation starts after
preparation with zero completed devices, then updates to the batch size after a
successful repository write. The existing overload remains available.

The repository does not expose progress within a write. Failed or cancelled
operations do not report unconfirmed devices as complete. Progress listeners
should not throw: their exceptions can propagate even after data has been saved.
Use the component's dispatcher when updating Blazor state from another context.
Progress updates are local service notifications, not streamed HTTP notifications.

## HTTP endpoints

Both endpoints require `device.add` and `device.view` and accept a JSON `DeviceImportBatch`
containing `devices`, optional `groups` with existing IDs, and
`updateExistingDevices`. Each request must contain 1 through 1000 devices and at most 100 groups.

| Method and path | Result |
| --- | --- |
| `POST api/modules/Gurux.AMI.Device.Importer/preview` | A `previewToken` and `devices` array containing `name`, `id`, and `update`; no settings or keys |
| `POST api/modules/Gurux.AMI.Device.Importer/import` | An `ids` array containing saved device IDs |

Bodies are limited to 16 MiB of UTF-8 bytes before JSON deserialization, including requests without Content-Length. Device names and media types have a 64-character limit; settings and media settings have limits of 65536 and 16384 characters respectively.

Invalid requests return HTTP 400, oversized bodies return HTTP 413, denied access returns HTTP 403, preview or retry
conflicts return HTTP 409, and unexpected failures return HTTP 500.
Error responses use `application/problem+json` with
`title`, `detail`, and `status` fields.

The server requires a preview token for each batch. Confirm import obtains these
automatically when needed; a separate Preview import click is optional in the UI.
Direct API clients must call the preview endpoint for every batch before submission.
Send the original `devices` and `updateExistingDevices` unchanged to the import
endpoint, adding the returned `previewToken`. Do not replace input device IDs
with IDs from preview rows. Optional existing group IDs can be supplied at the
first import attempt; keep those associations unchanged for every retry.

Direct calls to `DeviceImportWriter.WriteAsync` still validate and resolve names,
but do not use HTTP preview receipts. Callers using the writer directly are
responsible for confirmation and retry coordination.

## Source layout

| Folder | Responsibility |
| --- | --- |
| Import | Parsing, validation, previews, device writes and import endpoints |
| Jobs | Durable queue, background processing, job endpoints and device notification summaries |
| Reports | Report rows, statuses and CSV export |
| Recovery | Portable checkpoints and recovery validation |
| Components | Importer Razor view and all its companion partial files |
| Help | Contextual help content and provider |
| Properties | Localized resources |
| assets | Embedded module icon |
| Tests | Lightweight checks, component confirmation tests and atomic integration tests |

The module entry point remains in DeviceImporterModule.cs at the project root.
Public types retain their existing Gurux.AMI.Device.Importer namespaces. Internal
import helpers use Gurux.AMI.Device.Importer.Import; internal queue helpers use
Gurux.AMI.Device.Importer.Jobs. The Razor view explicitly declares its existing
namespace so moving it does not change the component type or route.

## Development and packaging

Use the .NET 10 SDK. Run these commands from the module directory:

```powershell
dotnet build Gurux.AMI.Device.Importer.csproj
dotnet run --project Tests/Importer.Checks.csproj
dotnet test Tests/Components/Importer.Component.Tests.csproj
dotnet test Tests/Atomic/Importer.Atomic.Tests.csproj
dotnet publish Gurux.AMI.Device.Importer.csproj -c Release
```

The default publish archive is `bin/Release/Gurux.AMI.Device.Importer-0.0.1-local.zip`.
Shared host and framework assemblies are filtered by the repository's
Directory.Build.targets; private dependencies remain in the deployment output.
Gurux.Net, Gurux.Serial and Gurux.Terminal are supplied by Gurux.Client and are
excluded from the archive, including symbols, XML documentation and resource
satellites. Matching files left by earlier publishes are removed before ZIP
creation. The project keeps the package references needed to compile.
Publishing also generates module.compatibility.json, using the same metadata
and versioned archive convention as SMTP, Scalar, and Swagger.

To generate XML API documentation and check for missing or malformed comments:

```powershell
dotnet build -p:GenerateDocumentationFile=true "-warnaserror:CS1591,CS1570,CS1572,CS1573,CS1584,CS1658"
```

The XML file is generated beside the built assembly.

To check a newly published archive for host-provided media libraries:

```powershell
./Tests/Verify-PublishArchive.ps1 -ArchivePath bin/Release/Gurux.AMI.Device.Importer-0.0.1-local.zip
```

The Components/DeviceImporterExtension.razor file contains the form markup and bounded preview page. The parser reads template JSON once and yields periodically during browser parsing; complete input is still validated before any preview is accepted.

The Razor file contains the form markup. Its companion
`Components/DeviceImporterExtension.razor.cs` contains component state and operation logic.
