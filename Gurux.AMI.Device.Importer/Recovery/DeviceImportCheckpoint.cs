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

/// <summary>Stores secret-free resume metadata; the host reauthorizes and verifies every batch on resume.</summary>
public sealed class DeviceImportCheckpoint
{

    /// <summary>Gets or sets the checkpoint format version.</summary>
    public int Version { get; set; } = 1;

    /// <summary>Gets or sets the original template, batch size, and existing group selection.</summary>
    public DeviceImportSettings Settings { get; set; } = new();

    /// <summary>Gets or sets whether input rows contain serial numbers.</summary>
    public bool SerialNumber { get; set; }

    /// <summary>Gets or sets whether meters initiate connections.</summary>
    public bool AutoConnect { get; set; }

    /// <summary>Gets or sets whether accessible names may be updated.</summary>
    public bool UpdateExisting { get; set; }

    /// <summary>Gets or sets original fingerprints, tokens, and proposed actions without device settings.</summary>
    public DeviceImportCheckpointBatch[] Batches { get; set; } = [];
}
