// --------------------------------------------------------------------------
// Gurux Ltd
//
// Copyright (c) Gurux Ltd.
//
// This file is part of Gurux Device Framework.
//
// Commit: $Format:%H$
// Date:   $Format:%cI$
//
// This software is available under either of the following licenses:
//
// 1. GNU General Public License, version 2 only (GPL-2.0-only).
//    See the LICENSE file included with this distribution.
//
// 2. A commercial license granted by Gurux Ltd under a separate written
//    agreement. Use under this option requires a valid commercial license
//    and is governed by the terms of that agreement.
//
// If you have not obtained a commercial license from Gurux Ltd,
// use of this software is governed by GPL-2.0-only.
//
// Commercial licensing: https://www.gurux.fi/
//
// SPDX-License-Identifier: GPL-2.0-only OR LicenseRef-Gurux-Commercial
// --------------------------------------------------------------------------


namespace Gurux.AMI.ScriptManagement;

/// <summary>Private pending proposal carrying public metadata and a stable review revision.</summary>
public sealed class ScriptProposal
{

    /// <summary>Opaque receipt secret returned once to its submitter and never serialized or persisted.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string TrackingToken { get; set; } = "";

    /// <summary>Persistent submission identity used by receipts, reviewers and immutable source files.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Unpredictable revision identifying the proposal a reviewer actually inspected.</summary>
    public string Revision { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Canonical public script identifier.</summary>
    public string ScriptId { get; set; } = "";

    /// <summary>Original portable .cs or .csx catalog filename.</summary>
    public string FileName { get; set; } = "";

    /// <summary>UTF-8 source loaded only for a selected submission or approved publication.</summary>
    public string Source { get; set; } = "";

    /// <summary>Public description of the submitted script.</summary>
    public string Description { get; set; } = "";

    /// <summary>Public author attribution.</summary>
    public string Author { get; set; } = "";

    /// <summary>Declared public source license.</summary>
    public string License { get; set; } = "";

    /// <summary>Supported AMI versions in NuGet range syntax.</summary>
    public string AmiVersionRange { get; set; } = "";

    /// <summary>Current published version selected for an update, or null for a new script.</summary>
    public string? BaseVersion { get; set; }

    /// <summary>Exact UTC acceptance time used for stable queue ordering.</summary>
    public DateTimeOffset SubmittedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Authenticated owner identifier, or null for anonymous submissions.</summary>
    public string? SubmittedBy { get; set; }

    /// <summary>Display name captured at acceptance without exposing credentials.</summary>
    public string SubmitterName { get; set; } = Properties.Resources.Anonymous;

    /// <summary>Identity of the only publisher allowed to complete this pending review.</summary>
    public Guid? LeaseId { get; set; }

    /// <summary>UTC expiry permitting recovery after a publishing process stops.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; set; }

    /// <summary>Whether this proposal updates an existing published version.</summary>
    public bool IsUpdate => BaseVersion != null;

    /// <summary>Stable machine-readable New or Update classification.</summary>
    public string Kind => IsUpdate ? "Update" : "New";

    /// <summary>Stable machine-readable status of an active proposal.</summary>
    public string Status => LeaseId != null && LeaseExpiresAt > DateTimeOffset.UtcNow ? "Publishing" : "Pending";
}
