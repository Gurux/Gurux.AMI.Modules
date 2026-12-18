# Gurux.AMI.ScriptManagement

An AMI module for public C# script submissions, administrator review and publication in `Gurux/Gurux.AMI.Catalog`.

The module uses the existing AMI authorization, cryptography, endpoint and view APIs. The host-owned GXModuleOperation table holds versioned proposals, history and hashed receipt credentials. Immutable script source files are stored separately; normal queue operations no longer read or rewrite a single growing Module Properties JSON document. Module configuration remains in module settings; unbounded operation history is stored separately.

New community script submissions default to `CC0-1.0` (CC0 1.0 Universal). AMI publication confirmation uses the same license. Existing published releases and queued submissions retain their recorded license.

The review page opens at `/addin/Gurux.AMI.ScriptManagement`. The previous `/addin/Gurux.AMI.ScriptManagement/scripts` address remains supported. The short address requires the updated AMI client.

## Install and configure

```powershell
dotnet restore Custom/Gurux.AMI.ScriptManagement/Gurux.AMI.ScriptManagement.csproj --locked-mode
dotnet publish Custom/Gurux.AMI.ScriptManagement/Gurux.AMI.ScriptManagement.csproj -c Release --no-restore -p:AmiModuleReleaseVersion=4.1.2611.1103
```

Upload the produced module archive through AMI module management, then activate the module. The host must support durable settings, anonymous module endpoints, IGXAmiModuleStorage and IGXAmiAtomicOperation. Publication produces compatibility metadata and excludes host-provided contract/UI assemblies.

Open the module configuration as an administrator (`module.edit`):

- Enter the GitHub username that owns the personal access token.
- Enter a fine-grained GitHub token restricted to `Gurux/Gurux.AMI.Catalog`, with **Contents: read and write**. The account must have repository access and permission to push to `main`. Organization authorization/SSO and branch rules still apply.
- Save. The existing host cryptographic service encrypts the token before settings persistence. The password field stays blank after loading; leaving it blank preserves the saved token. The token is never returned by submission or catalog endpoints.

The repository, GitHub API host and branch are fixed. Uploaded source cannot choose a destination or cause credentials to be sent to another host. The module disables HTTP redirects when calling GitHub. Production hosts do not need Git, Python, PowerShell or a catalog checkout.

## Durable queue and source storage

No required filesystem setting is needed. Sources default to `<host content root>/App_Data/Gurux.AMI.ScriptManagement`, using server-generated GUID filenames ending in `.source`; the original `.cs` or `.csx` name remains in metadata. Set optional server `ScriptManagement:SourceDirectory` to an absolute private persistent directory when deployments replace the host content root. All hosts using the same metadata database must share that directory. Keep it outside static-file mappings and the module package, with write access restricted to the service identity and administrators.

The active proposal limit defaults to 100000 and can be set with server `ScriptManagement:MaximumPending` from 1 through 1000000. Each script remains limited to 64 KiB of strict UTF-8 bytes. The old aggregate 4 MiB queue-source limit and 10000-receipt count cap are removed. Completing a review retains metadata and immutable source history but removes that proposal from active queue counts. Completed receipt credentials expire after 90 days; pending receipts do not expire. The host initializes storage and prunes expired completed credentials before durable requests.

Host operations are enumerated in pages of at most 200, with ownership, active state and search filtering inside the module. Receipt owner scopes are specific to their submission, so receipt completion scans only that submission’s credentials. Counts and duplicate checks scan submission metadata, so their cost grows with retained history. Each request retains only its output page and the current host page.

Source is made durable before committing its metadata, after duplicate and quota checks in the serializable database transaction. An ambiguous database failure may leave an unreferenced final file; final files are intentionally never deleted automatically. Source integrity is checked with SHA-256 and source filenames never contain submitted path components. Back up metadata tables and source files together as one consistent dataset. The private source directory remains intact during module uninstall.

Operation persistence uses only IGXAmiModuleStorage and IGXAmiAtomicOperation. The host initializes storage before transactions; module metadata is stored in the shared module-owned submission scope, with the actual submitter retained in the payload and checked explicitly for reads. Legacy module tables and JSON queues are not read or migrated. This version starts a new queue. The host must provide both storage contracts.

## Enable submission without signing in

The existing AMI host requires an explicit opt-in for anonymous module routes. Merge these entries into the host configuration, preserving other existing entries:

```json
{
  "Modules": {
    "AnonymousEndpoints": [
      "GET /api/modules/Gurux.AMI.ScriptManagement/submit",
      "GET /api/modules/Gurux.AMI.ScriptManagement/catalog",
      "POST /api/modules/Gurux.AMI.ScriptManagement/submissions",
      "POST /api/modules/Gurux.AMI.ScriptManagement/submission-status"
    ]
  }
}
```

Restart the host/module after changing the allowlist so routing metadata is refreshed. The module declares only those four public endpoints; the host remains responsible for accepting the opt-in. Review endpoints and queue listing remain authenticated. Without the opt-in the host continues to require authentication for the declared public routes.

