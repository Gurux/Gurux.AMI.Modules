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

using Gurux.DLMS.AMI.Services;
using System.Text.Json;
using Gurux.DLMS.AMI.Shared.DTOs.Module;

namespace Gurux.AMI.ScriptManagement.Server;

/// <summary>Maps source-free metadata contracts to host-owned operation rows.</summary>
public sealed partial class ScriptRepository
{
    /// <summary>Stable scope shared by all persisted script operations.</summary>
    private const string ModuleId = "Gurux.AMI.ScriptManagement";

    /// <summary>Module-owned queue owner; submitter authorization remains in module metadata.</summary>
    private const string InboxOwner = "$inbox";

    /// <summary>Operation category for source-free proposals.</summary>
    private const string SubmissionKind = "submission";

    /// <summary>Operation category for hashed status credentials.</summary>
    private const string ReceiptKind = "receipt";

    /// <summary>Decodes a versioned metadata snapshot.</summary>
    /// <typeparam name="T">Source-free metadata contract.</typeparam>
    /// <param name="operation">Host-owned operation containing metadata.</param>
    /// <returns>The source-free metadata snapshot.</returns>
    /// <exception cref="InvalidDataException">The stored contract is unsupported or invalid.</exception>
    private static T Decode<T>(GXModuleOperation operation) where T : class
    {
        if (operation.SchemaVersion != 1 || operation.ModuleId != ModuleId)
        {
            throw new InvalidDataException(Message("InvalidMetadata"));
        }
        var result = JsonSerializer.Deserialize<T>(operation.Data) ?? throw new InvalidDataException(Message("InvalidMetadata"));
        if (result is GXScriptSubmission submission)
        {
            if (operation.Kind != SubmissionKind || operation.OwnerId != InboxOwner
                || submission.Id.ToString("N") != operation.OperationId || submission.SourceHash != operation.Fingerprint
                || submission.Status != operation.State)
            {
                throw new InvalidDataException(Message("InvalidMetadata"));
            }
            submission.Operation = operation;
        }
        else if (result is GXScriptReceipt receipt)
        {
            if (operation.Kind != ReceiptKind || operation.OwnerId != ReceiptOwner(receipt.SubmissionId) || receipt.Id != operation.OperationId
                || receipt.SubmissionId.ToString("N") != operation.ParentId || receipt.Status != operation.State)
            {
                throw new InvalidDataException(Message("InvalidMetadata"));
            }
            receipt.Operation = operation;
        }
        return result;
    }

    /// <summary>Reads one proposal through the host owner-scoped contract.</summary>
    /// <param name="db">Host storage.</param>
    /// <param name="id">Submission identity.</param>
    /// <param name="token">Cancels the query.</param>
    /// <returns>The metadata snapshot, or null.</returns>
    private static async Task<GXScriptSubmission?> ReadSubmissionAsync(IGXAmiModuleStorage db, Guid id, CancellationToken token)
    {
        var operation = await db.ReadOperationAsync(ModuleId, SubmissionKind, id.ToString("N"), InboxOwner, token);
        return operation == null ? null : Decode<GXScriptSubmission>(operation);
    }

    /// <summary>Builds a submission-specific scope whose pending receipts have no moving expiry boundary.</summary>
    /// <param name="id">Submission authorized by each receipt in this scope.</param>
    /// <returns>The host owner scope used only for that submission's receipt credentials.</returns>
    private static string ReceiptOwner(Guid id) => "$receipt:" + id.ToString("N");

