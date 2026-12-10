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

using Gurux.UI.Components;
using System.Security.Claims;
using System.Text.Json;
using Gurux.DLMS.AMI.Shared.DIs;
using Gurux.DLMS.AMI.Shared.DTOs.Device;
using Gurux.DLMS.AMI.Shared.Rest;
using Microsoft.AspNetCore.Authorization;
namespace Gurux.AMI.Device.Importer;

/// <summary>Validates import batches, resolves accessible devices, and saves them through the host repository.</summary>
public static class DeviceImportWriter
{

    /// <summary>Prepares and saves a single batch using the host's device upsert operation.</summary>
    /// <param name="batch">The batch to validate and save; name matching may assign IDs to its device records.</param>
    /// <param name="repository">The device repository resolved from the authenticated HTTP request scope.</param>
    /// <param name="authorization">The service used to check update and view policies.</param>
    /// <param name="user">The current authenticated user whose policies are evaluated.</param>
    /// <param name="token">A token used to cancel preparation and the repository operation.</param>
    /// <returns>The device IDs returned by the repository.</returns>
    /// <exception cref="ArgumentException">The batch is invalid or name matching is ambiguous or conflicts with a supplied ID.</exception>
    /// <exception cref="UnauthorizedAccessException">Updating devices requires policies the user does not satisfy.</exception>
    /// <exception cref="DeviceImportConflictException">A create would duplicate an accessible name or a previewed device action changed.</exception>
    /// <exception cref="OperationCanceledException">Cancellation has been requested.</exception>
    /// <remarks>
    /// Updates only the name, DLMS settings, wait time, resend count, media type, and media settings. The selected template is used for new devices; existing device templates remain unchanged.
    /// Enables late binding so device objects can be created when read from a meter.
    /// The caller must enforce <c>device.add</c>; the repository remains responsible for resource access and persistence.
    /// This method does not coordinate transactions across batches or roll back previously completed requests.
    /// </remarks>
    public static async Task<IEnumerable<Guid>> WriteAsync(DeviceImportBatch batch, IDeviceRepository repository, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken token)
        => await WriteAsync(batch, repository, authorization, user, token, null);

    /// <summary>Prepares and saves a batch while reporting confirmed device writes.</summary>
    /// <param name="batch">The batch to validate and save.</param>
    /// <param name="repository">The authenticated request's device repository.</param>
    /// <param name="authorization">The service used to check update and view policies.</param>
    /// <param name="user">The current user whose policies are evaluated.</param>
    /// <param name="token">A token used to cancel preparation and persistence.</param>
    /// <param name="progress">An optional observer receiving zero after preparation and the batch size after a successful write.</param>
    /// <returns>The device IDs returned by the repository.</returns>
    /// <exception cref="ArgumentException">The batch is invalid or name matching is ambiguous.</exception>
    /// <exception cref="UnauthorizedAccessException">The user lacks required update or view access.</exception>
    /// <exception cref="DeviceImportConflictException">A create would duplicate an accessible name or a previewed device action changed.</exception>
    /// <exception cref="OperationCanceledException">Cancellation has been requested.</exception>
    /// <remarks>
    /// Uses the same persistence behavior as the overload without a progress observer.
    /// Failed or cancelled writes do not report completion. Progress observers should not throw;
    /// an observer failure propagates even if the repository has already saved the batch.
    /// </remarks>
    public static async Task<IEnumerable<Guid>> WriteAsync(DeviceImportBatch batch, IDeviceRepository repository, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken token, IGXProgress? progress)
        => await WriteCoreAsync(batch, repository, authorization, user, token, progress, null);

