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

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Serializes module state in memory while modeling the host activation snapshot and commits.</summary>
internal sealed class MemorySettings : IGXAmiModuleSettingsSnapshot
{

    /// <summary>Committed server-managed state JSON, excluding its settings envelope.</summary>
    public string Json { get; private set; } = "{}";

    /// <summary>Number of explicit persistent-state reads performed by the code under test.</summary>
    public int Reads { get; private set; }

    /// <summary>Whether persistence rejects commits to simulate a database outage.</summary>
    public bool FailWrites { get; set; }

    /// <summary>Optional asynchronous boundary used to hold a pending commit in concurrency tests.</summary>
    public Func<Task>? BeforeCommit { get; set; }

    /// <summary>Activation/configuration snapshot including the host-owned $state envelope.</summary>
    public string? Value => "{\"$state\":" + Json + "}";

    /// <inheritdoc/>
    public T Read<T>() where T : new() => new();

    /// <inheritdoc/>
    public Task<T> ReadStateAsync<T>(CancellationToken cancellationToken = default) where T : class, new()
    {
        cancellationToken.ThrowIfCancellationRequested();
        Reads++;
        return Task.FromResult(JsonSerializer.Deserialize<T>(Json)!);
    }

    /// <inheritdoc/>
    public async Task<T> UpdateStateAsync<T>(Action<T> update, CancellationToken cancellationToken = default) where T : class, new()
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = JsonSerializer.Deserialize<T>(Json)!;
        update(state);
        if (BeforeCommit != null)
        {
            await BeforeCommit();
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (FailWrites)
        {
            throw new IOException("Database unavailable.");
        }
        Json = JsonSerializer.Serialize(state);
        return state;
    }
}
