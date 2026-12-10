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

using System.Security.Cryptography;
using System.Text.Json;
using Gurux.DLMS.AMI.Services;

namespace Gurux.AMI.Device.Importer;

/// <summary>Retains secret-free, owner-bound previews and committed outcomes in shared host storage for one hour.</summary>
/// <remarks>Device writes and preview completion use one serializable host transaction. Failed writes leave the preview available for a validated retry.</remarks>
public sealed class DeviceImportSessions
{

    /// <summary>Stable namespace for importer metadata across package versions.</summary>
    private const string ModuleId = "Gurux.AMI.Device.Importer";

    /// <summary>Shared operation category containing both previews and committed responses.</summary>
    private const string OperationKind = "import-preview";

    /// <summary>Stores the proposed identities and optional committed result without device settings or credentials.</summary>
    private sealed class Entry
    {

        /// <summary>Gets the copied actions that must be revalidated before writing.</summary>
        public required DeviceImportPreviewRow[] Rows { get; init; }

        /// <summary>Gets or sets the binding of the original request and groups used by a committed write.</summary>
        public string? WriteFingerprint { get; set; }

        /// <summary>Gets or sets the committed identifiers in original request order.</summary>
        public Guid[]? Result { get; set; }
    }

    /// <summary>Stores operations in the current host transaction.</summary>
    private readonly IGXAmiModuleStorage _storage;

    /// <summary>Serializes preview transitions with repository writes across host scopes.</summary>
    private readonly IGXAmiAtomicOperation _atomic;

    /// <summary>Supplies UTC instants for the original one-hour lifetime.</summary>
    private readonly TimeProvider _clock;

