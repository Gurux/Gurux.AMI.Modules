# Script management implementation

Historical record: superseded by the host storage implementation. Current storage uses IGXAmiModuleStorage and IGXAmiAtomicOperation exclusively, with no legacy data import or module-owned schema preparation.

Implement only the new Gurux.AMI.ScriptManagement project; existing Module, Shared and other module projects remain unchanged. Use the published Module 5.0.2611.902 contracts and UI Components 4.0.2611.902.

1. Store bounded, immutable submissions with IGXAmiModuleSettingsSnapshot.ReadStateAsync/UpdateStateAsync. The existing module settings table supplies persistence and concurrency. Claim reviews using expiring leases. Remove rejected submissions; remove approved submissions only after successful publication. Retain failures for retry.
2. Publish through GitHub's Git Data API to Gurux/Gurux.AMI.Catalog/main. Verify configured GitHub user and encrypted token. Append source and catalog metadata atomically using a non-forced ref update. Follow examples/scripts/release-script.ps1 for immutable hashes, 4.1.yyMM.day-sequence versions and script-index layout. Never execute uploaded scripts. Detect stale update bases and idempotent publication retries.
3. Expose authenticated queue/review endpoints and an opt-in anonymous submission endpoint/form. Review/configuration require module.edit. Anonymous endpoints require the existing host allowlist; enforce body, source, queue and rate limits. Do not send credentials to clients or log them.
4. Add a GXTable with source preview, author, New/Update, base version, state and admin approve/reject menus. Add submission forms and a configuration editor using the host crypto service. Provide clear publication errors and refresh results.
5. Test queue persistence, authorization declarations, anonymous limits, approval/rejection, retry/concurrency, GitHub commit atomicity, token handling, versions, immutable history and source integrity. Build and publish the new module; inspect ZIP exclusions and compatibility metadata. No live GitHub writes during implementation.

Implementation decisions: anonymous submission is supported as requested; the host operator enables its exact routes. Submitted updates name a base version. Rejection deletes the proposal, preserving previously published versions. GitHub credentials are per installation and usable only on fixed api.github.com endpoints. No Git CLI, Python, local checkout or PowerShell dependency on the production host.
