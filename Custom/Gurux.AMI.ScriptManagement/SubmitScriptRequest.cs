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


using System.ComponentModel.DataAnnotations;

namespace Gurux.AMI.ScriptManagement;

/// <summary>Untrusted script source, public metadata and optional base version presented for review.</summary>
public sealed class SubmitScriptRequest
{

    /// <summary>Portable public identifier of the new or updated script.</summary>
    [Required]
    public string ScriptId { get; set; } = "";

    /// <summary>Portable .cs or .csx filename used in the published catalog.</summary>
    [Required]
    public string FileName { get; set; } = "";

    /// <summary>Untrusted UTF-8 C# source, limited to 64 KiB before persistence.</summary>
    [Required]
    public string Source { get; set; } = "";

    /// <summary>Complete public explanation of the script's purpose.</summary>
    [Required]
    public string Description { get; set; } = "";

    /// <summary>Public author attribution retained in the catalog.</summary>
    [Required]
    public string Author { get; set; } = "";

    /// <summary>Declared public source license identifier.</summary>
    [Required]
    public string License { get; set; } = "CC0-1.0";

    /// <summary>Supported AMI version range in NuGet syntax.</summary>
    [Required]
    public string AmiVersionRange { get; set; } = "[4.1.0,5.0.0)";

    /// <summary>Published version selected for an update, or null for a new script.</summary>
    public string? BaseVersion { get; set; }

}
