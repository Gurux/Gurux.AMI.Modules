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

using System.Security.Claims;
using Gurux.DLMS.AMI.Services;
using Gurux.DLMS.AMI.Services.Database;
using Gurux.DLMS.AMI.Shared.DIs;
using Gurux.DLMS.AMI.Shared.DTOs.Device;
using Gurux.DLMS.AMI.Shared.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
namespace Gurux.AMI.Device.Importer.Import;

/// <summary>Owns importer lookups, transaction composition and durable receipts through public host services.</summary>
internal static class GXDeviceImporterServices
{

    /// <summary>Attributes only importer device mutations while preserving existing event sources.</summary>
    private static readonly GXAmiAtomicOperationOptions _notifications = new()
    {
        NotificationSource = "Gurux.AMI.Device.Importer", NotificationTypes = ["device.add", "device.edit"]
    };

    /// <summary>Resolves a consistent authorized preview using the shared host connection.</summary>
    /// <param name="services">Authenticated host request scope.</param>
    /// <param name="batch">Transient batch whose matching IDs may be resolved.</param>
    /// <param name="user">Authenticated initiating account.</param>
    /// <param name="token">Cancels validation and name lookup.</param>
    /// <returns>The secret-free create or update plan.</returns>
    internal static Task<DeviceImportPreviewRow[]> PrepareAsync(IServiceProvider services, DeviceImportBatch batch, ClaimsPrincipal user, CancellationToken token)
        => services.GetRequiredService<IGXAmiAtomicOperation>().RunAsync(async (local, cancellationToken) =>
        {
            await DeviceImportWriter.PrepareAsync(batch, local.GetRequiredService<IDeviceRepository>(),
                local.GetRequiredService<IAuthorizationService>(), user, cancellationToken,
                (names, lookupToken) => LookupAsync(local, names, lookupToken));
            return batch.Devices.Select(device => new DeviceImportPreviewRow
            {
                Name = device.Name!, Id = device.Id, Update = device.Id != Guid.Empty
            }).ToArray();
        }, token);

    /// <summary>Commits a batch and its shared preview outcome together, accepting currently authorized identical retries.</summary>
    /// <param name="services">Authenticated host request scope.</param>
    /// <param name="sessions">Owner-scoped shared preview and result store.</param>
    /// <param name="batch">Unchanged transient request with its preview token.</param>
    /// <param name="user">Current initiating account.</param>
    /// <param name="owner">Stable authenticated owner identifier.</param>
    /// <param name="token">Cancels schema preparation, authorization and transaction work.</param>
    /// <param name="storageInitialized">Whether storage was initialized before the current outer transaction.</param>
    /// <returns>Committed device IDs in request order.</returns>
    internal static async Task<IEnumerable<Guid>> ExecuteAsync(IServiceProvider services, DeviceImportSessions sessions,
        DeviceImportBatch batch, ClaimsPrincipal user, string owner, CancellationToken token, bool storageInitialized = false)
    {
        await AuthorizeAsync(services, user, batch, token);
        return await sessions.ExecuteAsync(owner, batch, async (local, expected, cancellationToken) =>
            (await DeviceImportWriter.WriteConfirmedAsync(batch, local.GetRequiredService<IDeviceRepository>(),
                local.GetRequiredService<IAuthorizationService>(), user, cancellationToken, expected,
                (names, lookupToken) => LookupAsync(local, names, lookupToken))).ToArray(),
            (local, ids, cancellationToken) => AuthorizeReceiptAsync(local, user, batch, ids, cancellationToken),
            _notifications, token, storageInitialized);
    }

