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


namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Untrusted profile metadata, GXC source and publication consent received from a submitter.</summary>
public sealed class ProfileSubmissionRequest
{
    /// <summary>Public manufacturer name used in the destination repository path.</summary>
    public string Manufacturer { get; set; } = "";

    /// <summary>Public model name used in the destination repository path.</summary>
    public string Model { get; set; } = "";

    /// <summary>Optional firmware variant distinguishing reusable profile versions.</summary>
    public string Firmware { get; set; } = "";

    /// <summary>Exact Gurux interface enum name matching the submitted GXC.</summary>
    public string Interface { get; set; } = "";

    /// <summary>Exact Gurux authentication enum name matching the submitted GXC.</summary>
    public string Authentication { get; set; } = "";

    /// <summary>Public explanation included with the reviewed profile.</summary>
    public string Description { get; set; } = "";

    /// <summary>Untrusted XML source to sanitize and validate before persistence.</summary>
    public string Gxc { get; set; } = "";

    /// <summary>Whether the submitter consents to public CC0 distribution.</summary>
    public bool AcceptPublication { get; set; }
}