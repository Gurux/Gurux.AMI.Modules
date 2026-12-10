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

namespace Gurux.AMI.Device.Importer
{

    /// <summary>
    /// Stores the user's device template, batch size, and new or existing batch group preferences.
    /// </summary>
    public class DeviceImportSettings
    {

        /// <summary>
        /// Gets or sets the selected device template ID, or <see langword="null"/> when no template is selected.
        /// </summary>
        public Guid? DefaultDeviceTemplate { get; set; }

        /// <summary>
        /// Gets or sets the maximum number of devices sent in each import request. Defaults to 100.
        /// </summary>
        /// <remarks>The import workflow accepts values from 1 through 1000.</remarks>
        public int BatchSize { get; set; } = 100;

        /// <summary>
        /// Gets or sets the name of a new group to create when the import is confirmed.
        /// </summary>
        /// <remarks>A null, empty, or whitespace-only value skips group creation. Cannot be combined with an existing group selection.</remarks>
        public string? BatchName { get; set; }

        /// <summary>Gets or sets an accessible existing batch group ID instead of creating a new group.</summary>
        public Guid? ExistingDeviceGroup { get; set; }
    }
}
