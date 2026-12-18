# FLAG administration implementation plan

Approved design: replace the HTML table with GXTable, column filters, Edit/Remove context menu items and GXDialog editing/deletion confirmation. Preserve local edits and tombstones across downloads and restarts. Keep manufacturer identities stable after name edits. Removing the default returns selection to the best remaining record.

1. Add real catalog tests for edits, removals, refresh, restart, failed commits and default fallback. Implement persisted per-group edited/removed identity sets and atomic catalog mutations.
2. Add protected PUT/DELETE manufacturer endpoints with bounded JSON input, validation and committed catalog responses. Verify HTTP behavior and policies.
3. Replace the table with GXTable and FilterContent. Preserve default controls and manual refresh; implement separate draft editing and removal confirmation in GXDialog. Add real component tests, localize strings and update Help. Run the full tests, rebuild the solution and check CRLF/headers.

Review focus: stable identity after rename, removed last manufacturer, failed saves do not publish, stale dialog selection, combined filters and paging.

Execution ruling: work directly in the requested Custom project because it is ignored by git and contains the existing implementation; a git worktree would omit it. Preserve all unrelated working tree changes and do not stage or commit ignored custom files. Back up the current source for review.

Progress: baseline 43 tests passed before this change. Implementation authorized by the user's “toteuta”.
Completed: all three implementation steps. Added persisted edited/removed identity sets, protected mutation endpoints, GXTable filtering/paging/sorting, and GXDialog edit/removal workflows. Updated localizable strings and administration Help/README.

Independent review: one Important finding, stale group metadata while removing a singleton group. Fixed by capturing metadata with each provider row generation. Regression RemovingSingletonGroupPreservesOtherRows failed before the fix and passed afterward. No remaining actionable review findings.

Verification: dotnet build Gurux.DLMS.AMI.Flag.slnx --no-restore -t:Rebuild succeeded with 0 warnings and 0 errors. Full project tests passed: 58/58. Changed source headers, Git archive placeholders, CRLF and unique resource keys verified. No changes were staged or committed; the requested Custom project remains gitignored.