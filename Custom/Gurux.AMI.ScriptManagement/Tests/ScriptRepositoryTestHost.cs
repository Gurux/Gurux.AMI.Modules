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
using Gurux.AMI.ScriptManagement.Server;
using Gurux.DLMS.AMI.Module;
using Gurux.DLMS.AMI.Services;
using Gurux.DLMS.AMI.Shared.DTOs.Module;

namespace Gurux.AMI.ScriptManagement.Tests;

/// <summary>Provides transactional host contracts and private source storage for behavior tests.</summary>
internal sealed class ScriptRepositoryTestHost : IAsyncDisposable
{
    /// <summary>Temporary source workspace owned exclusively by this fixture.</summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "script-contract-" + Guid.NewGuid().ToString("N"));

    /// <summary>Host storage and transaction contract implementation.</summary>
    internal ContractStorage Storage { get; } = new();

    /// <summary>Settings that reject all obsolete state operations.</summary>
    internal MemorySettings Settings { get; } = new();

    /// <summary>Immutable private source store.</summary>
    internal ScriptSourceStore Sources => new(Path.Combine(_root, "sources"));

    /// <summary>Repository sharing host storage across independent request scopes.</summary>
    internal ScriptRepository Repository => new(Storage, Storage);

    /// <summary>Initializes the private workspace and host storage.</summary>
    /// <returns>A task completing once storage is ready.</returns>
    internal Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return Repository.EnsureSchemaAsync(default);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        var resolved = Path.GetFullPath(_root);
        if (!resolved.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Fixture directory escaped the temporary workspace.");
        }
        if (Directory.Exists(resolved))
        {
            Directory.Delete(resolved, true);
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Rejects obsolete module state access so tests detect accidental legacy fallbacks.</summary>
    internal sealed class MemorySettings : IGXAmiModuleSettingsSnapshot
    {
        /// <summary>Number of attempted obsolete state reads or writes.</summary>
        internal int StateAccesses { get; private set; }

        /// <inheritdoc/>
        public string? Value => "{}";

        /// <inheritdoc/>
        public T Read<T>() where T : new() => new();

        /// <inheritdoc/>
        public Task<T> ReadStateAsync<T>(CancellationToken cancellationToken = default) where T : class, new()
        {
            ++StateAccesses;
            throw new InvalidOperationException("Legacy state reads are forbidden.");
        }

        /// <inheritdoc/>
        public Task<T> UpdateStateAsync<T>(Action<T> update, CancellationToken cancellationToken = default) where T : class, new()
        {
            ++StateAccesses;
            throw new InvalidOperationException("Legacy state writes are forbidden.");
        }
    }

    /// <summary>Models host owner scopes, bounded pages, expected concurrency tokens and serializable rollback.</summary>
    internal sealed class ContractStorage : IGXAmiModuleStorage, IGXAmiAtomicOperation, IServiceProvider
    {
        /// <summary>Committed independent operation snapshots.</summary>
        private Dictionary<string, GXModuleOperation> _operations = [];

        /// <summary>Serializes callbacks as required by the host transaction contract.</summary>
        private readonly SemaphoreSlim _gate = new(1, 1);

        /// <summary>Transaction-local provisional operation snapshots.</summary>
        private readonly AsyncLocal<Dictionary<string, GXModuleOperation>?> _current = new();

        /// <summary>Whether host initialization has completed.</summary>
        internal bool Initialized { get; private set; }

        /// <summary>Operation kind whose next persistence attempts fail before commit.</summary>
        internal string? FailKind { get; set; }

        /// <summary>Largest host page size requested by the repository.</summary>
        internal int MaximumPageSize { get; private set; }

        /// <summary>Owner scopes requested while enumerating receipt metadata.</summary>
        internal List<string> ReceiptListOwners { get; } = [];

        /// <inheritdoc/>
        public object? GetService(Type serviceType) => serviceType == typeof(IGXAmiModuleStorage) ? this : null;

        /// <inheritdoc/>
        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_current.Value != null)
            {
                throw new InvalidOperationException("Initialization must precede the host transaction.");
            }
            Initialized = true;
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        public async Task<TResult> RunAsync<TResult>(Func<IServiceProvider, CancellationToken, Task<TResult>> action, CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                _current.Value = _operations.ToDictionary(pair => pair.Key, pair => Copy(pair.Value));
                var result = await action(this, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                _operations = _current.Value;
                return result;
            }
            finally
            {
                _current.Value = null;
                _gate.Release();
            }
        }

        /// <inheritdoc/>
        public Task<TResult> RunAsync<TResult>(GXAmiAtomicOperationOptions options, Func<IServiceProvider, CancellationToken, Task<TResult>> action, CancellationToken cancellationToken = default)
            => RunAsync(action, cancellationToken);

        /// <inheritdoc/>
        public DbConnection OpenConnection() => throw new InvalidOperationException("Modules must use host storage contracts.");

        /// <inheritdoc/>
        public Task<GXModuleOperation?> ReadOperationAsync(string moduleId, string kind, string operationId, string ownerId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = _current.Value ?? _operations;
            rows.TryGetValue(GXModuleStorage.GetOperationId(moduleId, kind, operationId), out var value);
            if (value != null && value.OwnerId != ownerId)
            {
                throw new UnauthorizedAccessException();
            }
            return Task.FromResult(value == null || value.Expires <= DateTimeOffset.UtcNow ? null : Copy(value));
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<GXModuleOperation>> ListOperationsAsync(string moduleId, string kind, string ownerId, int offset, int limit, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (offset < 0 || limit is < 1 or > 200)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }
            MaximumPageSize = Math.Max(MaximumPageSize, limit);
            if (kind == "receipt")
            {
                ReceiptListOwners.Add(ownerId);
            }
            var rows = _current.Value ?? _operations;
            return Task.FromResult<IReadOnlyList<GXModuleOperation>>(rows.Values
                .Where(row => row.ModuleId == moduleId && row.Kind == kind && row.OwnerId == ownerId && !(row.Expires <= DateTimeOffset.UtcNow))
                .OrderByDescending(row => row.Created).ThenByDescending(row => row.Id, StringComparer.Ordinal)
                .Skip(offset).Take(limit).Select(Copy).ToArray());
        }

        /// <inheritdoc/>
        public Task SaveOperationAsync(GXModuleOperation value, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = _current.Value ?? throw new InvalidOperationException("Host transaction required.");
            if (value.Kind == FailKind)
            {
                throw new IOException("Simulated host storage failure.");
            }
            value.Id = GXModuleStorage.GetOperationId(value.ModuleId, value.Kind, value.OperationId);
            rows.TryGetValue(value.Id, out var previous);
            if (previous == null ? value.ConcurrencyStamp != null : value.ConcurrencyStamp == null || previous.ConcurrencyStamp != value.ConcurrencyStamp || previous.OwnerId != value.OwnerId || previous.Fingerprint != value.Fingerprint)
            {
                throw new InvalidOperationException("Host operation conflict.");
            }
            value.Created = previous?.Created ?? (value.Created == default ? DateTimeOffset.UtcNow : value.Created);
            value.ConcurrencyStamp = Guid.NewGuid().ToString();
            rows[value.Id] = Copy(value);
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<GXModuleProperty>> ReadPropertiesAsync(string moduleId, string prefix, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Script metadata must not use module properties.");

        /// <inheritdoc/>
        public Task SavePropertyAsync(GXModuleProperty value, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Script metadata must not use module properties.");

        /// <summary>Copies a stored operation to preserve host snapshot isolation.</summary>
        /// <param name="value">Operation to copy.</param>
        /// <returns>An independent operation snapshot.</returns>
        private static GXModuleOperation Copy(GXModuleOperation value) => JsonSerializer.Deserialize<GXModuleOperation>(JsonSerializer.Serialize(value))!;
    }
}
