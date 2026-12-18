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


namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Private durable submission including sanitized source, review and publication outcome.</summary>
public sealed record ProfileSubmission
{
    /// <summary>Stable identity used by receipts, reviewers and deterministic publication branches.</summary>
    public Guid Id { get; init; }

    /// <summary>UTC time when the validated profile was accepted.</summary>
    public DateTimeOffset SubmittedAt { get; init; }

    /// <summary>Sanitized source and public profile metadata.</summary>
    [System.Text.Json.Serialization.JsonRequired]
    public ValidatedProfile Profile { get; init; } = null!;

    /// <summary>Current review and publication stage.</summary>
    public ProfileSubmissionState State { get; init; }

    /// <summary>Authenticated reviewer identity after a review decision.</summary>
    public string? Reviewer { get; init; }

    /// <summary>UTC time of the committed review decision.</summary>
    public DateTimeOffset? ReviewedAt { get; init; }

    /// <summary>Optional approval note or mandatory rejection reason.</summary>
    public string? ReviewNote { get; init; }

    /// <summary>Recovered or newly created GitHub pull-request URL.</summary>
    public string? PullRequestUrl { get; init; }

    /// <summary>Retryable remote failure retained while the submission remains approved.</summary>
    public string? PublicationError { get; init; }

    /// <summary>SHA-256 receipt credential hash; omitted from public endpoint responses.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TrackingTokenHash { get; init; }
}