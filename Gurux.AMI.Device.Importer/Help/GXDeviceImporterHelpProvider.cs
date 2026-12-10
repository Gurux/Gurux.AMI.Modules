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

namespace Gurux.AMI.Device.Importer.Help;

/// <summary>Provides embedded user instructions for the importer module and its user-facing import view.</summary>
public sealed class GXDeviceImporterHelpProvider : IGXHelpProvider
{

    /// <summary>Maps exact module-owned topics to embedded English guides.</summary>
    private static readonly IReadOnlyDictionary<string, string> _topics = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["module:Gurux.AMI.Device.Importer"] = "Overview.md",
        ["module:Gurux.AMI.Device.Importer:view"] = "Import.md"
    };

    /// <summary>Loads the requested guide, using embedded English content for all requested cultures and versions.</summary>
    /// <param name="request">The exact module overview or import view topic to load.</param>
    /// <param name="cancellationToken">Cancels documentation loading.</param>
    /// <returns>The embedded Markdown guide, or null when the module does not own the topic.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    /// <exception cref="OperationCanceledException">Documentation loading is cancelled.</exception>
    /// <exception cref="MissingManifestResourceException">A declared guide is absent from the module assembly.</exception>
    public async Task<GXHelpContent?> GetHelpAsync(GXHelpRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_topics.TryGetValue(request.Topic, out var file))
        {
            return null;
        }
        await using var stream = typeof(GXDeviceImporterHelpProvider).Assembly.GetManifestResourceStream(
            "Gurux.AMI.Device.Importer.Help." + file) ?? throw new MissingManifestResourceException();
        using var reader = new StreamReader(stream);
        return new GXHelpContent(HelpKind.Markdown, await reader.ReadToEndAsync(cancellationToken));
    }
}
