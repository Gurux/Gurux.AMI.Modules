# Device profile submissions

AMI runtime module for anonymous GXC submissions, authenticated review and GitHub pull requests. GXC remains the source; the DeviceProfiles repository's existing automation generates JSON after merge. This module does not change Director or enable uploads in it yet.

The review page opens at `/addin/Gurux.DLMS.AMI.DeviceProfiles`. The previous `/addin/Gurux.DLMS.AMI.DeviceProfiles/device-profiles` address remains supported. The short address requires the updated AMI client.

## Build and install

Build the updated AMI host and Module contract together. Deploy the host first: it must resolve `Gurux.DLMS` as a shared library. The module ZIP excludes its private core DLL and includes `module.compatibility.json` with the required host version. This module requires the new `AllowAnonymous` contract, so it cannot run on an older host.

```powershell
dotnet publish Custom/Gurux.DLMS.AMI.DeviceProfiles/Gurux.DLMS.AMI.DeviceProfiles.csproj -c Release
```

The publish target produces the module archive for AMI module management. Upload the updated module or use the normal development loader with its published DLL. The host-owned GXModuleOperation table stores indexed, versioned submission metadata; GXC text stays in immutable private files. The module uses IGXAmiModuleStorage and IGXAmiAtomicOperation exclusively for metadata. It creates no profile-specific metadata table and does not read, import or update older storage formats.

## Persistent source storage

No InboxPath setting is required. Source files default to `<host content root>/App_Data/Gurux.DLMS.AMI.DeviceProfiles`, named by server-generated submission GUID. Set the optional `DeviceProfiles:SourceDirectory` to an absolute private directory on a persistent volume when host release directories change during deployment. Keep it outside static-file mappings and the module package; only the AMI service identity and administrators should be able to write it. Hosts sharing one AMI database must use the same persistent source directory.

The default retained count is 100000, configurable from 1 to 1000000. Each GXC remains limited to 2 MiB of UTF-8 data. There is no four-MiB aggregate source limit. Reviewed and published submissions still count; this module does not automatically delete sources or review history.

Optional server configuration and the anonymous endpoint allowlist:

```json
{
  "DeviceProfiles": {
    "MaxSubmissions": 100000,
    "Owner": "Gurux",
    "Repository": "Gurux.DLMS.DeviceProfiles",
    "BaseBranch": "main"
  },
  "Modules": {
    "AnonymousEndpoints": [
      "POST /api/modules/Gurux.DLMS.AMI.DeviceProfiles/submissions",
      "POST /api/modules/Gurux.DLMS.AMI.DeviceProfiles/submission-status"
    ]
  }
}
```

Back up the AMI metadata database and source directory as one consistent dataset. Restoring database metadata without its matching sources leaves those profiles unavailable. Source reads verify SHA-256 and reject missing, corrupt, oversized or linked files; filenames never use submitter-supplied path components.

Duplicate detection and count admission use the same serializable metadata transaction as insertion. After those checks, a source is written to a private temporary file, flushed and atomically moved without overwriting an existing final source. Metadata commits only after the source is durable. A failed or ambiguous database commit may leave an unreferenced final file; it is deliberately retained rather than risking deletion of committed data. Any orphan maintenance must verify references in the matching database backup before removing files. Module uninstall follows host operation-retention behavior and never automatically deletes the private source directory.

## Host operation storage

The internal `$inbox` owner groups all anonymous submissions into one moderation queue. Only authenticated `module.edit` endpoints expose review metadata; anonymous status reads still require the hashed receipt credential. Startup does not access module state, and first use initializes only host operation storage. Older profile tables, Module Properties queues and filesystem JSON are unsupported and remain untouched.

Supply `DeviceProfiles__GitHubToken` through the server's secret store/environment. Use a GitHub App installation token or a fine-grained repository token with Contents and Pull requests write permission. Installation tokens expire: an external secret provider must refresh them, or use a managed fine-grained token initially. The module reads server configuration at activation; restart the module after changing options/token. Never put the token in AMI browser settings, uploaded files, source control or Director.

