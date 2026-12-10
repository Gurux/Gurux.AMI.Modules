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

/// <summary>Describes the proposed action for one device at preview time.</summary>
public sealed class DeviceImportPreviewRow
{

    /// <summary>Gets or sets the imported device name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Gets or sets the resolved or supplied device ID, or <see cref="Guid.Empty"/> for a new device.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets whether the device has a nonempty ID and is proposed for update.</summary>
    /// <remarks>This indicator is a preview result, not a guarantee that the subsequent update will succeed.</remarks>
    public bool Update { get; set; }
}