    /// <summary>Finds candidate IDs by name, then filters every result through the authorized public repository.</summary>
    /// <param name="services">Current authenticated host transaction scope.</param>
    /// <param name="names">At most 1000 distinct exact device names.</param>
    /// <param name="token">Cancels candidate and permission-filtered queries.</param>
    /// <returns>Accessible exact-name matches, retaining ambiguity for preview validation.</returns>
    private static async Task<GXDevice[]> LookupAsync(IServiceProvider services, string[] names, CancellationToken token)
    {
        if (names.Length is < 1 or > 1000)
        {
            throw new ArgumentException(Properties.Resources.ImportBatchMustContain1To1000Devices);
        }
        await using var database = services.GetRequiredService<IGXDatabase>();
        var candidates = await database.SelectAsync<GXDevice>(device => device.Id,
            device => names.Contains(device.Name) && device.Removed == null, token);
        var requested = names.ToHashSet(StringComparer.Ordinal);
        var result = new List<GXDevice>();
        foreach (var chunk in candidates.Select(device => device.Id).Distinct().Chunk(500))
        {
            var matches = await services.GetRequiredService<IDeviceRepository>().ListAsync(new ListDevices
            {
                Included = chunk, Count = 0
            }, null, token);
            result.AddRange(matches.Where(device => device.Removed == null && requested.Contains(device.Name!)));
        }
        return result.ToArray();
    }

    /// <summary>Rechecks current import and update policies before returning a cached outcome.</summary>
    /// <param name="services">Current authenticated host scope.</param>
    /// <param name="user">Current requesting principal.</param>
    /// <param name="batch">Original update mode and supplied device identities.</param>
    /// <param name="token">Cancels authorization before database access.</param>
    /// <returns>Completes once required current policies are granted.</returns>
    /// <exception cref="UnauthorizedAccessException">Current grants no longer permit this import.</exception>
    internal static async Task AuthorizeAsync(IServiceProvider services, ClaimsPrincipal user, DeviceImportBatch batch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        if (!(await authorization.AuthorizeAsync(user, null, "device.add")).Succeeded
            || !(await authorization.AuthorizeAsync(user, null, "device.view")).Succeeded)
        {
            throw new UnauthorizedAccessException(Properties.Resources.ResourceManager.GetString("ImportRequiresAddAndView")
                ?? Properties.Resources.DeviceImportFailed);
        }
        if ((batch.UpdateExistingDevices || batch.Devices.Any(device => device.Id != Guid.Empty))
            && !(await authorization.AuthorizeAsync(user, null, "device.edit")).Succeeded)
        {
            throw new UnauthorizedAccessException(Properties.Resources.UpdatingExistingDevicesRequiresDeviceEditAndDeviceViewAccess);
        }
        token.ThrowIfCancellationRequested();
    }

    /// <summary>Checks every committed identifier remains visible to the requesting account.</summary>
    /// <param name="services">Current authenticated host scope.</param>
    /// <param name="user">Current requesting principal.</param>
    /// <param name="batch">Original import intent.</param>
    /// <param name="ids">Committed device identifiers.</param>
    /// <param name="token">Cancels current access checks.</param>
    /// <returns>Completes once the full receipt can be returned without exposing inaccessible identifiers.</returns>
    /// <exception cref="UnauthorizedAccessException">At least one device or required policy is no longer accessible.</exception>
    private static async Task AuthorizeReceiptAsync(IServiceProvider services, ClaimsPrincipal user, DeviceImportBatch batch, Guid[] ids, CancellationToken token)
    {
        await AuthorizeAsync(services, user, batch, token);
        var visible = new HashSet<Guid>();
        foreach (var chunk in ids.Distinct().Chunk(500))
        {
            foreach (var device in await services.GetRequiredService<IDeviceRepository>().ListAsync(new ListDevices { Included = chunk, Count = 0 }, null, token))
            {
                if (device.Removed == null)
                {
                    visible.Add(device.Id);
                }
            }
        }
        if (ids.Any(id => !visible.Contains(id)))
        {
            throw new UnauthorizedAccessException(Properties.Resources.TheExpectedDeviceIsNoLongerAccessibleUnderThisName);
        }
    }
}