Share this URL with submitters (include your deployment's base path if applicable):

```text
https://your-ami-server/api/modules/Gurux.AMI.ScriptManagement/submit
```

The form supports new scripts and updates selected from the published catalog. It works without an AMI account and returns a receipt. It never exposes pending submissions or GitHub credentials. Anonymous submissions are limited to five per IP address per 15 minutes per host process. Configure trusted forwarded headers normally when using a reverse proxy; the module does not trust a client-supplied forwarding header itself.

Each source is limited to 64 KiB of UTF-8 text. HTTP bodies are bounded to 512 KiB, metadata fields to 4000 characters, and the active proposal count to the configured scalable limit (100000 by default). The public catalog is cached for five minutes per host to limit GitHub read requests; successful publication invalidates the cache. Failed refreshes have a one-minute cooldown and retain the last successful catalog when available. The admin queue can still be viewed and rejected during a catalog outage. Additional perimeter limits can be configured by the host operator.

Anonymous submission receipts include `{ id, kind, message, trackingToken }`. Keep the opaque tracking token privately: it authorizes only status polling through `POST submission-status` and cannot retrieve source or identity. Status is `Pending`, `Publishing`, `Approved`, or `Rejected`; approved receipts include the published version. Only SHA-256 token hashes are persisted. Authenticated queue responses contain no receipt secret or hash. Duplicate pending submissions reuse the proposal but issue independent valid receipts.

Completed receipts are retained for 90 days; pending receipts never expire. Receipt credentials are indexed database rows, without the former 10000-entry global cap. Host storage initialization prunes expired completed receipts. Approval/rejection completes every matching receipt in the same transaction that removes the proposal from the active queue; historical metadata and source remain available to storage maintenance. Publication still means the GitHub commit was accepted, not that Pages deployment finished. Status polling is opt-in and sends only the receipt ID and token. If a submission response is lost, the token cannot be recovered; clients should preserve a durable local send intent and report ambiguous sends rather than automatically replaying completed submissions.

## Review and publication

Open the module's **Script management** navigation page. GXTable requests one bounded metadata segment at a time and supports server search over script identifiers, filenames and descriptions. Rows display the script identifier, filename, submitter, submission time, **New/Update**, base version and review state. Select a row to fetch only that proposal's verified source and inspect its description, author, license and compatibility range. Approval/rejection stays disabled until the selected revision has loaded. Ordinary authenticated users see only their own submissions; administrators see the whole queue, including anonymous submissions.

The menu and row context menu expose **Approve and publish** and **Reject** only with `module.edit`. The server enforces that policy independently of the UI.

- **Approve and publish:** verifies the configured GitHub account, reads `main`, appends the immutable source and index entry, creates a commit and advances the branch without force. The source, `scripts/script-index.json` and any necessary `.gitattributes` rule are published atomically in that commit. Normal Catalog GitHub Actions deploys Pages afterward; the module does not claim deployment has finished when the push completes.
- **Reject:** completes the pending database proposal and every receipt as Rejected without making GitHub changes; immutable source and metadata history remain retained. Rejecting an update leaves its previously published versions intact.

An update records the published base version at submission. If the catalog has advanced before approval, publication stops and retains the proposal for review; reject it and submit against the current version. No published versions are overwritten. Source bytes are hashed and preserved exactly in `scripts/files/<sha256>/<filename>`, and index paths remain relative as `files/<sha256>/<filename>`.

Versions follow `examples/scripts/release-script.ps1`: `4.1.yyMM.revision` in UTC, with a baseline revision of `day * 100 + 1`, incrementing past existing same-month releases. An identical latest `4.1.*` release is recognized on retry. Legacy versions can be update bases and migrate to the new version convention.

Failed or cancelled publication retains the submission. Review claims are persisted with a five-minute lease, preventing simultaneous approve/reject. Publication has a two-minute deadline. After a restart, expired claims become reviewable. If a request fails after GitHub has accepted its commit, retry checks the existing release before creating anything new. Concurrent branch changes trigger a bounded rebuild/retry rather than a forced push.

Submitted code is never compiled or executed by the module. Administrator review should verify its intended behavior and license before approving it.

GitHub API references: [trees](https://docs.github.com/en/rest/git/trees#create-a-tree), [commits](https://docs.github.com/en/rest/git/commits#create-a-commit), [non-forced ref updates](https://docs.github.com/en/rest/git/refs#update-a-reference). The catalog reader supports the Contents API's large-file `encoding: none` response by reading the pinned Git blob; decoded catalog files are limited to 4 MiB.

## Endpoints

All paths below are relative to `/api/modules/Gurux.AMI.ScriptManagement/`.

| Method/path | Access | Result |
| --- | --- | --- |
| `GET submit` | Anonymous host opt-in | Public submission form |
| `GET catalog` | Anonymous host opt-in | Latest published version per script |
| `POST submissions` | Anonymous host opt-in | Bounded `SubmitScriptRequest`; receipt only |
| `POST submission-status` | Anonymous host opt-in | `{ id, trackingToken }`; returns `{ id, status, version? }` or indistinguishable HTTP 404 for unknown ID/wrong token |
| `GET submissions?offset=0&limit=50&search=Example` | Authenticated/module access | Source-free active metadata page, ownership filtered in SQL; X-Total-Count header. Limit 1..200, search at most 256 characters |
| `GET submissions/{id}` | Authenticated/module access | Verified source only for its owner or module.edit administrator; unknown and unauthorized identities return the same HTTP 404 |
| `POST approve` | `module.edit` | `ReviewScriptRequest` with proposal ID/revision; published version/commit |
| `POST reject` | `module.edit` | Completes the reviewed proposal and its receipts; HTTP 204 |

## Verification

```powershell
dotnet test Custom/Gurux.AMI.ScriptManagement/Tests/ScriptManagement.Tests.csproj -c Release
```

Tests use real private SQLite databases with the host-owned operation ORM schema, immutable source files, a legacy-state stub and controlled HTTP handlers. Large queues are covered by 1100-row SQL paging and a 5002-row UI fixture, alongside the old aggregate-source and receipt-count boundaries. They cover anonymous request declarations and limits, queue persistence/restart, ownership, update bases, concurrent reviews, failure/retry, encoded source rendering, admin menus, token encryption, immutable catalog history, versions and atomic GitHub commits. They never publish to a live GitHub repository.
