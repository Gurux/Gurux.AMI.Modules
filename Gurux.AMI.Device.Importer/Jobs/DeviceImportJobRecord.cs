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

namespace Gurux.AMI.Device.Importer.Jobs;

/// <summary>Stores queue ownership and fencing metadata without credentials or device settings.</summary>
internal sealed class DeviceImportJobRecord
{

    /// <summary>Gets or sets the public progress snapshot.</summary>
    public DeviceImportJob Status { get; set; } = new();

    /// <summary>Gets or sets the account whose current grants authorize execution.</summary>
    public string Owner { get; set; } = "";

    /// <summary>Gets or sets the count of accepted ordered batches.</summary>
    public int BatchCount { get; set; }

    /// <summary>Gets or sets the first batch without a committed outcome.</summary>
    public int NextBatch { get; set; }

    /// <summary>Gets or sets the number of encrypted input chunks.</summary>
    public int Parts { get; set; }

    /// <summary>Gets or sets the worker fencing token, or null when unclaimed.</summary>
    public string? Lease { get; set; }

    /// <summary>Gets or sets when an abandoned worker claim may be recovered.</summary>
    public DateTimeOffset LeaseUntil { get; set; }

    /// <summary>Gets or sets the execution deadline established at acceptance.</summary>
    public DateTimeOffset Deadline { get; set; }
}
