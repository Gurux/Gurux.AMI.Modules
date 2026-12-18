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

using System.Xml.Linq;
using Xunit;

namespace Gurux.DLMS.AMI.DeviceProfiles.Tests;

/// <summary>Preserves XML protocol enum names while rejecting undefined priority and service-class values.</summary>
public sealed class ProfileProtocolEnumTests
{
    /// <summary>Keeps protocol choices in the sanitized file instead of silently reverting to importer defaults.</summary>
    /// <param name="priority">Canonical XML priority name.</param>
    /// <param name="serviceClass">Canonical XML service class name.</param>
    [Theory]
    [InlineData("Normal", "UnConfirmed")]
    [InlineData("Normal", "Confirmed")]
    [InlineData("High", "UnConfirmed")]
    [InlineData("High", "Confirmed")]
    public void SanitizedProfileRetainsProtocolEnums(string priority, string serviceClass)
    {
        var profile = ProfileValidator.Validate(Request(priority, serviceClass), _ => { });
        XNamespace ns = "Gurux1";
        var device = XDocument.Parse(profile.Gxc).Root!.Element(ns + "GXDLMSDevice")!;
        Assert.Equal(priority, device.Element(ns + "Priority")?.Value);
        Assert.Equal(serviceClass, device.Element(ns + "ServiceClass")?.Value);
    }

    /// <summary>Rejects invalid protocol settings before calling the native importer.</summary>
    /// <param name="priority">Invalid priority or a valid priority accompanying an invalid service class.</param>
    /// <param name="serviceClass">Invalid service class or a valid counterpart.</param>
    [Theory]
    [InlineData("Invalid", "Confirmed")]
    [InlineData("High", "Invalid")]
    [InlineData("2", "Confirmed")]
    public void InvalidProtocolEnumsAreRejected(string priority, string serviceClass)
    {
        var importerCalled = false;
        Assert.Throws<ProfileValidationException>(() => ProfileValidator.Validate(Request(priority, serviceClass),
            _ => { importerCalled = true; }));
        Assert.False(importerCalled);
    }

    /// <summary>Builds a minimal metadata-only profile with the specified protocol enum fields.</summary>
    /// <param name="priority">Priority text to validate.</param>
    /// <param name="serviceClass">Service class text to validate.</param>
    /// <returns>A profile request with one supported COSEM object.</returns>
    private static ProfileSubmissionRequest Request(string priority, string serviceClass)
    {
        XNamespace ns = "Gurux1";
        XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        return new()
        {
            Manufacturer = "Maker", Model = "Meter", Interface = "HDLC", Authentication = "None", AcceptPublication = true,
            Gxc = new XElement(ns + "ArrayOfGXDLMSDevice", new XAttribute(XNamespace.Xmlns + "xsi", xsi),
                new XElement(ns + "GXDLMSDevice", new XElement(ns + "Authentication", "None"),
                    new XElement(ns + "Priority", priority), new XElement(ns + "ServiceClass", serviceClass),
                    new XElement(ns + "Objects2", new XElement(ns + "GXDLMSObject", new XAttribute(xsi + "type", "GXDLMSData"),
                        new XElement(ns + "LogicalName", "0.0.96.1.0.255"))))).ToString()
        };
    }
}