    /// <summary>Revalidates a confirmed preview and saves the unchanged device actions.</summary>
    /// <param name="batch">The original batch whose device actions are revalidated before saving.</param>
    /// <param name="repository">The authenticated host scope's device repository.</param>
    /// <param name="authorization">The service evaluating view and update policies.</param>
    /// <param name="user">The authenticated user whose permissions are checked.</param>
    /// <param name="token">Cancels validation, lookups, and persistence.</param>
    /// <param name="expected">The device actions issued with the user-bound preview token.</param>
    /// <param name="lookup">Optional host-provided authorized lookup for all batch names.</param>
    /// <returns>The IDs confirmed by the host repository.</returns>
    /// <exception cref="ArgumentException">The batch is invalid or name matching is ambiguous.</exception>
    /// <exception cref="UnauthorizedAccessException">The user lacks required view or update permissions.</exception>
    /// <exception cref="DeviceImportConflictException">Device actions changed or an accessible duplicate would be created.</exception>
    /// <exception cref="OperationCanceledException">Cancellation has been requested.</exception>
    internal static Task<IEnumerable<Guid>> WriteConfirmedAsync(DeviceImportBatch batch, IDeviceRepository repository,
        IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken token, DeviceImportPreviewRow[] expected,
        Func<string[], CancellationToken, Task<GXDevice[]>>? lookup = null)
        => WriteCoreAsync(batch, repository, authorization, user, token, null, expected, lookup);

    /// <summary>Validates actions, optionally checks the preview plan, and reports a successful batch write.</summary>
    /// <param name="batch">The original batch whose device actions are revalidated before saving.</param>
    /// <param name="repository">The authenticated host scope's device repository.</param>
    /// <param name="authorization">The service evaluating view and update policies.</param>
    /// <param name="user">The authenticated user whose permissions are checked.</param>
    /// <param name="token">Cancels validation, lookups, and persistence.</param>
    /// <param name="progress">An optional observer of batch preparation and completion.</param>
    /// <param name="expected">The required preview actions, or null for a direct write without receipt coordination.</param>
    /// <param name="lookup">Optional host-provided authorized lookup for all batch names.</param>
    /// <returns>The IDs confirmed by the host repository.</returns>
    /// <exception cref="ArgumentException">The batch is invalid or name matching is ambiguous.</exception>
    /// <exception cref="UnauthorizedAccessException">The user lacks required view or update permissions.</exception>
    /// <exception cref="DeviceImportConflictException">Device actions changed or an accessible duplicate would be created.</exception>
    /// <exception cref="OperationCanceledException">Cancellation has been requested.</exception>
    private static async Task<IEnumerable<Guid>> WriteCoreAsync(DeviceImportBatch batch, IDeviceRepository repository,
        IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken token, IGXProgress? progress,
        DeviceImportPreviewRow[]? expected, Func<string[], CancellationToken, Task<GXDevice[]>>? lookup = null)
    {
        await PrepareAsync(batch, repository, authorization, user, token, lookup);
        if (expected != null && (expected.Length != batch.Devices.Length || expected.Where((row, i) =>
            row.Name != batch.Devices[i].Name || row.Id != batch.Devices[i].Id || row.Update != (batch.Devices[i].Id != Guid.Empty)).Any()))
        {
            throw new DeviceImportConflictException(Properties.Resources.DeviceActionsChangedSincePreviewPreviewAgainBeforeImporting);
        }
        using var scope = progress?.ProgressStart(Properties.Resources.ImportingDevices, 0, batch.Devices.Length);
        token.ThrowIfCancellationRequested();
        var ids = await repository.UpsertAsync(batch.Devices, token, columns: device => new { device.Name, device.Settings, device.WaitTime, device.ResendCount, device.MediaType, device.MediaSettings }, lateBinding: true, groups: batch.Groups);
        if (scope != null)
        {
            progress!.ProgressUpdate(scope.Id, batch.Devices.Length, batch.Devices.Length);
        }
        return ids;
    }