The anonymous route is disabled by default. Both the module's declaration and the exact host method/route entry are required. Other routes always require authentication and the module resource policies. Removing an allowlist entry denies anonymous dispatch immediately; enabling one requires module restart or endpoint refresh so routing metadata is rebuilt. Restart the AMI host when changing file-based configuration for predictable deployment behavior.

Use HTTPS. At the public reverse proxy, also configure request-body/time limits and abuse protection. The module accepts at most 8 MiB per JSON request and 2 MiB per GXC, limits XML depth/node count, permits two simultaneous uploads, and allows five attempts per connection IP and 100 attempts globally per hour. These in-memory limits reset on module restart. Behind a proxy, configure ASP.NET's trusted forwarded headers; otherwise all clients share the proxy's address. Untrusted forwarded headers are never parsed by the module itself.

## Director upload contract

`POST /api/modules/Gurux.DLMS.AMI.DeviceProfiles/submissions`

Content-Type: `application/json`. No authorization header required when the host explicitly allows this route.

```json
{
  "manufacturer": "Kamstrup",
  "model": "Omnipower",
  "firmware": "",
  "interface": "HDLC",
  "authentication": "Low",
  "description": "Successfully read using the optical port.",
  "acceptPublication": true,
  "gxc": "<ArrayOfGXDLMSDevice xmlns=\"Gurux1\">...</ArrayOfGXDLMSDevice>"
}
```

`acceptPublication` means the user has the right to submit the profile and agrees to public distribution under CC0 1.0. Director should show this consent and sanitize its export before sending; the server sanitizes independently. Manufacturer/model/optional firmware become path components. Interface and authentication must be exact Gurux enum names. Authentication and an explicit InterfaceType in the GXC must match the metadata. One device and at least one COSEM object are required.

Success: HTTP 202, `{ "id": "<uuid>", "status": "Pending", "trackingToken": "<opaque receipt>" }`. The token is returned only once. The receiver persists only its SHA-256 hash. Anonymous callers can POST `{ "id": "<uuid>", "trackingToken": "<opaque receipt>" }` to `/api/modules/Gurux.DLMS.AMI.DeviceProfiles/submission-status` to obtain only `id` and `status`. Wrong tokens and missing IDs both return 404. There is no anonymous list, profile download, reviewer detail or PR URL endpoint. Existing submissions without a receipt remain private and cannot be polled anonymously. Other responses: 400 invalid content, 409 duplicate/full inbox, 413 oversized request, 429 rate/concurrency limit.

Only allowed protocol settings, COSEM class/logical-name/version, attribute/method type and access metadata, scaler and unit are retained. Passwords, keys, system titles, connection settings, object descriptions, measurement values, profile buffers and unknown extensions are discarded. This conservative export also discards other object-specific settings, including capture definitions; reviewers should assess whether the resulting source is useful for that device. Protocol client/server addresses are retained as generic communication settings. No original GXC is persisted.

## Publish from AMI

In AMI, select one saved device template and choose **Publish to community**. The submitting user needs `devicetemplate.view` and `devicetemplate.add`, including normal template ownership/group access. Enter the public manufacturer/model, optional firmware variant and description, and select the saved communication profile. Confirm anonymous CC0 publication. The AMI server re-reads the authorized saved template and exports only reusable protocol/COSEM metadata; the browser cannot submit arbitrary source through this action.

AMI keeps the receipt credential data-protected in its normal database and polls review results without retaining a browser request. Existing script receipts are preserved when the nullable content-type routing column is added. Pending and approved-but-not-yet-published submissions remain pending to the sender. Creating the GitHub PR completes the sender's approved notification; rejection completes the rejected notification. A PR still needs normal repository review/merge before public index publication. Restarting the submitting AMI server resumes polling; its data protection keys must be preserved.

Both anonymous routes in the configuration example must be allowed by the receiving host. Merely installing the module does not bypass the host allowlist.

## Review and publish

