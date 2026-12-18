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

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gurux.DLMS.AMI.Services;

namespace Gurux.AMI.ScriptManagement.Server;

/// <summary>Indexed submission metadata with immutable source stored outside the database.</summary>
public sealed class GXScriptSubmission
{
    /// <summary>Original host operation carrying the expected concurrency token for updates.</summary>
    internal GXModuleOperation? Operation { get; set; }

    /// <summary>JSON conventions shared by metadata snapshots and their readers.</summary>
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>Stable identity retained across completed reviews.</summary>
    public Guid Id { get; set; }

    /// <summary>Opaque revision used to reject stale review requests.</summary>
    public string Revision { get; set; } = "";

    /// <summary>Descriptive metadata with source and receipt credentials omitted.</summary>
    public string MetadataJson { get; set; } = "";

    /// <summary>SHA-256 of the immutable UTF-8 source.</summary>
    public string SourceHash { get; set; } = "";

    /// <summary>Unique active fingerprint, replaced by an identity fingerprint after completion.</summary>
    public string DuplicateKey { get; set; } = "";

    /// <summary>Durable Pending, Approved or Rejected decision.</summary>
    public string Status { get; set; } = "Pending";

    /// <summary>Authenticated owner; null identifies an anonymous submission.</summary>
    public string? SubmittedBy { get; set; }

    /// <summary>Catalog identity used by database substring search.</summary>
    public string ScriptId { get; set; } = "";

    /// <summary>Portable source name used by database substring search.</summary>
    public string FileName { get; set; } = "";

    /// <summary>Description used by database substring search.</summary>
    public string Description { get; set; } = "";

    /// <summary>Exact UTC acceptance ticks used for stable paging.</summary>
    public long SubmittedAtTicks { get; set; }

    /// <summary>Identity of the publisher currently holding the claim.</summary>
    public Guid? LeaseId { get; set; }

    /// <summary>Exact UTC expiry ticks of the publication claim.</summary>
    public long? LeaseExpiresAtTicks { get; set; }

    /// <summary>Published version recorded by the final review.</summary>
    public string? Version { get; set; }

    /// <summary>Exact UTC completion ticks, absent while pending.</summary>
    public long? CompletedAtTicks { get; set; }

    /// <summary>Builds metadata and an unambiguous owner-and-content duplicate fingerprint.</summary>
    /// <param name="proposal">Validated proposal including its original source.</param>
    /// <param name="sourceHash">Verified immutable source hash.</param>
    /// <returns>A pending row preserving revision and any publication lease.</returns>
    public static GXScriptSubmission FromProposal(ScriptProposal proposal, string sourceHash)
    {
        var metadata = JsonSerializer.SerializeToNode(proposal, _json)!.AsObject();
        metadata.Remove("source");
        metadata.Remove("trackingToken");
        return new()
        {
            Id = proposal.Id, Revision = proposal.Revision, MetadataJson = metadata.ToJsonString(_json),
            SourceHash = sourceHash, SubmittedBy = proposal.SubmittedBy, ScriptId = proposal.ScriptId,
            FileName = proposal.FileName, Description = proposal.Description, SubmittedAtTicks = proposal.SubmittedAt.UtcTicks,
            LeaseId = proposal.LeaseId, LeaseExpiresAtTicks = proposal.LeaseExpiresAt?.UtcTicks,
            DuplicateKey = Hash(JsonSerializer.Serialize(new object?[] { "active", proposal.SubmittedBy,
                proposal.ScriptId, proposal.BaseVersion, sourceHash, proposal.FileName, proposal.Description,
                proposal.Author, proposal.License, proposal.AmiVersionRange }, _json))
        };
    }

    /// <summary>Restores descriptive metadata without reading source or returning tracking credentials.</summary>
    /// <returns>A source-free proposal with exact persisted revision, time and lease.</returns>
    public ScriptProposal ToProposal()
    {
        var proposal = JsonSerializer.Deserialize<ScriptProposal>(MetadataJson, _json)
            ?? throw new InvalidDataException(ScriptRepository.Message("InvalidMetadata"));
        proposal.Id = Id;
        proposal.Revision = Revision;
        proposal.Source = "";
        proposal.TrackingToken = "";
        proposal.SubmittedBy = SubmittedBy;
        proposal.SubmittedAt = new(SubmittedAtTicks, TimeSpan.Zero);
        proposal.LeaseId = LeaseId;
        proposal.LeaseExpiresAt = LeaseExpiresAtTicks.HasValue ? new DateTimeOffset(LeaseExpiresAtTicks.Value, TimeSpan.Zero) : null;
        return proposal;
    }

    /// <summary>Hashes a canonical fingerprint as uppercase SHA-256 hexadecimal.</summary>
    /// <param name="value">Canonical input to hash.</param>
    /// <returns>A concrete 64-character fingerprint suitable for unique indexes.</returns>
    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
