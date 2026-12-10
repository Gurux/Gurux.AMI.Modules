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

using Gurux.DLMS.AMI.Shared.DTOs.Device;

namespace Gurux.AMI.Device.Importer;

/// <summary>Validates DLMS settings shared by text parsing and HTTP batch validation.</summary>
public static class DeviceImportValidation
{

    /// <summary>Checks the security suite, required server title and lengths of supplied optional security fields.</summary>
    /// <param name="settings">The parsed device settings.</param>
    /// <exception cref="ArgumentException">The security suite, physical address, title, or key length is invalid.</exception>
    public static void ValidateSettings(GXDLMSSettings settings)
    {
        if (settings.SecuritySuite is < 0 or > 2 || settings.PhysicalAddress < 0)
        {
            throw new ArgumentException(Properties.Resources.InvalidSecuritySuiteOrPhysicalAddress);
        }
        if (settings.Security == 0)
        {
            return;
        }
        int keySize = settings.SecuritySuite == 2 ? 32 : 16;
        ValidateOptionalLength(settings.ClientSystemTitle, 8, Properties.Resources.ClientSystemTitleMustContainBytes);
        if (settings.PreEstablished)
        {
            RequireLength(settings.DeviceSystemTitle, 8, Properties.Resources.ServerSystemTitleMustContainBytes);
        }
        ValidateOptionalLength(settings.AuthenticationKey, keySize, Properties.Resources.AuthenticationKeyMustContainBytes);
        ValidateOptionalLength(settings.BlockCipherKey, keySize, Properties.Resources.BlockCipherKeyMustContainBytes);
        if (settings.DedicatedKey != null)
        {
            RequireLength(settings.DedicatedKey, keySize, Properties.Resources.DedicatedKeyMustContainBytes);
        }
    }

    /// <summary>Validates an optional security value when it contains bytes.</summary>
    /// <param name="value">Optional template value or CSV override.</param>
    /// <param name="size">Required byte count for a nonempty value.</param>
    /// <param name="message">Localized error sentence with a byte-count placeholder.</param>
    /// <exception cref="ArgumentException">A nonempty value has an unexpected length.</exception>
    private static void ValidateOptionalLength(byte[]? value, int size, string message)
    {
        if (value is { Length: > 0 })
        {
            RequireLength(value, size, message);
        }
    }

    /// <summary>Rejects a missing byte array or an unexpected security field length.</summary>
    /// <param name="value">The security field bytes to validate.</param>
    /// <param name="size">The exact required byte count.</param>
    /// <param name="message">The complete localized error sentence with a byte-count placeholder.</param>
    /// <exception cref="ArgumentException">The field is missing or has an unexpected length.</exception>
    private static void RequireLength(byte[]? value, int size, string message)
    {
        if (value?.Length != size)
        {
            throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, message, size));
        }
    }
}
