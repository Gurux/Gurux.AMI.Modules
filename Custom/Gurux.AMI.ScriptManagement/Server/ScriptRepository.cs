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

using System.Globalization;
using System.Resources;
using Gurux.DLMS.AMI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Gurux.AMI.ScriptManagement.Server;

/// <summary>Persists source-free metadata and receipt credentials in serializable AMI database transactions.</summary>
/// <param name="storage">Current host-owned operation storage.</param>
/// <param name="atomic">Host serializable transaction coordinator.</param>
public sealed partial class ScriptRepository(IGXAmiModuleStorage storage, IGXAmiAtomicOperation atomic)
{
    /// <summary>Localized storage validation and recovery messages.</summary>
    private static readonly ResourceManager _resources = new("Gurux.AMI.ScriptManagement.Properties.StorageResources", typeof(ScriptRepository).Assembly);

    /// <summary>Returns a localized storage message.</summary>
    /// <param name="key">Storage resource key.</param>
    /// <returns>The localized complete message.</returns>
    internal static string Message(string key) => _resources.GetString(key, CultureInfo.CurrentUICulture)!;

    /// <summary>Initializes host-owned storage before entering a host transaction.</summary>
    /// <param name="token">Cancels host initialization.</param>
    /// <returns>A task completing once host operation storage is ready.</returns>
    public Task EnsureSchemaAsync(CancellationToken token) => storage.InitializeAsync(token);

    /// <summary>Runs all metadata reads and mutations in one host serializable transaction.</summary>
    /// <typeparam name="T">Committed result type.</typeparam>
    /// <param name="action">Sequential work using storage from the supplied host scope.</param>
    /// <param name="token">Cancels work before commit.</param>
    /// <returns>The committed result.</returns>
    private Task<T> TransactionAsync<T>(Func<IGXAmiModuleStorage, Task<T>> action, CancellationToken token)
        => atomic.RunAsync((services, cancellationToken) => action(services.GetRequiredService<IGXAmiModuleStorage>()), token);

    /// <summary>Reads one metadata row without opening any source file.</summary>
    /// <param name="id">Persistent submission identity.</param>
    /// <param name="token">Cancels the query.</param>
    /// <returns>The stored metadata row, including historical completed submissions.</returns>
    /// <exception cref="FileNotFoundException">No submission has this identity.</exception>
    public async Task<GXScriptSubmission> ReadAsync(Guid id, CancellationToken token)
    {
        return await ReadSubmissionAsync(storage, id, token)
            ?? throw new FileNotFoundException(Message("SubmissionNotFound"));
    }

    /// <summary>Checks active duplicates before quota and atomically admits a proposal and another receipt.</summary>
    /// <param name="proposal">Validated proposal with source and owner.</param>
    /// <param name="tokenHash">Private SHA-256 status credential hash.</param>
    /// <param name="sources">Immutable source store.</param>
    /// <param name="maximumPending">Maximum active proposal count.</param>
    /// <param name="token">Cancels work before commit.</param>
    /// <returns>The original proposal identity on retry or the newly admitted metadata.</returns>
    /// <exception cref="InvalidOperationException">The active proposal quota is full.</exception>
    public Task<ScriptProposal> CreateAsync(ScriptProposal proposal, string tokenHash, ScriptSourceStore sources,
        int maximumPending, CancellationToken token) => TransactionAsync(async db =>
    {
        var row = GXScriptSubmission.FromProposal(proposal, GXScriptSubmission.Hash(proposal.Source));
        var pendingCount = 0;
        GXScriptSubmission? duplicate = null;
        await ScanAsync(db, SubmissionKind, InboxOwner, operation =>
        {
            var candidate = Decode<GXScriptSubmission>(operation);
            if (candidate.Status == "Pending")
            {
                ++pendingCount;
                if (candidate.DuplicateKey == row.DuplicateKey)
                {
                    duplicate = candidate;
                }
            }
            return Task.CompletedTask;
        }, token);
        if (duplicate != null)
        {
            row = duplicate;
        }
        else
        {
            if (pendingCount >= maximumPending)
            {
                throw new InvalidOperationException(Message("InboxFull"));
            }
            await sources.WriteAsync(proposal.Id, proposal.Source, token);
            await SaveSubmissionAsync(db, row, true, token);
        }
        await SaveReceiptAsync(db, new GXScriptReceipt { Id = tokenHash, SubmissionId = row.Id }, true, token);
        return row.ToProposal();
    }, token);

