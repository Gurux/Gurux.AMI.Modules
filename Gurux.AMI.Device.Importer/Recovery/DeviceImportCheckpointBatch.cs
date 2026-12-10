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

/// <summary>Describes a resumable preview batch without retaining device input or security keys.</summary>
public sealed class DeviceImportCheckpointBatch
{

    /// <summary>Gets or sets the hash of the original device input and update mode.</summary>
    public string Fingerprint { get; set; } = "";

    /// <summary>Gets or sets the user-bound token verified by the server.</summary>
    public string PreviewToken { get; set; } = "";

    /// <summary>Gets or sets proposed actions for display; these never authorize or confirm a write.</summary>
    public DeviceImportPreviewRow[] Rows { get; set; } = [];
}
