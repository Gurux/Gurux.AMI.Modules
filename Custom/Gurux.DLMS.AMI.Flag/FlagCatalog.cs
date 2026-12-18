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

using Resources = Gurux.DLMS.AMI.Flag.Properties.Resources;
using System.Collections.Frozen;
using System.Runtime.Versioning;
using System.Text.Json;
using Gurux.DLMS.AMI.Module;

namespace Gurux.DLMS.AMI.Flag;

/// <summary>Module-lifetime cache initialized from activation JSON and updated after persistent mutations.</summary>
/// <param name="directory">Client used to download complete manufacturer directories.</param>
[UnsupportedOSPlatform("browser")]
public sealed class FlagCatalog(FlagDirectoryClient directory) : IDisposable
{

    /// <summary>Reads host state regardless of the property casing used by its JSON serializer.</summary>
    private static readonly JsonSerializerOptions _stateJson = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Serializes startup loading, source refresh and administrator default mutations.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Complete immutable cache published only after successful state reads or commits.</summary>
    private Snapshot _snapshot = new(false, FrozenDictionary<string, FlagGroup>.Empty,
        FrozenDictionary<string, IReadOnlyList<FlagManufacturer>>.Empty, new([], null, null, null));

    /// <summary>Whether startup or a successful state update has initialized the cache.</summary>
    public bool IsLoaded => Volatile.Read(ref _snapshot).Loaded;

