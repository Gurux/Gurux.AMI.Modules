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

/// <summary>Defines importer request bounds enforced before repository access.</summary>
public static class DeviceImportLimits
{

    /// <summary>The largest encoded JSON request body, including trailing whitespace, in bytes.</summary>
    public const int MaxRequestBytes = 16 * 1024 * 1024;

    /// <summary>The maximum number of devices accepted by a single preview or import request.</summary>
    public const int MaxDevices = 1000;

    /// <summary>The maximum number of existing groups associated with one import batch.</summary>
    public const int MaxGroups = 100;

    /// <summary>The maximum device name length supported by the host device DTO.</summary>
    public const int MaxNameCharacters = 64;

    /// <summary>The maximum media type length supported by the host device DTO.</summary>
    public const int MaxMediaTypeCharacters = 64;

    /// <summary>The maximum character count of serialized DLMS settings for one device.</summary>
    public const int MaxSettingsCharacters = 65536;

    /// <summary>The maximum character count of serialized media settings for one device.</summary>
    public const int MaxMediaSettingsCharacters = 16384;
}
