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

namespace Gurux.DLMS.AMI.Flag;

/// <summary>Persisted manufacturer alternatives, local edits, tombstones and default override for one FLAG ID.</summary>
public sealed class FlagGroupState
{

    /// <summary>Latest known details of each retained manufacturer identity.</summary>
    public List<FlagManufacturer> Manufacturers { get; set; } = [];

    /// <summary>Explicit administrator-selected manufacturer ID, or null for automatic selection.</summary>
    public string? DefaultManufacturerId { get; set; }

    /// <summary>Source identities whose locally edited details must not be overwritten by downloads.</summary>
    public HashSet<string> EditedManufacturerIds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Source identities hidden from lookups and administration, including after future downloads.</summary>
    public HashSet<string> RemovedManufacturerIds { get; set; } = new(StringComparer.Ordinal);
}
