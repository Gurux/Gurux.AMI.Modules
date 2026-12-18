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

/// <summary>Reads public script metadata and publishes explicitly approved source through GitHub.</summary>
public interface IScriptCatalogPublisher
{
    /// <summary>Retrieves published catalog metadata without downloading script source files.</summary>
    /// <param name="options">Repository access settings for the request.</param>
    /// <param name="token">Cancels remote catalog retrieval.</param>
    /// <returns>Available script versions and their public metadata.</returns>
    Task<IReadOnlyList<ScriptManifest>> GetCatalogAsync(ScriptManagementOptions options, CancellationToken token);

    /// <summary>Publishes an approved proposal or recovers its existing identical publication.</summary>
    /// <param name="proposal">Reviewed proposal with its verified source loaded.</param>
    /// <param name="options">Server-only decrypted GitHub credentials.</param>
    /// <param name="token">Cancels remote publication.</param>
    /// <returns>The created or recovered catalog publication.</returns>
    Task<PublicationResult> PublishAsync(ScriptProposal proposal, ScriptManagementOptions options, CancellationToken token);
}
