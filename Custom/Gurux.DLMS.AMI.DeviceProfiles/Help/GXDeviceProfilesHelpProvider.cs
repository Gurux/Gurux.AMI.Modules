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

using System.Resources;
using Gurux.UI.Components;
using Gurux.UI.Components.Enums;
using Gurux.UI.Components.Help;

namespace Gurux.DLMS.AMI.DeviceProfiles.Help;

/// <summary>Serves embedded English guides for the device profile queue and its administrator page.</summary>
public sealed class GXDeviceProfilesHelpProvider : IGXHelpProvider
{

    /// <summary>Maps exact module-owned topics to their embedded Markdown files.</summary>
    private static readonly IReadOnlyDictionary<string, string> _topics = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["module:Gurux.DLMS.AMI.DeviceProfiles"] = "Overview.md",
        ["module:Gurux.DLMS.AMI.DeviceProfiles:view"] = "Administration.md",
        ["module:Gurux.DLMS.AMI.DeviceProfiles:page:device-profiles"] = "Administration.md"
    };

    /// <summary>Loads module documentation with an English fallback for all cultures and versions.</summary>
    /// <param name="request">Exact overview or administrator-page topic to resolve.</param>
    /// <param name="cancellationToken">Cancels reading the embedded guide.</param>
    /// <returns>Markdown for an owned topic, or null for a topic owned by another component.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    /// <exception cref="OperationCanceledException">Documentation loading is cancelled.</exception>
    /// <exception cref="MissingManifestResourceException">An owned guide was not embedded in the assembly.</exception>
    public async Task<GXHelpContent?> GetHelpAsync(GXHelpRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_topics.TryGetValue(request.Topic, out var file))
        {
            return null;
        }
        await using var stream = typeof(GXDeviceProfilesHelpProvider).Assembly.GetManifestResourceStream(
            "Gurux.DLMS.AMI.DeviceProfiles.Help." + file) ?? throw new MissingManifestResourceException();
        using var reader = new StreamReader(stream);
        return new GXHelpContent(HelpKind.Markdown, await reader.ReadToEndAsync(cancellationToken));
    }
}
