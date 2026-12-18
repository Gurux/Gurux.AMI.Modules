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

/// <summary>One source or locally edited manufacturer assignment from the public DLMS directory.</summary>
public sealed record FlagManufacturer
{

    /// <summary>Stable hash of the original source FLAG ID and company name, preserved during local edits.</summary>
    public string Id { get; init; } = "";

    /// <summary>Three-letter uppercase manufacturer FLAG ID.</summary>
    public string FlagId { get; init; } = "";

    /// <summary>Company name supplied by the directory or edited by an administrator.</summary>
    public string Name { get; init; } = "";

    /// <summary>First postal address line, or an empty string when unavailable.</summary>
    public string Address1 { get; init; } = "";

    /// <summary>Second postal address line, or an empty string when unavailable.</summary>
    public string Address2 { get; init; } = "";

    /// <summary>Postal or ZIP code supplied by the directory.</summary>
    public string PostalCode { get; init; } = "";

    /// <summary>City in the manufacturer's postal address.</summary>
    public string City { get; init; } = "";

    /// <summary>State, province or other subdivision of the country.</summary>
    public string CountryRegion { get; init; } = "";

    /// <summary>Country name supplied by the directory.</summary>
    public string Country { get; init; } = "";

    /// <summary>World region supplied by the directory.</summary>
    public string Region { get; init; } = "";

    /// <summary>Manufacturer website URL, or an empty string when unavailable.</summary>
    public string Url { get; init; } = "";

    /// <summary>Source assignment status, such as active.</summary>
    public string Status { get; init; } = "";

    /// <summary>Number of populated optional information fields used for automatic default selection.</summary>
    internal int Completeness => new[] { Address1, Address2, PostalCode, City, CountryRegion, Country, Region, Url }
        .Count(value => !string.IsNullOrWhiteSpace(value));
}
