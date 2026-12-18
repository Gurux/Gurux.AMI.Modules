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

/// <summary>Durable catalog JSON stored through the host's Module Properties state API.</summary>
public sealed class FlagState
{

    /// <summary>Known FLAG IDs and their retained manufacturer alternatives and administrator overrides.</summary>
    public Dictionary<string, FlagGroupState> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>UTC time of the latest completed refresh attempt, or null before the first attempt.</summary>
    public DateTimeOffset? LastAttempt { get; set; }

    /// <summary>UTC time of the latest successfully committed source refresh.</summary>
    public DateTimeOffset? LastSuccess { get; set; }

    /// <summary>Short failure description for the latest refresh, cleared after success.</summary>
    public string? LastError { get; set; }
}
