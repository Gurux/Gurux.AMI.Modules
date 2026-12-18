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
using System.Text;
using Gurux.DLMS.AMI.Services;
using Gurux.DLMS.AMI.Shared.DTOs.Module;
using Resources = Gurux.DLMS.AMI.DeviceProfiles.Properties.Resources;

namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Persists source-free submissions through host-owned operation storage and serializable transactions.</summary>
/// <param name="storage">Host storage participating in the ambient atomic transaction.</param>
/// <param name="atomic">Host transaction coordinator for admission, review and publication claims.</param>
public sealed class ProfileRepository(IGXAmiModuleStorage storage, IGXAmiAtomicOperation atomic)
{
    /// <summary>Internal shared inbox owner; public receipts and authenticated review endpoints enforce access.</summary>
    internal const string InboxOwner = "$inbox";

    /// <summary>Reads one metadata operation without loading its private source.</summary>
    /// <param name="id">Submission identity.</param>
    /// <param name="token">Cancels the metadata read.</param>
    /// <returns>The stored source-free submission.</returns>
    /// <exception cref="FileNotFoundException">The submission is absent.</exception>
    public async Task<GXProfileSubmission> ReadAsync(Guid id, CancellationToken token)
        => GXProfileSubmission.FromOperation(await ReadOperationAsync(id, token));

    /// <summary>Checks duplicates and quota atomically before persisting a source and its metadata.</summary>
    /// <param name="item">Validated pending submission.</param>
    /// <param name="sources">Private immutable source store.</param>
    /// <param name="maximum">Maximum retained submission count.</param>
    /// <param name="token">Cancels source and operation writes before commit.</param>
    /// <returns>The committed source-free metadata.</returns>
    /// <exception cref="InvalidOperationException">The inbox is full or the profile is already submitted.</exception>
    public Task<GXProfileSubmission> CreateAsync(ProfileSubmission item, ProfileSourceStore sources, int maximum, CancellationToken token)
        => atomic.RunAsync(async (_, cancellationToken) =>
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Profile.Gxc)));
            var row = GXProfileSubmission.FromSubmission(item, hash);
            var count = 0;
            var duplicate = false;
            await ScanAsync(operation =>
            {
                count++;
                duplicate |= operation.CorrelationId == row.DuplicateKey;
            }, cancellationToken);
            if (duplicate)
            {
                throw new InvalidOperationException(Resources.AlreadySubmitted);
            }
            if (count >= maximum)
            {
                throw new InvalidOperationException(Resources.InboxFull);
            }
            await sources.WriteAsync(item.Id, item.Profile.Gxc, cancellationToken);
            await storage.SaveOperationAsync(row.ToOperation(), cancellationToken);
            return row;
        }, token);

    /// <summary>Applies a review or publication-lease mutation to the latest version in one host transaction.</summary>
    /// <param name="id">Submission identity.</param>
    /// <param name="update">Validated metadata mutation.</param>
    /// <param name="token">Cancels the transaction before commit.</param>
    /// <returns>The committed metadata.</returns>
    /// <exception cref="FileNotFoundException">The submission is absent.</exception>
    public Task<GXProfileSubmission> UpdateAsync(Guid id, Action<GXProfileSubmission> update, CancellationToken token)
        => atomic.RunAsync(async (_, cancellationToken) =>
        {
            var operation = await ReadOperationAsync(id, cancellationToken);
            var row = GXProfileSubmission.FromOperation(operation);
            update(row);
            var value = row.ToOperation();
            value.ConcurrencyStamp = operation.ConcurrencyStamp;
            await storage.SaveOperationAsync(value, cancellationToken);
            return row;
        }, token);

    /// <summary>Scans bounded host pages in a consistent transaction, retaining only the requested matching page.</summary>
    /// <param name="offset">Number of matching records to skip.</param>
    /// <param name="limit">Page size from one through two hundred.</param>
    /// <param name="search">Optional manufacturer or model substring, at most 256 characters.</param>
    /// <param name="token">Cancels metadata scanning.</param>
    /// <returns>The requested source-free page and total match count, newest first with stable host-key ties.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The page or search exceeds supported bounds.</exception>
    public Task<ProfilePage> PageAsync(int offset, int limit, string? search, CancellationToken token)
    {
        if (offset < 0 || limit is < 1 or > 200 || search?.Length > 256)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), Resources.InvalidPage);
        }
        search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        return atomic.RunAsync(async (_, cancellationToken) =>
        {
            var total = 0;
            var page = new List<ProfileSubmission>(limit);
            await ScanAsync(operation =>
            {
                var row = GXProfileSubmission.FromOperation(operation);
                if (search == null || row.Manufacturer.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || row.Model.Contains(search, StringComparison.OrdinalIgnoreCase))
                {
                    if (total >= offset && page.Count < limit)
                    {
                        page.Add(row.ToSubmission(false));
                    }
                    total++;
                }
            }, cancellationToken);
            return new ProfilePage(page, total);
        }, token);
    }

    /// <summary>Initializes only the host-owned operation schema before entering an atomic operation.</summary>
    /// <param name="token">Cancels host initialization.</param>
    /// <returns>Completes when operation storage is ready.</returns>
    public Task InitializeAsync(CancellationToken token) => storage.InitializeAsync(token);

    /// <summary>Reads a submission with the internal moderation inbox ownership scope.</summary>
    /// <param name="id">Submission identity.</param>
    /// <param name="token">Cancels host storage access.</param>
    /// <returns>The versioned operation including its expected concurrency stamp.</returns>
    /// <exception cref="FileNotFoundException">The submission is absent.</exception>
    private async Task<GXModuleOperation> ReadOperationAsync(Guid id, CancellationToken token)
        => await storage.ReadOperationAsync(GXDeviceProfilesModule.ModuleIdentifier, "submission", id.ToString("N"), InboxOwner, token)
            ?? throw new FileNotFoundException(Resources.SubmissionNotFound);

    /// <summary>Enumerates metadata in host ordering using pages of at most two hundred operations.</summary>
    /// <param name="visit">Processes one operation without retaining previous batches.</param>
    /// <param name="token">Cancels host storage queries.</param>
    /// <returns>Completes after the last operation has been processed.</returns>
    private async Task ScanAsync(Action<GXModuleOperation> visit, CancellationToken token)
    {
        for (var offset = 0; ; offset += 200)
        {
            var batch = await storage.ListOperationsAsync(GXDeviceProfilesModule.ModuleIdentifier, "submission", InboxOwner, offset, 200, token);
            foreach (var operation in batch)
            {
                token.ThrowIfCancellationRequested();
                visit(operation);
            }
            if (batch.Count < 200)
            {
                return;
            }
        }
    }
}