    /// <summary>Loads the host-provided activation snapshot once and publishes the lookup dictionary without querying the database.</summary>
    /// <param name="settings">Host snapshot containing the existing module settings, or no settings during first installation.</param>
    /// <param name="token">Cancels lock acquisition and publication of the initial snapshot.</param>
    /// <returns>A task completing once the cache has been initialized.</returns>
    /// <remarks>The host calls startup before inserting a new module record. Persistent-state APIs cannot be used here.</remarks>
    public async Task LoadAsync(IGXAmiModuleSettingsSnapshot settings, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (!IsLoaded)
            {
                var value = settings.Value;
                var state = new FlagState();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    using var document = JsonDocument.Parse(value);
                    if (document.RootElement.TryGetProperty("$state", out var stored))
                    {
                        state = stored.Deserialize<FlagState>(_stateJson) ?? new FlagState();
                    }
                }
                token.ThrowIfCancellationRequested();
                Publish(state);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Finds the effective default manufacturer entirely from the in-memory snapshot.</summary>
    /// <param name="flagId">Three-letter FLAG ID, matched without casing or surrounding whitespace.</param>
    /// <returns>The default manufacturer, or null when the normalized ID is unknown.</returns>
    /// <exception cref="InvalidDataException">The FLAG ID is not three A-Z letters.</exception>
    /// <exception cref="InvalidOperationException">The catalog has not been initialized.</exception>
    public FlagManufacturer? Find(string flagId)
    {
        var id = FlagDirectoryClient.NormalizeFlagId(flagId);
        var current = Volatile.Read(ref _snapshot);
        EnsureLoaded(current);
        return current.Lookup.TryGetValue(id, out var group)
            ? group.Manufacturers.Single(item => item.Id == group.DefaultManufacturerId) : null;
    }

    /// <summary>Finds all current manufacturer records with an exact normalized company name from the immutable cache.</summary>
    /// <param name="name">Company name containing at most 4096 characters; casing, Unicode compatibility and whitespace are normalized.</param>
    /// <returns>Read-only matching records ordered by FLAG ID and stable identity, or an empty list when no name matches.</returns>
    /// <exception cref="ArgumentException">The name is blank or exceeds 4096 characters.</exception>
    /// <exception cref="InvalidOperationException">The catalog has not been initialized.</exception>
    public IReadOnlyList<FlagManufacturer> FindByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 4096)
        {
            throw new ArgumentException(Resources.LookupNameInvalid, nameof(name));
        }
        var normalized = FlagDirectoryClient.NormalizeName(name);
        var current = Volatile.Read(ref _snapshot);
        EnsureLoaded(current);
        return current.Names.TryGetValue(normalized, out var matches) ? matches : [];
    }

    /// <summary>Returns the immutable administrator catalog without reading database state.</summary>
    /// <returns>Manufacturer alternatives, effective defaults and refresh metadata.</returns>
    /// <exception cref="InvalidOperationException">The catalog has not been initialized.</exception>
    public FlagCatalogView GetView()
    {
        var current = Volatile.Read(ref _snapshot);
        EnsureLoaded(current);
        return current.View;
    }

    /// <summary>Downloads a complete directory, merges persistent state and publishes it after commit.</summary>
    /// <param name="settings">Module-bound host API that atomically updates durable catalog JSON.</param>
    /// <param name="token">Cancels waiting, downloading or persistence.</param>
    /// <returns>A task completing after refresh metadata and manufacturer records have been committed.</returns>
    /// <remarks>Failures retain prior manufacturers and attempt to persist diagnostic metadata before propagating.</remarks>
    /// <exception cref="OperationCanceledException">The caller cancels or the download deadline expires.</exception>
    public async Task RefreshAsync(IGXAmiModuleSettingsSnapshot settings, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        var attempt = DateTimeOffset.UtcNow;
        try
        {
            try
            {
                var downloaded = await directory.DownloadAsync(token);
                var saved = await settings.UpdateStateAsync<FlagState>(state =>
                {
                    foreach (var grouping in downloaded.GroupBy(item => item.FlagId, StringComparer.OrdinalIgnoreCase))
                    {
                        if (!state.Entries.TryGetValue(grouping.Key, out var entry))
                        {
                            state.Entries[grouping.Key] = entry = new();
                        }
                        // Retain local edits and tombstones under the original source identity.
                        var merged = entry.Manufacturers.ToDictionary(item => item.Id, StringComparer.Ordinal);
                        foreach (var item in BestPerIdentity(grouping))
                        {
                            if (!entry.EditedManufacturerIds.Contains(item.Id) && !entry.RemovedManufacturerIds.Contains(item.Id))
                            {
                                merged[item.Id] = item;
                            }
                        }
                        entry.Manufacturers = merged.Values.OrderBy(item => item.Id, StringComparer.Ordinal).ToList();
                    }
                    state.LastAttempt = attempt;
                    state.LastSuccess = DateTimeOffset.UtcNow;
                    state.LastError = null;
                }, token);
                Publish(saved);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                var message = error is OperationCanceledException ? Resources.DownloadTimedOut : error.Message;
                message = message[..Math.Min(message.Length, 500)];
                try
                {
                    var saved = await settings.UpdateStateAsync<FlagState>(state =>
                    {
                        state.LastAttempt = attempt;
                        state.LastError = message;
                    }, token);
                    Publish(saved);
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    // A database outage must not evict the last committed cache.
                    var current = Volatile.Read(ref _snapshot);
                    Volatile.Write(ref _snapshot, current with
                    {
                        View = current.View with { LastAttempt = attempt, LastError = message }
                    });
                }
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Persists an administrator override and publishes the new default only after commit.</summary>
    /// <param name="settings">Module-bound host API for the atomic state update.</param>
    /// <param name="flagId">FLAG ID owning the manufacturer alternatives.</param>
    /// <param name="manufacturerId">Known manufacturer identity, or null to restore automatic selection.</param>
    /// <param name="token">Cancels waiting or persistence before commit.</param>
    /// <returns>A task completing after the updated default becomes available to client lookups.</returns>
    /// <exception cref="KeyNotFoundException">The FLAG ID has not been imported.</exception>
    /// <exception cref="ArgumentException">The manufacturer does not belong to this FLAG ID.</exception>
    public async Task SetDefaultAsync(IGXAmiModuleSettingsSnapshot settings, string flagId, string? manufacturerId, CancellationToken token)
    {
        var id = FlagDirectoryClient.NormalizeFlagId(flagId);
        await _gate.WaitAsync(token);
        try
        {
            var saved = await settings.UpdateStateAsync<FlagState>(state =>
            {
                if (!state.Entries.TryGetValue(id, out var group))
                {
                    throw new KeyNotFoundException(Resources.NotFound);
                }
                if (manufacturerId != null && (group.RemovedManufacturerIds.Contains(manufacturerId) ||
                    !group.Manufacturers.Any(item => item.Id == manufacturerId)))
                {
                    throw new ArgumentException(Resources.InvalidSelection);
                }
                group.DefaultManufacturerId = manufacturerId;
            }, token);
            Publish(saved);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Saves local manufacturer details under the unchanged source identity.</summary>
    /// <param name="settings">Host state API used to commit the edit atomically.</param>
    /// <param name="flagId">FLAG ID owning the manufacturer.</param>
    /// <param name="manufacturerId">Original source identity of the manufacturer to edit.</param>
    /// <param name="update">Replacement details; its identity and FLAG ID are ignored.</param>
    /// <param name="token">Cancels waiting or persistence before commit.</param>
    /// <returns>A task completing after the edited catalog is committed and published.</returns>
    /// <exception cref="ArgumentException">The name is empty or a field is invalid.</exception>
    /// <exception cref="KeyNotFoundException">The active manufacturer does not exist.</exception>
    public Task UpdateManufacturerAsync(IGXAmiModuleSettingsSnapshot settings, string flagId, string manufacturerId,
        FlagManufacturer update, CancellationToken token)
    {
        var fields = new[] { update.Name, update.Address1, update.Address2, update.PostalCode, update.City,
            update.CountryRegion, update.Country, update.Region, update.Url, update.Status };
        if (fields.Any(value => value == null || value.Length > 4096))
        {
            throw new ArgumentException(Resources.InvalidRecord);
        }
        if (string.IsNullOrWhiteSpace(update.Name))
        {
            throw new ArgumentException(Resources.MissingName);
        }
        return MutateManufacturerAsync(settings, flagId, manufacturerId, (group, index) =>
        {
            var original = group.Manufacturers[index];
            group.Manufacturers[index] = update with { Id = original.Id, FlagId = original.FlagId };
            group.EditedManufacturerIds.Add(original.Id);
        }, token);
    }

    /// <summary>Hides a manufacturer permanently and clears its explicit default selection.</summary>
    /// <param name="settings">Host state API used to commit the tombstone atomically.</param>
    /// <param name="flagId">FLAG ID owning the manufacturer.</param>
    /// <param name="manufacturerId">Original source identity to mark removed.</param>
    /// <param name="token">Cancels waiting or persistence before commit.</param>
    /// <returns>A task completing after the filtered catalog is committed and published.</returns>
    /// <exception cref="KeyNotFoundException">The active manufacturer does not exist.</exception>
    public Task RemoveManufacturerAsync(IGXAmiModuleSettingsSnapshot settings, string flagId, string manufacturerId,
        CancellationToken token) => MutateManufacturerAsync(settings, flagId, manufacturerId, (group, index) =>
    {
        group.RemovedManufacturerIds.Add(group.Manufacturers[index].Id);
        if (group.DefaultManufacturerId == manufacturerId)
        {
            group.DefaultManufacturerId = null;
        }
    }, token);

    /// <summary>Serializes one mutation with downloads and publishes only successfully committed state.</summary>
    /// <param name="settings">Host API for atomic updates of persisted state.</param>
    /// <param name="flagId">FLAG ID to normalize and locate.</param>
    /// <param name="manufacturerId">Active manufacturer identity to locate.</param>
    /// <param name="mutate">Change applied to the owning group and manufacturer index.</param>
    /// <param name="token">Cancels lock acquisition or persistence.</param>
    /// <returns>A task completing after publication of the committed catalog.</returns>
    /// <exception cref="KeyNotFoundException">The group or active manufacturer is missing.</exception>
    private async Task MutateManufacturerAsync(IGXAmiModuleSettingsSnapshot settings, string flagId, string manufacturerId,
        Action<FlagGroupState, int> mutate, CancellationToken token)
    {
        var id = FlagDirectoryClient.NormalizeFlagId(flagId);
        await _gate.WaitAsync(token);
        try
        {
            var saved = await settings.UpdateStateAsync<FlagState>(state =>
            {
                if (!state.Entries.TryGetValue(id, out var group) || group.RemovedManufacturerIds.Contains(manufacturerId))
                {
                    throw new KeyNotFoundException(Resources.NotFound);
                }
                var index = group.Manufacturers.FindIndex(item => item.Id == manufacturerId);
                if (index < 0)
                {
                    throw new KeyNotFoundException(Resources.NotFound);
                }
                mutate(group, index);
            }, token);
            Publish(saved);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Builds and atomically exchanges a read-only projection of committed state.</summary>
    /// <param name="state">Durable state successfully read or saved by the host.</param>
    private void Publish(FlagState state)
    {
        var groups = new List<FlagGroup>();
        foreach (var pair in state.Entries.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var items = BestPerIdentity(pair.Value.Manufacturers.Where(item => !pair.Value.RemovedManufacturerIds.Contains(item.Id))).ToArray();
            if (items.Length == 0)
            {
                continue;
            }
            var selected = items.FirstOrDefault(item => item.Id == pair.Value.DefaultManufacturerId);
            var administratorSelected = selected != null;
            selected ??= items[0];
            groups.Add(new(pair.Key, selected.Id, administratorSelected,
                Array.AsReadOnly(items.OrderBy(item => item.Name, StringComparer.Ordinal).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray())));
        }
        var lookup = groups.ToFrozenDictionary(group => group.FlagId, StringComparer.OrdinalIgnoreCase);
        var names = groups.SelectMany(group => group.Manufacturers)
            .GroupBy(item => FlagDirectoryClient.NormalizeName(item.Name), StringComparer.Ordinal)
            .ToFrozenDictionary(group => group.Key,
                group => (IReadOnlyList<FlagManufacturer>)Array.AsReadOnly(group.OrderBy(item => item.FlagId, StringComparer.Ordinal)
                    .ThenBy(item => item.Id, StringComparer.Ordinal).ToArray()), StringComparer.Ordinal);
        var view = new FlagCatalogView(groups.AsReadOnly(), state.LastAttempt, state.LastSuccess, state.LastError);
        Volatile.Write(ref _snapshot, new(true, lookup, names, view));
    }

    /// <summary>Deduplicates manufacturer identities using completeness and stable tie breakers.</summary>
    /// <param name="items">Source or persisted alternatives to order and deduplicate.</param>
    /// <returns>One record per identity, with the automatic default ordered first.</returns>
    private static IEnumerable<FlagManufacturer> BestPerIdentity(IEnumerable<FlagManufacturer> items)
        => items.OrderByDescending(item => item.Completeness)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ThenBy(item => JsonSerializer.Serialize(item), StringComparer.Ordinal)
            .DistinctBy(item => item.Id, StringComparer.Ordinal);

    /// <summary>Rejects reads before startup initializes the immutable cache.</summary>
    /// <param name="current">Snapshot captured at the beginning of a read.</param>
    /// <exception cref="InvalidOperationException">The snapshot is not initialized.</exception>
    private static void EnsureLoaded(Snapshot current)
    {
        if (!current.Loaded)
        {
            throw new InvalidOperationException(Resources.NotInitialized);
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _gate.Dispose();

    /// <summary>One consistently published generation of the module's in-memory catalog.</summary>
    /// <param name="Loaded">Whether persistent state has been loaded successfully.</param>
    /// <param name="Lookup">Immutable dictionary of FLAG IDs and their manufacturer groups.</param>
    /// <param name="Names">Immutable normalized-name index containing all matching current manufacturer records.</param>
    /// <param name="View">Administrator representation of the same catalog generation.</param>
    private sealed record Snapshot(bool Loaded, FrozenDictionary<string, FlagGroup> Lookup,
        FrozenDictionary<string, IReadOnlyList<FlagManufacturer>> Names, FlagCatalogView View);
}
