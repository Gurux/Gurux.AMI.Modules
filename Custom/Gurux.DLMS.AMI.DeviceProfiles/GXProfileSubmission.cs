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


using Gurux.DLMS.AMI.Services;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gurux.DLMS.AMI.Shared.DTOs.Module;

namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Source-free metadata contract stored in host-owned module operations.</summary>
public sealed class GXProfileSubmission
{
    /// <summary>Web JSON conventions for private metadata snapshots.</summary>
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>Persistent submission identity used by receipts and immutable sources.</summary>
    public Guid Id { get; set; }

    /// <summary>UTC acceptance time used for stable host operation ordering.</summary>
    public DateTimeOffset SubmittedAt { get; set; }

    /// <summary>Exact UTC acceptance ticks, preserving precision across database providers.</summary>
    public long SubmittedAtTicks { get; set; }

    /// <summary>Public manufacturer name used by metadata search.</summary>
    public string Manufacturer { get; set; } = "";

    /// <summary>Public model name used by metadata search.</summary>
    public string Model { get; set; } = "";

    /// <summary>Serialized public profile metadata with the GXC source omitted.</summary>
    public string MetadataJson { get; set; } = "";

    /// <summary>SHA-256 of the immutable UTF-8 GXC source.</summary>
    public string SourceHash { get; set; } = "";

    /// <summary>Unique hash of destination path and immutable source hash.</summary>
    public string DuplicateKey { get; set; } = "";

    /// <summary>Committed review and publication state.</summary>
    public ProfileSubmissionState State { get; set; }

    /// <summary>Authenticated identity responsible for the review decision.</summary>
    public string? Reviewer { get; set; }

    /// <summary>UTC time of the committed review decision.</summary>
    public DateTimeOffset? ReviewedAt { get; set; }

    /// <summary>Exact UTC review ticks, preserving review history without provider precision loss.</summary>
    public long? ReviewedAtTicks { get; set; }

    /// <summary>Optional approval note or mandatory rejection reason.</summary>
    public string? ReviewNote { get; set; }

    /// <summary>Created or recovered GitHub pull-request URL.</summary>
    public string? PullRequestUrl { get; set; }

    /// <summary>Sanitized retryable publication error.</summary>
    public string? PublicationError { get; set; }

    /// <summary>Private SHA-256 receipt credential hash, never exposed by review endpoints.</summary>
    public string? TrackingTokenHash { get; set; }

    /// <summary>Identity of the only publisher allowed to commit a remote outcome.</summary>
    public Guid? LeaseId { get; set; }

    /// <summary>UTC lease expiry permitting restart recovery.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; set; }

    /// <summary>Builds a metadata row without persisting GXC text inside the database.</summary>
    /// <param name="item">Submission and review information to persist.</param>
    /// <param name="sourceHash">Verified SHA-256 of the source file.</param>
    /// <returns>A metadata-only database row.</returns>
    public static GXProfileSubmission FromSubmission(ProfileSubmission item, string sourceHash) => new()
    {
        Id = item.Id, SubmittedAt = item.SubmittedAt, SubmittedAtTicks = item.SubmittedAt.UtcTicks,
        Manufacturer = item.Profile.Manufacturer, Model = item.Profile.Model,
        MetadataJson = JsonSerializer.Serialize(item.Profile with { Gxc = "" }, _json), SourceHash = sourceHash,
        DuplicateKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Profile.RepositoryPath + "\n" + sourceHash))),
        State = item.State, Reviewer = item.Reviewer, ReviewedAt = item.ReviewedAt, ReviewedAtTicks = item.ReviewedAt?.UtcTicks,
        ReviewNote = item.ReviewNote,
        PullRequestUrl = item.PullRequestUrl, PublicationError = item.PublicationError, TrackingTokenHash = item.TrackingTokenHash
    };

    /// <summary>Builds the existing submission contract without loading its source file.</summary>
    /// <param name="includeReceiptHash">Whether private server callers need the stored receipt hash.</param>
    /// <returns>A metadata-only submission with unchanged public identifiers.</returns>
    public ProfileSubmission ToSubmission(bool includeReceiptHash = true) => new()
    {
        Id = Id, SubmittedAt = SubmittedAtTicks == 0 ? SubmittedAt : new DateTimeOffset(SubmittedAtTicks, TimeSpan.Zero),
        Profile = (JsonSerializer.Deserialize<ValidatedProfile>(MetadataJson, _json)
            ?? throw new InvalidDataException(Properties.Resources.InvalidMetadata)) with { Gxc = "" },
        State = State, Reviewer = Reviewer,
        ReviewedAt = ReviewedAtTicks.HasValue ? new DateTimeOffset(ReviewedAtTicks.Value, TimeSpan.Zero) : ReviewedAt,
        ReviewNote = ReviewNote,
        PullRequestUrl = PullRequestUrl, PublicationError = PublicationError,
        TrackingTokenHash = includeReceiptHash ? TrackingTokenHash : null
    };

    /// <summary>Maps source-free metadata into the host-owned, versioned operation table.</summary>
    /// <returns>The generic submission operation with deterministic identity and searchable metadata.</returns>
    public GXModuleOperation ToOperation() => new()
    {
        Id = GXModuleStorage.GetOperationId(GXDeviceProfilesModule.ModuleIdentifier, "submission", Id.ToString("N")),
        ModuleId = GXDeviceProfilesModule.ModuleIdentifier, Kind = "submission", OperationId = Id.ToString("N"),
        OwnerId = ProfileRepository.InboxOwner, Fingerprint = SourceHash, CorrelationId = DuplicateKey,
        SearchText = Manufacturer + "\n" + Model, State = State.ToString(), Created = SubmittedAt,
        Data = JsonSerializer.Serialize(this, _json)
    };

    /// <summary>Reads the supported generic metadata contract without opening its private source file.</summary>
    /// <param name="operation">Host-owned submission operation.</param>
    /// <returns>The preserved submission metadata.</returns>
    /// <exception cref="InvalidDataException">The operation scope, schema or identity is invalid.</exception>
    public static GXProfileSubmission FromOperation(GXModuleOperation operation)
    {
        if (operation.ModuleId != GXDeviceProfilesModule.ModuleIdentifier || operation.Kind != "submission"
            || operation.OwnerId != ProfileRepository.InboxOwner || operation.SchemaVersion != 1)
        {
            throw new InvalidDataException(Properties.Resources.InvalidMetadata);
        }
        var row = JsonSerializer.Deserialize<GXProfileSubmission>(operation.Data, _json)
            ?? throw new InvalidDataException(Properties.Resources.InvalidMetadata);
        if (row.Id.ToString("N") != operation.OperationId || row.SourceHash != operation.Fingerprint)
        {
            throw new InvalidDataException(Properties.Resources.InvalidMetadata);
        }
        return row;
    }
}
