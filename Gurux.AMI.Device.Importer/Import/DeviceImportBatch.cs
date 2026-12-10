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

using Gurux.DLMS.AMI.Shared.DTOs.Device;

namespace Gurux.AMI.Device.Importer;

/// <summary>Describes one preview or import request containing up to 1000 devices.</summary>
public sealed class DeviceImportBatch
{

    /// <summary>Gets or sets the user-bound preview token required by the HTTP import endpoint.</summary>
    public string? PreviewToken { get; set; }

    /// <summary>Gets or sets the devices to validate, preview, or save, in request order.</summary>
    /// <remarks>The array must contain 1 to 1000 non-null devices with distinct names, nonempty template IDs, and valid settings JSON.</remarks>
    public GXDevice[] Devices { get; set; } = [];

    /// <summary>Gets or sets existing groups to associate with imported devices, or <see langword="null"/> to omit batch group associations.</summary>
    /// <remarks>Each supplied group must have a nonempty ID. The host repository enforces resource access.</remarks>
    public GXDeviceGroup[]? Groups { get; set; }

    /// <summary>Gets or sets whether accessible devices are matched by name and updated instead of creating new records.</summary>
    /// <remarks>Requires both <c>device.edit</c> and <c>device.view</c>. Multiple accessible matches reject the batch.</remarks>
    public bool UpdateExistingDevices { get; set; }
}