    /// <summary>Reads an exact hashed status credential.</summary>
    /// <param name="db">Host storage.</param>
    /// <param name="id">Expected submission authorized by the credential.</param>
    /// <param name="hash">SHA-256 status credential hash.</param>
    /// <param name="token">Cancels the query.</param>
    /// <returns>The receipt snapshot, or null.</returns>
    private static async Task<GXScriptReceipt?> ReadReceiptAsync(IGXAmiModuleStorage db, Guid id, string hash, CancellationToken token)
    {
        GXModuleOperation? operation;
        try
        {
            operation = await db.ReadOperationAsync(ModuleId, ReceiptKind, hash, ReceiptOwner(id), token);
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        return operation == null ? null : Decode<GXScriptReceipt>(operation);
    }

    /// <summary>Scans bounded host pages sequentially within a consistent host transaction.</summary>
    /// <param name="db">Host storage.</param>
    /// <param name="kind">Operation category.</param>
    /// <param name="owner">Module-owned scope.</param>
    /// <param name="visit">Sequential inspection or mutation preserving list membership and ordering.</param>
    /// <param name="token">Cancels the scan.</param>
    /// <returns>A task completing after every matching operation has been visited.</returns>
    private static async Task ScanAsync(IGXAmiModuleStorage db, string kind, string owner,
        Func<GXModuleOperation, Task> visit, CancellationToken token)
    {
        for (var offset = 0; ; offset += 200)
        {
            var page = await db.ListOperationsAsync(ModuleId, kind, owner, offset, 200, token);
            foreach (var operation in page)
            {
                await visit(operation);
            }
            if (page.Count < 200)
            {
                return;
            }
        }
    }

    /// <summary>Maps source-free proposal metadata to shared indexed operation fields.</summary>
    /// <param name="row">Source-free metadata snapshot.</param>
    /// <returns>The host-owned storage row.</returns>
    public static GXModuleOperation SubmissionOperation(GXScriptSubmission row) => new()
    {
        Id = GXModuleStorage.GetOperationId(ModuleId, SubmissionKind, row.Id.ToString("N")),
        ModuleId = ModuleId, Kind = SubmissionKind, OperationId = row.Id.ToString("N"),
        OwnerId = InboxOwner, CorrelationId = row.DuplicateKey,
        Fingerprint = row.SourceHash, State = row.Status, Data = JsonSerializer.Serialize(row),
        SearchText = row.ScriptId + "\n" + row.FileName + "\n" + row.Description,
        Created = new DateTimeOffset(row.SubmittedAtTicks, TimeSpan.Zero)
    };

    /// <summary>Maps a hashed status credential to shared operation storage.</summary>
    /// <param name="row">Source-free credential snapshot.</param>
    /// <returns>The host-owned storage row.</returns>
    public static GXModuleOperation ReceiptOperation(GXScriptReceipt row) => new()
    {
        Id = GXModuleStorage.GetOperationId(ModuleId, ReceiptKind, row.Id),
        ModuleId = ModuleId, Kind = ReceiptKind, OperationId = row.Id,
        ParentId = row.SubmissionId.ToString("N"), OwnerId = ReceiptOwner(row.SubmissionId),
        State = row.Status, Data = JsonSerializer.Serialize(row), Created = DateTimeOffset.UtcNow,
        Expires = row.CompletedAtTicks.HasValue ? new DateTimeOffset(row.CompletedAtTicks.Value, TimeSpan.Zero).AddDays(90) : null,
    };

    /// <summary>Saves proposal metadata with its original expected host concurrency token.</summary>
    /// <param name="db">Storage enlisted in the host transaction.</param>
    /// <param name="row">Metadata and any previously read operation.</param>
    /// <param name="insert">Whether this is a new identity.</param>
    /// <param name="token">Cancels persistence.</param>
    /// <returns>A task completing after provisional persistence.</returns>
    private static async Task SaveSubmissionAsync(IGXAmiModuleStorage db, GXScriptSubmission row, bool insert, CancellationToken token)
    {
        var operation = SubmissionOperation(row);
        operation.ConcurrencyStamp = insert ? null : row.Operation?.ConcurrencyStamp ?? throw new InvalidOperationException(Message("ReviewSuperseded"));
        await db.SaveOperationAsync(operation, token);
        row.Operation = operation;
    }

    /// <summary>Saves a credential with its original expected host concurrency token.</summary>
    /// <param name="db">Storage enlisted in the host transaction.</param>
    /// <param name="row">Credential and any previously read operation.</param>
    /// <param name="insert">Whether this is a new identity.</param>
    /// <param name="token">Cancels persistence.</param>
    /// <returns>A task completing after provisional persistence.</returns>
    private static async Task SaveReceiptAsync(IGXAmiModuleStorage db, GXScriptReceipt row, bool insert, CancellationToken token)
    {
        var operation = ReceiptOperation(row);
        operation.ConcurrencyStamp = insert ? null : row.Operation?.ConcurrencyStamp ?? throw new InvalidOperationException(Message("ReviewSuperseded"));
        await db.SaveOperationAsync(operation, token);
        row.Operation = operation;
    }
}