    /// <summary>Creates a preview store using the authenticated host scope's shared storage and transaction services.</summary>
    /// <param name="storage">Shared operation storage enlisted in host transactions.</param>
    /// <param name="atomic">The current host transaction service.</param>
    /// <param name="timeProvider">Optional clock used to evaluate preview expiration.</param>
    public DeviceImportSessions(IGXAmiModuleStorage storage, IGXAmiAtomicOperation atomic, TimeProvider? timeProvider = null)
    {
        _storage = storage;
        _atomic = atomic;
        _clock = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Hashes the original device input and update mode without retaining settings or keys.</summary>
    /// <param name="batch">The unresolved transient request, before name resolution changes IDs.</param>
    /// <returns>A SHA-256 fingerprint excluding preview tokens and groups.</returns>
    public static string Fingerprint(DeviceImportBatch batch) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { batch.Devices, batch.UpdateExistingDevices })));

    /// <summary>Binds the original device input and selected existing groups before preparation changes IDs.</summary>
    /// <param name="batch">The original transient request.</param>
    /// <returns>A SHA-256 binding of input and sorted group identifiers.</returns>
    internal static string WriteFingerprint(DeviceImportBatch batch) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { fingerprint = Fingerprint(batch), Groups = batch.Groups?.Select(group => group.Id).Order().ToArray() })));

    /// <summary>Issues a durable unpredictable preview token, allowing at most 2000 unexpired preview or committed-response tokens per owner.</summary>
    /// <param name="owner">Stable authenticated owner identifier.</param>
    /// <param name="fingerprint">The original unresolved input fingerprint.</param>
    /// <param name="rows">The proposed device actions without settings or security keys.</param>
    /// <param name="token">Cancels schema initialization and the preview transaction.</param>
    /// <returns>A token valid for one hour across host scopes and process restarts.</returns>
    /// <exception cref="DeviceImportConflictException">The owner already has 2000 unexpired tokens or the plan is invalid.</exception>
    public async Task<string> CreateAsync(string owner, string fingerprint, DeviceImportPreviewRow[] rows, CancellationToken token)
    {
        RequireOwner(owner);
        if (!IsFingerprint(fingerprint) || !ValidRows(rows))
        {
            throw Conflict();
        }
        await _storage.InitializeAsync(token);
        return await _atomic.RunAsync(async (_, cancellationToken) =>
        {
            var now = _clock.GetUtcNow();
            int active = 0;
            for (int offset = 0; ; offset += 200)
            {
                var page = await _storage.ListOperationsAsync(ModuleId, OperationKind, owner, offset, 200, cancellationToken);
                active += page.Count(operation => operation.Expires == null || operation.Expires > now);
                if (active >= 2000)
                {
                    throw new DeviceImportConflictException(Properties.Resources.TooManyActivePreviewsTryAgainAfterExistingPreviewsExpire);
                }
                if (page.Count < 200)
                {
                    break;
                }
            }
            string previewToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await _storage.SaveOperationAsync(new GXModuleOperation
            {
                ModuleId = ModuleId, Kind = OperationKind, OperationId = previewToken, OwnerId = owner,
                Fingerprint = fingerprint, Created = now, Expires = now.AddHours(1), State = "Previewed",
                Data = JsonSerializer.Serialize(new Entry
                {
                    Rows = rows.Select(row => new DeviceImportPreviewRow { Name = row.Name, Id = row.Id, Update = row.Update }).ToArray()
                })
            }, cancellationToken);
            return previewToken;
        }, token);
    }

    /// <summary>Revalidates and commits one preview or returns its currently authorized committed response.</summary>
    /// <param name="owner">Stable authenticated owner identifier.</param>
    /// <param name="batch">Original transient request including the preview token and selected groups.</param>
    /// <param name="write">Revalidates the plan and performs provisional repository writes in the supplied host scope.</param>
    /// <param name="authorizeReceipt">Rechecks current policies and device visibility before exposing committed IDs.</param>
    /// <param name="notifications">Host options attributing importer repository notifications.</param>
    /// <param name="storageInitialized">Whether the caller already initialized storage before opening an outer transaction.</param>
    /// <param name="token">Cancels initialization, authorization, writes and completion before commit.</param>
    /// <returns>Committed device IDs in original request order.</returns>
    /// <exception cref="DeviceImportConflictException">The preview is missing, expired, corrupt, inaccessible or bound to other input or groups.</exception>
    /// <exception cref="UnauthorizedAccessException">Current permissions no longer allow a committed response to be returned.</exception>
    internal async Task<IEnumerable<Guid>> ExecuteAsync(string owner, DeviceImportBatch batch,
        Func<IServiceProvider, DeviceImportPreviewRow[], CancellationToken, Task<Guid[]>> write,
        Func<IServiceProvider, Guid[], CancellationToken, Task> authorizeReceipt,
        GXAmiAtomicOperationOptions notifications, CancellationToken token, bool storageInitialized = false)
    {
        RequireOwner(owner);
        string previewToken = batch.PreviewToken ?? "";
        if (!IsFingerprint(previewToken))
        {
            throw Conflict();
        }
        string fingerprint = Fingerprint(batch);
        string writeFingerprint = WriteFingerprint(batch);
        if (!storageInitialized)
        {
            await _storage.InitializeAsync(token);
        }
        return await _atomic.RunAsync<IEnumerable<Guid>>(notifications, async (local, cancellationToken) =>
        {
            GXModuleOperation? operation;
            try
            {
                operation = await _storage.ReadOperationAsync(ModuleId, OperationKind, previewToken, owner, cancellationToken);
            }
            catch (UnauthorizedAccessException)
            {
                throw Conflict();
            }
            if (operation == null || operation.ModuleId != ModuleId || operation.Kind != OperationKind
                || operation.OperationId != previewToken || operation.OwnerId != owner || operation.SchemaVersion != 1
                || operation.Expires == null || operation.Expires <= _clock.GetUtcNow()
                || operation.Fingerprint != fingerprint)
            {
                throw Conflict();
            }
            var entry = Decode(operation);
            if (entry.Result != null)
            {
                if (entry.WriteFingerprint != writeFingerprint)
                {
                    throw Conflict();
                }
                await authorizeReceipt(local, entry.Result, cancellationToken);
                return entry.Result.ToArray();
            }
            var ids = await write(local, entry.Rows, cancellationToken);
            if (ids.Length != entry.Rows.Length || ids.Any(id => id == Guid.Empty))
            {
                throw Conflict();
            }
            cancellationToken.ThrowIfCancellationRequested();
            entry.WriteFingerprint = writeFingerprint;
            entry.Result = ids.ToArray();
            operation.State = "Completed";
            operation.Data = JsonSerializer.Serialize(entry);
            await _storage.SaveOperationAsync(operation, cancellationToken);
            return ids.ToArray();
        }, token);
    }

    /// <summary>Binds a valid preview to an accepted job lifetime inside its acceptance transaction.</summary>
    /// <param name="owner">Authenticated initiating account.</param>
    /// <param name="batch">Unchanged previewed input.</param>
    /// <param name="deadline">The accepted job's durable execution deadline.</param>
    /// <param name="token">Cancels preview verification and persistence.</param>
    /// <returns>The original secret-free plan, including any already committed outcome.</returns>
    /// <exception cref="DeviceImportConflictException">The preview is expired, changed or inaccessible.</exception>
    internal async Task<DeviceImportReportRow[]> AcceptJobAsync(string owner, DeviceImportBatch batch, DateTimeOffset deadline, CancellationToken token)
    {
        RequireOwner(owner);
        var operation = await _storage.ReadOperationAsync(ModuleId, OperationKind, batch.PreviewToken ?? "", owner, token);
        if (operation == null || operation.Fingerprint != Fingerprint(batch) || operation.Expires <= _clock.GetUtcNow())
        {
            throw Conflict();
        }
        var entry = Decode(operation);
        if (entry.Result != null && entry.WriteFingerprint != WriteFingerprint(batch))
        {
            throw Conflict();
        }
        operation.Expires = deadline.AddDays(7);
        await _storage.SaveOperationAsync(operation, token);
        return entry.Rows.Select((row, index) => new DeviceImportReportRow
        {
            Name = row.Name, Update = row.Update, Id = entry.Result == null ? row.Id : entry.Result[index],
            Status = entry.Result == null ? DeviceImportReportStatus.Pending : DeviceImportReportStatus.Confirmed
        }).ToArray();
    }

    /// <summary>Validates only the requested operation's supported metadata and secret-free payload.</summary>
    /// <param name="operation">An owner-validated operation read in the current transaction.</param>
    /// <returns>The supported preview or committed response.</returns>
    /// <exception cref="DeviceImportConflictException">Metadata is malformed or contains an inconsistent state.</exception>
    private static Entry Decode(GXModuleOperation operation)
    {
        try
        {
            var entry = JsonSerializer.Deserialize<Entry>(operation.Data);
            if (entry == null || !ValidRows(entry.Rows)
                || (operation.State == "Previewed" && (entry.Result != null || entry.WriteFingerprint != null))
                || (operation.State == "Completed" && (entry.Result == null || entry.Result.Length != entry.Rows.Length
                    || entry.Result.Any(id => id == Guid.Empty) || !IsFingerprint(entry.WriteFingerprint)))
                || (operation.State != "Previewed" && operation.State != "Completed"))
            {
                throw Conflict();
            }
            return entry;
        }
        catch (JsonException)
        {
            throw Conflict();
        }
    }

    /// <summary>Checks bounded plan metadata and consistent create or update identities.</summary>
    /// <param name="rows">Stored or proposed plan rows.</param>
    /// <returns>Whether all rows contain a valid bounded device action.</returns>
    private static bool ValidRows(DeviceImportPreviewRow[]? rows) => rows is { Length: >= 1 and <= 1000 }
        && rows.All(row => row != null && !string.IsNullOrWhiteSpace(row.Name) && row.Name.Length <= 64
            && row.Update == (row.Id != Guid.Empty))
        && rows.Select(row => row.Name).Distinct(StringComparer.Ordinal).Count() == rows.Length;

    /// <summary>Checks the fixed-size hexadecimal representation used for tokens and request hashes.</summary>
    /// <param name="value">Potential token or fingerprint.</param>
    /// <returns>Whether the value contains exactly 64 hexadecimal characters.</returns>
    private static bool IsFingerprint(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    /// <summary>Rejects missing or unbounded authenticated owners before accessing shared storage.</summary>
    /// <param name="owner">Stable authenticated owner identifier.</param>
    /// <exception cref="DeviceImportConflictException">The owner identifier is unavailable or invalid.</exception>
    private static void RequireOwner(string owner)
    {
        if (string.IsNullOrWhiteSpace(owner) || owner.Length > 512)
        {
            throw Conflict();
        }
    }

    /// <summary>Creates a localized response for invalid or unavailable preview metadata.</summary>
    /// <returns>The controlled conflict without disclosing stored input or other owners.</returns>
    private static DeviceImportConflictException Conflict()
        => new(Properties.Resources.ImportInputChangedOrPreviewExpiredPreviewAgainBeforeImporting);
}
