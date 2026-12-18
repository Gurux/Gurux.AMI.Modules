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


using System.Text.Json;
using Gurux.DLMS.AMI.Module;

namespace Gurux.DLMS.AMI.DeviceProfiles.Tests;

/// <summary>Runs production inbox operations through a host contract harness and real private GXC files.</summary>
internal sealed class ProfileTestHost : IAsyncDisposable
{
    /// <summary>Owns every test artifact under an unpredictable temporary directory.</summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "profile-storage-" + Guid.NewGuid().ToString("N"));

    /// <summary>Detects any accidental access to legacy module state.</summary>
    public MemorySettings Settings { get; } = new();

    /// <summary>Host operation storage and serializable transaction contract harness.</summary>
    public MemoryModuleStorage Storage { get; } = new();

    /// <summary>Real immutable source store used by independent request scopes.</summary>
    public ProfileSourceStore Sources => new(Path.Combine(_root, "sources"));

    /// <summary>Creates a repository using only the two host service contracts.</summary>
    public ProfileRepository Repository => new(Storage, Storage);

    /// <summary>Creates a request-scoped inbox over shared host storage and private sources.</summary>
    /// <param name="options">Optional admission limits.</param>
    /// <returns>A new inbox over the shared metadata and source files.</returns>
    public ProfileInbox Inbox(ProfileOptions? options = null) => new(Context(), options ?? new(), Repository, Sources);

    /// <summary>Creates a host-shaped context whose settings must remain untouched by inbox operations.</summary>
    /// <param name="services">Optional request-scoped services.</param>
    /// <returns>The context used for request services and lifetime cancellation.</returns>
    public AmiModuleContext Context(IServiceProvider? services = null) => new()
    {
        ModuleId = GXDeviceProfilesModule.ModuleIdentifier, Settings = Settings, Services = services!, HostServices = services!,
        JsonOptions = new(JsonSerializerDefaults.Web), CancellationToken = default
    };

    /// <summary>Prepares the private source parent directory and host operation storage.</summary>
    /// <returns>Completes when the fixture is ready for requests.</returns>
    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return Storage.InitializeAsync();
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        var temporaryRoot = Path.GetFullPath(Path.GetTempPath());
        var resolved = Path.GetFullPath(_root);
        if (!resolved.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Test artifacts are outside the temporary workspace.");
        }
        if (Directory.Exists(resolved))
        {
            Directory.Delete(resolved, true);
        }
        return ValueTask.CompletedTask;
    }
}
