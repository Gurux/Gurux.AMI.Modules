# Grouped FLAG directory implementation plan

Goal: Implement the user's accepted collapsible FLAG ID grouping proposal.
Architecture: Keep GXTable, using FlagGroup as the outer paging unit and nested manufacturer tables for expanded groups. All groups, including singletons, start collapsed to keep large directories compact. The group summary always shows the effective default, selection origin and total manufacturer count. Existing API, edits, tombstones and persisted defaults remain unchanged.

- [x] Add failing component coverage for collapsed groups, expansion, duplicate-only filtering, automatic expansion on column matches, whole-group pagination and sorting.
- [x] Change FlagAdministration provider to filter and page whole groups. Keep all alternatives in matching groups so the effective default and alternatives stay visible. Match all manufacturer filters against the same manufacturer. Track expansion by FLAG ID; filter changes open matching groups while allowing manual collapse afterward.
- [x] Render summary and nested GXTable manufacturer actions. Keep singletons expandable and editable and preserve expansion across successful saves. Add localized labels and update Help/README.
- [x] Update existing component tests for the accepted grouped UX. Verify edit/remove, default saves/failures, refresh, large group paging and filtering.
- [x] Run module tests and rebuild Modules.slnx; inspect warnings and CRLF. Review final changes.

Decisions: The duplicate-only checkbox restricts matching groups but does not force expansion. Matching text filters open all matching groups and retain their complete alternatives. Clearing filters restores manually opened groups. A manual collapse during a text filter lasts until the next filter change. Group sorting uses effective default fields; each nested manufacturer table can sort its alternatives. No server/API data changes or deployment.

Review: Fixed sorting from page 2 by resetting the parent page through SortChanged, with a failing/passing component regression. Enabled nested Default and Address sorting with Name attributes. Tests cover a 60-alternative group without internal pagination, same-record combined filters, 60-group paging, selection save/failure, edit/cancel/remove, singleton removal and expansion. Module tests: 61 passed. No deployment performed.
