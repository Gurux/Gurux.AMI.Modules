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

/// <summary>Simulates atomic host module-state persistence shared across independent request scopes.</summary>
internal sealed class MemorySettings : IGXAmiModuleSettingsSnapshot
{
    /// <summary>Serializes all reads and writes to the simulated database.</summary>
    private readonly object _sync = new();

    /// <summary>Serialized committed module state.</summary>
    private string _json = "{}";

    /// <summary>Whether simulated persistence rejects commits.</summary>
    public bool FailWrites { get; set; }

    /// <summary>Number of state operations performed, including failed writes.</summary>
    public int Operations { get; private set; }

    /// <inheritdoc/>
    public string? Value => "{\"$state\":" + _json + "}";

    /// <inheritdoc/>
    public T Read<T>() where T : new() => new();

    /// <inheritdoc/>
    public Task<T> ReadStateAsync<T>(CancellationToken cancellationToken = default) where T : class, new()
    {
        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Operations++;
            return Task.FromResult(JsonSerializer.Deserialize<T>(_json)!);
        }
    }

    /// <inheritdoc/>
    public Task<T> UpdateStateAsync<T>(Action<T> update, CancellationToken cancellationToken = default) where T : class, new()
    {
        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Operations++;
            var state = JsonSerializer.Deserialize<T>(_json)!;
            update(state);
            cancellationToken.ThrowIfCancellationRequested();
            if (FailWrites)
            {
                throw new IOException("Simulated database write failure.");
            }
            _json = JsonSerializer.Serialize(state);
            return Task.FromResult(state);
        }
    }
}
