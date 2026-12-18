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

namespace Gurux.AMI.ScriptManagement.Server;

/// <summary>Caches the public index so anonymous visitors do not exhaust GitHub's read quota.</summary>
public sealed class ScriptCatalogCache : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1);
    private IReadOnlyList<ScriptManifest>? _items;
    private DateTimeOffset _expires;
    private DateTimeOffset _retryAfter;
    private long _generation;
    private long _itemsGeneration = -1;
    private long _failureGeneration = -1;

    /// <summary>Returns a fresh cached catalog or fetches one, retaining stale data on transient failures.</summary>
    /// <param name="read">Fetches the current published catalog when refresh is needed.</param>
    /// <param name="token">Cancels waiting and the catalog fetch.</param>
    /// <returns>The current catalog or the available stale fallback.</returns>
    public async Task<IReadOnlyList<ScriptManifest>> GetAsync(Func<CancellationToken, Task<IReadOnlyList<ScriptManifest>>> read, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var before = Interlocked.Read(ref _generation);
            if (_items != null && _itemsGeneration == before && _expires > DateTimeOffset.UtcNow) { return _items; }
            if (_failureGeneration == before && _retryAfter > DateTimeOffset.UtcNow)
            {
                return _items ?? throw new InvalidOperationException("The published catalog is temporarily unavailable. Retry in one minute.");
            }
            IReadOnlyList<ScriptManifest> fresh;
            try { fresh = await read(token); }
            catch (Exception error) when ((error is HttpRequestException or InvalidOperationException or OperationCanceledException) && !token.IsCancellationRequested)
            {
                _retryAfter = DateTimeOffset.UtcNow.AddMinutes(1);
                _failureGeneration = before;
                if (_items != null) { return _items; }
                throw;
            }
            if (before == Interlocked.Read(ref _generation))
            {
                _items = fresh;
                _itemsGeneration = before;
                _expires = DateTimeOffset.UtcNow.AddMinutes(5);
            }
            return fresh;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Requires the next read to refresh after a successful publication.</summary>
    public void Invalidate()
    {
        Interlocked.Increment(ref _generation);
    }

    /// <summary>Releases the semaphore used to serialize catalog reads.</summary>
    public void Dispose() { _gate.Dispose(); }
}
