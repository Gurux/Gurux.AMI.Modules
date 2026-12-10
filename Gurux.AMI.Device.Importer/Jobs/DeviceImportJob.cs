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

namespace Gurux.AMI.Device.Importer;

/// <summary>Provides secret-free persisted progress and device outcomes for one import.</summary>
public sealed class DeviceImportJob
{

    /// <summary>Gets or sets the stable job identifier.</summary>
    public Guid JobId { get; set; }

    /// <summary>Gets or sets Queued, Running, Completed, Failed or Cancelled.</summary>
    public string State { get; set; } = "Queued";

    /// <summary>Gets or sets the number of devices accepted by the server.</summary>
    public int Total { get; set; }

    /// <summary>Gets or sets the number of devices committed with durable batch receipts.</summary>
    public int Confirmed { get; set; }

    /// <summary>Gets or sets when the server accepted the import.</summary>
    public DateTimeOffset Created { get; set; }

    /// <summary>Gets or sets when persisted progress last changed.</summary>
    public DateTimeOffset Updated { get; set; }

    /// <summary>Gets or sets a localized-resource key describing a terminal failure, without exception details.</summary>
    public string? ErrorKey { get; set; }

    /// <summary>Gets or sets secret-free outcomes; list responses omit these rows.</summary>
    public DeviceImportReportRow[] Rows { get; set; } = [];
}