Open the **Device profiles** module page as a user with `module.edit` and access to the module. GXTable requests one metadata page at a time; use its page controls and manufacturer/model search. GXC files are loaded only for a selected submission or publication. Select a submission and inspect the exact sanitized GXC. Approve it, or reject it with a reason. Approved submissions expose **Create GitHub pull request**. This is an explicit server-side action; approval alone does not contact GitHub.

States: Pending → Approved or Rejected; Approved → Pull request created. Rejection is final for that submission. Review records contain the AMI user identifier and UTC time. A durable five-minute lease in the metadata row prevents concurrent publishers across request scopes. GitHub I/O runs outside database transactions and has a two-minute operation deadline. Canceled attempts release their claim when the host is still running; a claim left by a stopped process expires before retry. Publishing uses a deterministic `profile-submissions/<id>` branch and searches existing PRs on retry, including closed/merged PRs. It never pushes directly to the base branch or merges a PR. A GitHub failure preserves approval and shows a retryable publication error.

The destination is `<manufacturer>/<model>/<interface>[/<firmware>]/<authentication-lowercase>.gxc`. Updating an existing path happens in the PR, where GitHub shows the diff. The JSON generation and final merge remain the existing repository workflow.

Private management endpoints, all requiring `module.edit` plus module access:

* `GET submissions?offset=0&limit=50&search=Maker`: metadata array without GXC payloads. The X-Total-Count response header contains the filtered total. Offset must be nonnegative, limit is 1..200 (default 50), and search is a manufacturer/model substring of at most 256 characters. The module scans host pages of at most 200 operations inside one consistent host transaction, filters and counts metadata, and retains only the requested page. Ordering follows host creation time and storage key, newest first. Admission checks also scan metadata; cost grows with retained submissions. These operations never enumerate source files.
* `GET submissions/{id}`: sanitized source and review record.
* `POST submissions/{id}/review`: `{ "approve": true, "note": "Reviewed" }`.
* `POST submissions/{id}/publish`: creates or recovers the PR.

## Verification

```powershell
dotnet test Custom/Gurux.DLMS.AMI.DeviceProfiles/Tests/DeviceProfiles.Tests.csproj
dotnet build Custom/Gurux.DLMS.AMI.DeviceProfiles/Gurux.DLMS.AMI.DeviceProfiles.csproj -t:Rebuild
```

Tests use a host operation-storage and atomic-transaction contract harness, real immutable source files, a legacy-state access detector and fake GitHub transports. They cover bounded 1100-row scans, stable equal-time paging, selected-only source loading, receipt privacy, duplicates/quotas, concurrent review/publication, cancellation after provisional saves, lease expiry, corrupt sources and failure rollback. They do not execute the production host storage implementation, publish to GitHub or run a production AMI database restart.

## AMI import compatibility validation

Submission validates both the received GXC (after removing private connection fields) and the sanitized publication using AMI's actual device-template importer. The resulting single GXDeviceTemplate must also survive JSON serialization and deserialization with its COSEM objects. Import failures return HTTP 400 before any inbox record is written; invalid scalar values are not silently corrected by sanitization.

The AMI host supplies its importer through the keyed Action<string> service `Gurux.DLMS.AMI.DeviceTemplate.ValidateImport`. This keeps the module independent of the host's client implementation and uses the importer version installed with AMI. Update AMI together with this module. A host without this validation capability receives HTTP 503 for submissions, and the module does not queue an unchecked profile.

## Existing GitHub profiles

Before an accepted submission enters the private inbox, the receiver reads its destination path from the configured repository and BaseBranch. An identical file returns HTTP 409 with code `profile_already_exists`; no review record is created. Comparison uses the Git blob hash first, then sanitized/normalized GXC content so XML formatting and line endings do not create duplicates. Updated content at an existing path and new paths remain eligible for review. GitHub blob retrieval supports files whose inline content is omitted.

The read has a ten-second deadline. A GitHub read/rate-limit failure returns HTTP 503 with Retry-After instead of queuing unchecked content. Reads of the public repository do not require a GitHub token; configuring the server token also authenticates these reads. Publication still requires the configured token and reviewer approval. This check reads the target branch; unmerged pull requests are not considered published files, and GitHub can change after a submission is checked.
