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

namespace Gurux.AMI.ScriptManagement.Server;

/// <summary>One hashed status credential retained independently of its proposal and other retry credentials.</summary>
public sealed class GXScriptReceipt
{
    /// <summary>Original host operation carrying the expected concurrency token for updates.</summary>
    internal GXModuleOperation? Operation { get; set; }

    /// <summary>SHA-256 credential hash; plaintext tokens never enter database storage.</summary>
    public string Id { get; set; } = "";

    /// <summary>Submission authorized by this credential.</summary>
    public Guid SubmissionId { get; set; }

    /// <summary>Pending or completed outcome visible to the credential holder.</summary>
    public string Status { get; set; } = "Pending";

    /// <summary>Published version, when approval created a release.</summary>
    public string? Version { get; set; }

    /// <summary>Exact UTC completion ticks used for receipt retention.</summary>
    public long? CompletedAtTicks { get; set; }
}