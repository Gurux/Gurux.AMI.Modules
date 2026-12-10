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

/// <summary>Describes one previewed device and its last confirmed or uncertain import outcome.</summary>
public sealed class DeviceImportReportRow
{

    /// <summary>Gets or sets the imported device name without configuration details.</summary>
    public string Name { get; set; } = "";

    /// <summary>Gets or sets the previewed identifier, replaced by the saved identifier after confirmation.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets whether preview proposed updating an existing device.</summary>
    public bool Update { get; set; }

    /// <summary>Gets or sets whether this row is pending, confirmed, or has an uncertain outcome.</summary>
    public DeviceImportReportStatus Status { get; set; }
}
