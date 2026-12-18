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

/// <summary>Server-owned limits, optional persistent source directory and GitHub publication settings.</summary>
public sealed class ProfileOptions
{
    /// <summary>Maximum retained submissions, from 1 to 1000000; defaults to 100000.</summary>
    public int MaxSubmissions { get; set; } = 100000;

    /// <summary>Optional absolute private source directory; defaults to the host's App_Data module directory.</summary>
    public string? SourceDirectory { get; set; }

    /// <summary>GitHub organization or account receiving reviewed profiles.</summary>
    public string Owner { get; set; } = "Gurux";

    /// <summary>Repository receiving deterministic profile pull requests.</summary>
    public string Repository { get; set; } = "Gurux.DLMS.DeviceProfiles";

    /// <summary>Target branch used for duplicate checks and pull requests.</summary>
    public string BaseBranch { get; set; } = "main";

    /// <summary>Server-secret access token; never returned to browsers or stored in submission state.</summary>
    public string GitHubToken { get; set; } = "";
}
