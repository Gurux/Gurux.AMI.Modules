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


using System.Data.Common;
using System.Text.Json;
using Gurux.DLMS.AMI.Services;
using Gurux.DLMS.AMI.Shared.DTOs.Module;
using Microsoft.Data.Sqlite;

namespace Gurux.DLMS.AMI.DeviceProfiles.Tests;

/// <summary>Models host serializable transactions, owner-scoped paging and optimistic operation writes.</summary>
internal sealed class MemoryModuleStorage : IGXAmiModuleStorage, IGXAmiAtomicOperation
{
    /// <summary>Serializes independent atomic operations and reads.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Identifies reads and writes enlisted in the current asynchronous transaction.</summary>
    private readonly AsyncLocal<bool> _active = new();

    /// <summary>Committed or provisionally enlisted metadata, always copied across the storage boundary.</summary>
    private Dictionary<string, GXModuleOperation> _operations = [];

    /// <summary>Whether to simulate a provider failure during a provisional save.</summary>
    public bool FailSaves { get; set; }

    /// <summary>Optional cancellation triggered after a provisional write to verify rollback.</summary>
    public CancellationTokenSource? CancelAfterSave { get; set; }

    /// <summary>Requested page bounds, allowing tests to reject unbounded enumeration.</summary>
    public List<(int Offset, int Limit)> Pages { get; } = [];

    /// <summary>All owner scopes used by the repository, including reads and writes.</summary>
    public List<string> Owners { get; } = [];

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_active.Value)
        {
            throw new InvalidOperationException("Schema initialization must precede the host transaction.");
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task<TResult> RunAsync<TResult>(Func<IServiceProvider, CancellationToken, Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        var snapshot = _operations.ToDictionary(pair => pair.Key, pair => Copy(pair.Value));
        _active.Value = true;
        try
        {
            var result = await action(null!, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch
        {
            _operations = snapshot;
            throw;
        }
        finally
        {
            _active.Value = false;
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public Task<TResult> RunAsync<TResult>(GXAmiAtomicOperationOptions options,
        Func<IServiceProvider, CancellationToken, Task<TResult>> action, CancellationToken cancellationToken = default)
        => RunAsync(action, cancellationToken);

    /// <inheritdoc/>
    public DbConnection OpenConnection() => throw new InvalidOperationException("Modules must use operation storage.");

    /// <inheritdoc/>
    public Task<GXModuleOperation?> ReadOperationAsync(string moduleId, string kind, string operationId,
        string ownerId, CancellationToken cancellationToken = default)
        => ReadAsync<GXModuleOperation?>(() =>
        {
            Owners.Add(ownerId);
            var id = GXModuleStorage.GetOperationId(moduleId, kind, operationId);
            if (!_operations.TryGetValue(id, out var value))
            {
                return null;
            }
            if (value.OwnerId != ownerId)
            {
                throw new UnauthorizedAccessException();
            }
            return value.Expires <= DateTimeOffset.UtcNow ? null : Copy(value);
        }, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<GXModuleOperation>> ListOperationsAsync(string moduleId, string kind, string ownerId,
        int offset, int limit, CancellationToken cancellationToken = default)
        => ReadAsync<IReadOnlyList<GXModuleOperation>>(() =>
        {
            if (offset < 0 || limit is < 1 or > 200)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }
            Owners.Add(ownerId);
            Pages.Add((offset, limit));
            return _operations.Values.Where(value => value.ModuleId == moduleId && value.Kind == kind
                && value.OwnerId == ownerId && (value.Expires == null || value.Expires > DateTimeOffset.UtcNow))
                .OrderByDescending(value => value.Created).ThenByDescending(value => value.Id, StringComparer.Ordinal)
                .Skip(offset).Take(limit).Select(Copy).ToArray();
        }, cancellationToken);

    /// <inheritdoc/>
    public Task SaveOperationAsync(GXModuleOperation value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_active.Value)
        {
            throw new InvalidOperationException("An atomic operation is required.");
        }
        Owners.Add(value.OwnerId);
        var id = GXModuleStorage.GetOperationId(value.ModuleId, value.Kind, value.OperationId);
        if (_operations.TryGetValue(id, out var previous))
        {
            if (previous.ConcurrencyStamp != value.ConcurrencyStamp || value.ConcurrencyStamp == null
                || previous.OwnerId != value.OwnerId || previous.Fingerprint != value.Fingerprint
                || previous.SchemaVersion > value.SchemaVersion)
            {
                throw new InvalidOperationException("Conflicting operation version.");
            }
            value.Created = previous.Created;
        }
        else if (value.ConcurrencyStamp != null)
        {
            throw new InvalidOperationException("New operations must not supply a concurrency stamp.");
        }
        value.Id = id;
        value.ConcurrencyStamp = Guid.NewGuid().ToString();
        _operations[id] = Copy(value);
        CancelAfterSave?.Cancel();
        if (FailSaves)
        {
            throw new SqliteException("Simulated private database failure.", 1);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<GXModuleProperty>> ReadPropertiesAsync(string moduleId, string prefix,
        CancellationToken cancellationToken = default) => throw new InvalidOperationException("No module properties are used.");

    /// <inheritdoc/>
    public Task SavePropertyAsync(GXModuleProperty value, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No module properties are used.");

    /// <summary>Reads committed metadata or joins an active transaction without recursively acquiring its lock.</summary>
    /// <typeparam name="T">Read result type.</typeparam>
    /// <param name="read">Read operation applied under the transaction gate.</param>
    /// <param name="token">Cancels acquisition of the read scope.</param>
    /// <returns>The read result.</returns>
    private async Task<T> ReadAsync<T>(Func<T> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_active.Value)
        {
            return read();
        }
        await _gate.WaitAsync(token);
        try
        {
            return read();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Prevents callers from changing a stored operation without a versioned save.</summary>
    /// <param name="operation">Stored or caller-owned metadata.</param>
    /// <returns>An independent operation snapshot.</returns>
    private static GXModuleOperation Copy(GXModuleOperation operation)
        => JsonSerializer.Deserialize<GXModuleOperation>(JsonSerializer.Serialize(operation))!;
}
