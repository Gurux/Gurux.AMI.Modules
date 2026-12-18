# FLAG ID implementation plan

Goal: Scheduled manufacturer directory, Module Properties JSON persistence, cached lookup, administrator-selected defaults.
Architecture: Host ReadStateAsync/UpdateStateAsync store durable state. A singleton catalog publishes complete immutable dictionary snapshots after commits. Relative routes use Gurux.DLMS.AMI.Flag.
Tech stack: .NET 10 Razor, AMI Module 5.0.2611.1101, xUnit and bUnit.
Spec: design.md plus the user's approved amendment: return one default manufacturer, initially the most complete, with an administrator override preserved across refreshes.

## Constraints
All files stay in Custom/Gurux.DLMS.AMI.Flag; CRLF text; braces on all control flow; no changes to host, solution, catalog or .gitignore. Work directly in the user-specified module directory. No commit or deployment requested.

## Review focus
- Source order changes cannot change an admin selection.
- Failed downloads and failed commits leave old lookups working.
- Read requests never deserialize database JSON.
- Address changes preserve manufacturer identity and admin override.
- Concurrent refresh/default updates publish only committed complete snapshots.

## Tasks
1. [x] Tests first: feed parsing, normalized stable identities, completeness selection and bounds; implement Models.cs and FlagDirectoryClient.cs. Verify with dotnet test Tests/Gurux.DLMS.AMI.Flag.Tests.csproj.
2. [x] Tests first: startup, in-memory reads, merge/update, durable defaults, failure and concurrency; implement FlagCatalog.cs. Run the entire test project.
3. [x] Tests first: API status/policies and default update, administrator UI selection and search. Implement GXFlagModule.cs, FlagEndpoints.cs and FlagAdministration.razor. Run the entire test project and Release build.
4. [x] Add README (installation, host cron configuration, HTTP requests and defaults), publish-check the independent project, review changes, address important findings and verify only module files were changed.

## Execution record
Implementation authorized by the user in the current conversation. Implementation is inline; independent final code review follows. No changes or commits outside the module.

Task 1: RED 9 failed with unimplemented feed reader; GREEN 9/9. Test assertion corrected to accept JsonException subtypes emitted by JsonDocument.Parse.
Task 2: RED 7 new catalog tests failed; GREEN suite 16/16.
Task 3: RED 13 endpoint/UI tests failed; GREEN suite 29/29.

Final review: independent read-only review found one Important issue: the currently checked automatic radio could not be pinned explicitly. Two regression cases (duplicate and singleton IDs) failed before adding the pin-current action; the complete suite then passed 32/32.

Final validation coverage: save-failure browser-state simulation passes with the existing renderer behavior. Added streamed response limit, in-progress stream cancellation and cancellation-before-commit tests; suite 35/35. No deferred source/test findings remain. Actual host authentication, hydrated-browser rendering, deployed cron scheduling and real database outage injection require deployment integration checks; none was claimed as executed.

Live read-only probe: downloaded 1645 rows / 1639 FLAG IDs. Catalog produced 1639 entries with three distinct-name duplicate groups after normalization. An admin override survived serialized state restart; 1000 subsequent lookups made zero persistent-state reads. Live JSON state size was 588141 characters.

Task 4: Release publish produced the module ZIP and compatibility metadata successfully. Source changes are limited to this module directory. The repository's existing /Custom ignore rule is preserved; no files were staged and no commit or deployment was performed.

## AGENTS.md follow-up

Added module-owned Help registration, embedded overview/administration guides and three 32px blue SVG proposals. Rendered the proposal preview at 32px and 96px in a headless browser. During final verification the workspace assets were replaced with one FlagIcon.svg matching the factory proposal. Preserved that selected asset, exposed it through the module Icon property using the other modules' lazy embedded-resource pattern, and did not recreate removed proposals. The selected-icon regression test failed before Icon registration and then passed.

Applied scoped C# conventions: split Models.cs into matching one-type-per-file sources, documented public/private members, enabled compiler XML documentation, renamed explicit private fields to underscore camelCase, added required copyright headers to changed sources, and moved UI/validation text into Properties/Resources.resx. Standard MSBuild resource generation writes the designer to obj; generated code was not edited. Preserved public model names, persisted JSON fields, route prefixes and default/cache behavior.

Verification: three new Help/assets tests failed before implementation. Final full Release suite passed 38/38 with warnings treated as errors. Module Release rebuild and Modules.slnx build completed with zero warnings/errors. Release ZIP verification confirmed compatibility metadata, XML API documentation and assets/FlagIcon.svg; no host-provided or test DLLs are bundled. Review found no important code issues. The existing root commercial-license notice is LICENSES/LicenseRef-Gurux-Commercial.txt; it and other projects' source remain untouched.

## First-install startup fix

Root cause: GXModuleService activates the module before its beforePublish callback inserts a new GXModule database row. FlagCatalog.LoadAsync previously called ReadStateAsync during StartAsync; the host therefore threw `Module settings record is missing.` and rejected the installation.

Fix: load $state from the host's activation settings.Value snapshot once instead of reopening persistent state. A fresh install uses an empty catalog; later activations restore saved manufacturer records and administrator defaults from the supplied snapshot. Persistent mutations still use the host's atomic UpdateStateAsync and publish only after commit. Invalid snapshot JSON still rejects startup without publishing an empty cache. Host source and other projects remain unchanged.

Regression proof: all three new lifecycle tests failed with the reported missing-record exception before the fix, then passed. The complete suite passes 41/41 in Release with warnings treated as errors. Test persistence now exposes the host-like $state snapshot; its helpers were split into matching files and documented. Independent review confirmed the lifecycle ordering and the snapshot contract. Modules.slnx builds with zero warnings/errors. Published and inspected distinct package version 0.0.2-local; no claim of installation on a running AMI server was made.
