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


namespace Gurux.AMI.ScriptManagement;

/// <summary>Public metadata describing one published script catalog version.</summary>
public sealed class ScriptManifest
{

    /// <summary>Catalog record format version.</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Portable script identifier.</summary>
    public string Id { get; set; } = "";

    /// <summary>Published script version in NuGet syntax.</summary>
    public string Version { get; set; } = "";

    /// <summary>Portable .cs or .csx source filename.</summary>
    public string FileName { get; set; } = "";

    /// <summary>Public explanation of script behavior.</summary>
    public string Description { get; set; } = "";

    /// <summary>Public author attribution.</summary>
    public string Author { get; set; } = "";

    /// <summary>Public source license identifier.</summary>
    public string License { get; set; } = "";

    /// <summary>Supported AMI version range.</summary>
    public string AmiVersionRange { get; set; } = "";

    /// <summary>SHA-256 of the published UTF-8 source bytes.</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>Published source size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>Optional repository-relative path to the catalog entry.</summary>
    public string? Path { get; set; }

}