    /// <summary>Counts and reads a consistent bounded metadata page using module ownership and search filters.</summary>
    /// <param name="userId">Authenticated owner identity, or null.</param>
    /// <param name="administrator">Whether all owners may be viewed.</param>
    /// <param name="offset">Zero-based first matching row.</param>
    /// <param name="limit">Page size from 1 through 200.</param>
    /// <param name="search">Optional script, file name or description substring, at most 256 characters.</param>
    /// <param name="token">Cancels both metadata queries.</param>
    /// <returns>Source-free proposals and the matching active count.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The requested page bounds or search length are invalid.</exception>
    public Task<ScriptPage> PageAsync(string? userId, bool administrator, int offset, int limit, string? search, CancellationToken token)
    {
        if (offset < 0 || limit is < 1 or > 200 || search?.Length > 256)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), Message("InvalidPage"));
        }
        search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        return TransactionAsync(async db =>
        {
            var items = new List<ScriptProposal>(limit);
            var total = 0;
            await ScanAsync(db, SubmissionKind, InboxOwner, operation =>
            {
                var row = Decode<GXScriptSubmission>(operation);
                if (row.Status == "Pending" && (administrator || userId != null && row.SubmittedBy == userId)
                    && (search == null || operation.SearchText?.Contains(search, StringComparison.OrdinalIgnoreCase) == true))
                {
                    if (total >= offset && items.Count < limit)
                    {
                        items.Add(row.ToProposal());
                    }
                    ++total;
                }
                return Task.CompletedTask;
            }, token);
            return new ScriptPage(items, total);
        }, token);
    }

    /// <summary>Atomically claims the matching pending revision for five minutes.</summary>
    /// <param name="request">Identity and expected revision.</param>
    /// <param name="lease">Unique publisher identity.</param>
    /// <param name="token">Cancels work before commit.</param>
    /// <returns>The claimed metadata row.</returns>
    /// <exception cref="InvalidOperationException">The revision is stale, completed, or claimed by another publisher.</exception>
    public Task<GXScriptSubmission> ClaimAsync(ReviewScriptRequest request, Guid lease, CancellationToken token)
        => TransactionAsync(async db =>
    {
        var row = await FindAsync(db, request, token);
        if (Publishing(row) && row.LeaseId != lease)
        {
            throw new InvalidOperationException(Message("Publishing"));
        }
        row.LeaseId = lease;
        row.LeaseExpiresAtTicks = DateTimeOffset.UtcNow.AddMinutes(5).UtcTicks;
        await SaveSubmissionAsync(db, row, false, token);
        return row;
    }, token);

    /// <summary>Commits a review and completes every retry receipt in the same transaction.</summary>
    /// <param name="request">Identity and expected revision.</param>
    /// <param name="lease">Required exact publisher claim for approval.</param>
    /// <param name="status">Approved or Rejected decision.</param>
    /// <param name="version">Published version, if approved.</param>
    /// <param name="token">Cancels work before commit.</param>
    /// <returns>A task completing after the decision and receipts commit.</returns>
    /// <exception cref="InvalidOperationException">The revision is stale or the publication claim prevents this decision.</exception>
    /// <exception cref="ArgumentException">The requested decision is neither Approved nor Rejected.</exception>
    public Task CompleteAsync(ReviewScriptRequest request, Guid? lease, string status, string? version, CancellationToken token)
        => TransactionAsync(async db =>
    {
        var row = await FindAsync(db, request, token);
        if (status != "Approved" && status != "Rejected")
        {
            throw new ArgumentException(Message("InvalidStatus"), nameof(status));
        }
        if ((status == "Approved" && (lease == null || row.LeaseId != lease)) || (status == "Rejected" && Publishing(row)))
        {
            throw new InvalidOperationException(Message("ReviewSuperseded"));
        }
        row.Status = status;
        row.Version = version;
        row.CompletedAtTicks = DateTimeOffset.UtcNow.UtcTicks;
        row.LeaseId = null;
        row.LeaseExpiresAtTicks = null;
        row.DuplicateKey = GXScriptSubmission.Hash("completed:" + row.Id.ToString("N"));
        await SaveSubmissionAsync(db, row, false, token);
        await ScanAsync(db, ReceiptKind, ReceiptOwner(request.Id), async operation =>
        {
            var receipt = Decode<GXScriptReceipt>(operation);
            receipt.Status = status;
            receipt.Version = version;
            receipt.CompletedAtTicks = row.CompletedAtTicks;
            await SaveReceiptAsync(db, receipt, false, token);
        }, token);
        return true;
    }, token);

    /// <summary>Releases only the matching claim on an active proposal.</summary>
    /// <param name="id">Proposal identity.</param>
    /// <param name="lease">Publisher claim to release.</param>
    /// <param name="token">Cancels work before commit.</param>
    /// <returns>A task completing after the conditional release.</returns>
    public Task ReleaseAsync(Guid id, Guid lease, CancellationToken token) => TransactionAsync(async db =>
    {
        var row = await ReadSubmissionAsync(db, id, token);
        if (row != null && row.Status == "Pending" && row.LeaseId == lease)
        {
            row.LeaseId = null;
            row.LeaseExpiresAtTicks = null;
            await SaveSubmissionAsync(db, row, false, token);
        }
        return true;
    }, token);

    /// <summary>Reads the exact credential-authorized status without loading source files.</summary>
    /// <param name="id">Expected submission identity.</param>
    /// <param name="tokenHash">SHA-256 of the supplied status credential.</param>
    /// <param name="token">Cancels metadata queries.</param>
    /// <returns>The authorized status, or null for unknown, mismatched or expired credentials.</returns>
    public Task<SubmissionStatusResponse?> GetStatusAsync(Guid id, string tokenHash, CancellationToken token)
        => TransactionAsync<SubmissionStatusResponse?>(async db =>
    {
        var receipt = await ReadReceiptAsync(db, id, tokenHash, token);
        if (receipt == null || receipt.SubmissionId != id || receipt.CompletedAtTicks < DateTimeOffset.UtcNow.AddDays(-90).UtcTicks)
        {
            return null;
        }
        var row = await ReadSubmissionAsync(db, id, token);
        return new(id, row?.Status == "Pending" ? (Publishing(row) ? "Publishing" : "Pending") : receipt.Status, receipt.Version);
    }, token);

    /// <summary>Reads and validates the current pending revision within the review transaction.</summary>
    /// <param name="db">Host storage in the active transaction.</param>
    /// <param name="request">Expected identity and revision.</param>
    /// <param name="token">Cancels the query.</param>
    /// <returns>The currently reviewable row.</returns>
    private static async Task<GXScriptSubmission> FindAsync(IGXAmiModuleStorage db,
        ReviewScriptRequest request, CancellationToken token)
    {
        var row = await ReadSubmissionAsync(db, request.Id, token);
        if (row == null || row.Status != "Pending" || string.IsNullOrEmpty(request.Revision) || row.Revision != request.Revision)
        {
            throw new InvalidOperationException(Message("SubmissionNotFound"));
        }
        return row;
    }

    /// <summary>Determines whether an active row has an unexpired publisher claim.</summary>
    /// <param name="row">Metadata row to inspect.</param>
    /// <returns>True while another review must wait for claim expiry or release.</returns>
    private static bool Publishing(GXScriptSubmission row)
        => row.LeaseId != null && row.LeaseExpiresAtTicks > DateTimeOffset.UtcNow.UtcTicks;
}
