# Reviewing device profiles

Open Device profiles at `/addin/Gurux.DLMS.AMI.DeviceProfiles` as an authorized module administrator. GXTable requests only the current metadata page. Use its paging controls and manufacturer/model search to inspect large catalogs. Select one submission to load and inspect only its sanitized public GXC file. Approve it or reject it with a reason. Approval alone does not publish: select Create GitHub pull request explicitly afterward.

A successful publication creates or recovers a deterministic GitHub pull request and never merges it. Remote failures retain approval and permit retry. Publication claims are stored in the host-owned operation record, expire after five minutes and prevent simultaneous publishers. A remote attempt has a two-minute operation deadline.

Anonymous receipt status exposes only the submission identity and Pending, Approved after PR creation, or Rejected. Full source and reviewer details require module permissions. Receipt-token hashes are never returned by review endpoints.

Reviewed submissions still count against queue limits. The module does not automatically discard source or review history.

The module counts and filters metadata by scanning host storage in pages of at most 200 operations inside one consistent transaction. Review page requests return only the selected page, but the scan cost grows with retained submissions. Source files are loaded only for the selected submission.