    /// <summary>Checks batch and group counts, bounded device fields, distinct names, settings JSON, and group IDs without writing data.</summary>
    /// <param name="batch">The batch to validate.</param>
    /// <exception cref="ArgumentException">The batch or a required field is missing, an input limit is exceeded, settings JSON is invalid, or device names are duplicated.</exception>
    /// <remarks>Enforces host DTO name and media type lengths and checks DLMS security field lengths, but does not verify resource existence or access.</remarks>
    public static void Validate(DeviceImportBatch batch)
    {
        if (batch == null || batch.Devices == null || batch.Devices.Length is < 1 or > DeviceImportLimits.MaxDevices)
        {
            throw new ArgumentException(Properties.Resources.ImportBatchMustContain1To1000Devices);
        }
        if (batch.Groups?.Length > DeviceImportLimits.MaxGroups)
        {
            throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Properties.Resources.ResourceManager.GetString("ImportGroupLimitExceeded") ?? Properties.Resources.InvalidImportRequest,
                DeviceImportLimits.MaxGroups));
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in batch.Devices)
        {
            if (device == null || string.IsNullOrWhiteSpace(device.Name))
            {
                throw new ArgumentException(Properties.Resources.EachDeviceMustHaveAName);
            }
            if (device.Name.Length > DeviceImportLimits.MaxNameCharacters)
            {
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    Properties.Resources.ResourceManager.GetString("ImportDeviceNameTooLong") ?? Properties.Resources.InvalidImportRequest,
                    DeviceImportLimits.MaxNameCharacters));
            }
            if (device.MediaType?.Length > DeviceImportLimits.MaxMediaTypeCharacters)
            {
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    Properties.Resources.ResourceManager.GetString("ImportMediaTypeTooLong") ?? Properties.Resources.InvalidImportRequest,
                    DeviceImportLimits.MaxMediaTypeCharacters));
            }
            if (device.Settings?.Length > DeviceImportLimits.MaxSettingsCharacters)
            {
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    Properties.Resources.ResourceManager.GetString("ImportDeviceSettingsTooLong") ?? Properties.Resources.InvalidImportRequest,
                    DeviceImportLimits.MaxSettingsCharacters));
            }
            if (device.MediaSettings?.Length > DeviceImportLimits.MaxMediaSettingsCharacters)
            {
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    Properties.Resources.ResourceManager.GetString("ImportMediaSettingsTooLong") ?? Properties.Resources.InvalidImportRequest,
                    DeviceImportLimits.MaxMediaSettingsCharacters));
            }
            if (!names.Add(device.Name))
            {
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.DuplicateDeviceName, device.Name));
            }
            if (device.Template == null || device.Template.Id == Guid.Empty)
            {
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.DeviceSelectADeviceTemplate, device.Name));
            }
            try
            {
                if (string.IsNullOrWhiteSpace(device.Settings))
                {
                    throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.DeviceSettingsAreRequired, device.Name));
                }
                var settings = JsonSerializer.Deserialize<GXDLMSSettings>(device.Settings)
                    ?? throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.DeviceSettingsAreRequired, device.Name));
                DeviceImportValidation.ValidateSettings(settings);
            }
            catch (JsonException)
            {
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.DeviceInvalidDeviceSettings, device.Name));
            }
        }
        if (batch.Groups?.Any(g => g == null || g.Id == Guid.Empty) == true)
        {
            throw new ArgumentException(Properties.Resources.EachGroupMustHaveAnExistingGroupID);
        }
    }

    /// <summary>Validates a batch, checks view and update policies, and resolves accessible devices by name without saving them.</summary>
    /// <param name="batch">The batch whose device IDs may be assigned from accessible name matches.</param>
    /// <param name="repository">The request-scoped repository used to list devices accessible to the current user.</param>
    /// <param name="authorization">The service used to evaluate <c>device.edit</c> and <c>device.view</c>.</param>
    /// <param name="user">The user whose policies are evaluated.</param>
    /// <param name="token">A token checked before and after preparation and passed to repository lookups.</param>
    /// <returns>A task that completes when validation and name resolution finish.</returns>
    /// <exception cref="ArgumentException">The batch is invalid, multiple accessible devices match a name, or a supplied ID conflicts with a match.</exception>
    /// <exception cref="UnauthorizedAccessException">The user lacks device.view, or an update requires device.edit access the user does not satisfy.</exception>
    /// <exception cref="DeviceImportConflictException">A create would duplicate an accessible name or a previewed device action changed.</exception>
    /// <exception cref="OperationCanceledException">Cancellation has been requested.</exception>
    /// <remarks>
    /// Name matching is ordinal and case-sensitive. The method mutates matching device IDs in place;
    /// these changes can remain even if a later record fails validation. Preparation does not reserve
    /// records or guarantee that a subsequent save will succeed. The caller must enforce <c>device.add</c>.
    /// </remarks>
    public static async Task PrepareAsync(DeviceImportBatch batch, IDeviceRepository repository, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken token)
        => await PrepareAsync(batch, repository, authorization, user, token, null);

    /// <summary>Validates a batch, checks view and update policies, and resolves accessible devices by name without saving them.</summary>
    /// <param name="batch">The batch whose device IDs may be assigned from accessible name matches.</param>
    /// <param name="repository">The request-scoped repository used to list devices accessible to the current user.</param>
    /// <param name="authorization">The service used to evaluate <c>device.edit</c> and <c>device.view</c>.</param>
    /// <param name="user">The user whose policies are evaluated.</param>
    /// <param name="lookup">Optional authorized batched lookup supplied by the host.</param>
    /// <param name="token">A token checked before and after preparation and passed to repository lookups.</param>
    /// <returns>A task that completes when validation and name resolution finish.</returns>
    /// <exception cref="ArgumentException">The batch is invalid, multiple accessible devices match a name, or a supplied ID conflicts with a match.</exception>
    /// <exception cref="UnauthorizedAccessException">The user lacks device.view, or an update requires device.edit access the user does not satisfy.</exception>
    /// <exception cref="DeviceImportConflictException">A create would duplicate an accessible name or a previewed device action changed.</exception>
    /// <exception cref="OperationCanceledException">Cancellation has been requested.</exception>
    /// <remarks>
    /// Name matching is ordinal and case-sensitive. The method mutates matching device IDs in place;
    /// these changes can remain even if a later record fails validation. Preparation does not reserve
    /// records or guarantee that a subsequent save will succeed. The caller must enforce <c>device.add</c>.
    /// </remarks>
    public static async Task PrepareAsync(DeviceImportBatch batch, IDeviceRepository repository, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken token, Func<string[], CancellationToken, Task<GXDevice[]>>? lookup)
    {
        token.ThrowIfCancellationRequested();
        Validate(batch);

        if (!(await authorization.AuthorizeAsync(user, null, "device.view")).Succeeded)
        {
            throw new UnauthorizedAccessException(Properties.Resources.PreviewingAndImportingDevicesRequiresDeviceViewAccess);
        }

        if (batch.UpdateExistingDevices || batch.Devices.Any(d => d.Id != Guid.Empty))
        {
            if (!(await authorization.AuthorizeAsync(user, null, "device.edit")).Succeeded ||
                !(await authorization.AuthorizeAsync(user, null, "device.view")).Succeeded)
            {
                throw new UnauthorizedAccessException(Properties.Resources.UpdatingExistingDevicesRequiresDeviceEditAndDeviceViewAccess);
            }
        }
        var accessible = lookup == null ? null : (await lookup(batch.Devices.Select(device => device.Name!).ToArray(), token))
            .ToLookup(device => device.Name, StringComparer.Ordinal);
        // Every name is checked, including create-only imports, to reject accidental duplicates.
        foreach (var device in batch.Devices)
        {
            token.ThrowIfCancellationRequested();
            var request = new ListDevices { Filter = new GXDevice { Name = device.Name }, Count = 0 };
            var response = new ListDevicesResponse();
            var matches = accessible == null
                ? (await repository.ListAsync(request, response, token)).Where(d => d.Name == device.Name).ToArray()
                : accessible[device.Name].ToArray();
            if (matches.Length > 1)
            {
                throw new ArgumentException(Properties.Resources.MoreThanOneAccessibleDeviceHasTheRequestedName);
            }

            if (matches.Length == 1)
            {
                if (!batch.UpdateExistingDevices && device.Id == Guid.Empty)
                {
                    throw new DeviceImportConflictException(Properties.Resources.AnAccessibleDeviceAlreadyHasThisNameEnableUpdatingOr);
                }
                if (device.Id != Guid.Empty && device.Id != matches[0].Id)
                {
                    throw new ArgumentException(Properties.Resources.TheDeviceIDDoesNotMatchTheAccessibleDeviceName);
                }
                device.Id = matches[0].Id;
            }
            else if (device.Id != Guid.Empty)
            {
                throw new DeviceImportConflictException(Properties.Resources.TheExpectedDeviceIsNoLongerAccessibleUnderThisName);
            }
        }
        token.ThrowIfCancellationRequested();
    }
}
