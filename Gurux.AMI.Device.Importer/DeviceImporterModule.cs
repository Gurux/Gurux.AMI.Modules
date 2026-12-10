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

using Gurux.AMI.Device.Importer.Jobs;
using Gurux.DLMS.AMI.Module;
using Gurux.DLMS.AMI.Services;
using Gurux.DLMS.AMI.Shared.DTOs;
using Gurux.DLMS.AMI.Module.Enums;
using Gurux.DLMS.AMI.Shared.DTOs.Module;
using Gurux.UI.Components;
using Gurux.UI.Components.Help;
using Microsoft.Extensions.DependencyInjection;
namespace Gurux.AMI.Device.Importer;

/// <summary>Registers device import endpoints and views with the AMI host.</summary>
/// <remarks>Uses host-managed policies, repositories and shared operation storage without module-specific tables.</remarks>
public sealed class DeviceImporterModule : GXAmiModuleBase
{

    /// <summary>Loads and caches the SVG asset embedded from the module's assets directory.</summary>
    private static readonly Lazy<string> _icon = new(() =>
    {
        using var stream = typeof(DeviceImporterModule).Assembly.GetManifestResourceStream("Gurux.AMI.Device.Importer.assets.DeviceImporter.svg")
            ?? throw new System.Resources.MissingManifestResourceException();
        using var reader = new System.IO.StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>Releases the client notification handler when this module stops.</summary>
    private IDisposable? _clientNotifications;

    /// <summary>Gets the module identifier used in module endpoint URLs.</summary>
    public override string Id => "Gurux.AMI.Device.Importer";

    /// <summary>Gets the module name displayed by the host.</summary>
    public override string Name => Properties.Resources.DeviceImporter;

    /// <summary>Gets the description displayed in the module catalog.</summary>
    public override string Description => Properties.Resources.ImportMetersFromCSVOrTextUsingADeviceTemplate;

    /// <inheritdoc />
    public override string Icon => _icon.Value;

    /// <summary>Registers import endpoints, contextual help, and the user-facing extension view without a configuration view.</summary>
    /// <param name="builder">The host builder that collects the module's endpoint and view declarations.</param>
    /// <remarks>Endpoints require the existing <c>device.add</c> and <c>device.view</c> policies. The extension view is registered with <c>device.add</c>; the component additionally requires <c>device.view</c>.</remarks>
    public override void Configure(AmiModuleBuilder builder)
    {
        builder.AddHelp<global::Gurux.AMI.Device.Importer.Help.GXDeviceImporterHelpProvider, GXHelpContent>("module.view",
            static (provider, request, token) => provider.GetHelpAsync(
                new GXHelpRequest(request.Topic, request.Version, request.Culture), token));
        builder.Services.AddSingleton<IGXHelpProvider>(services =>
            services.GetRequiredService<global::Gurux.AMI.Device.Importer.Help.GXDeviceImporterHelpProvider>());
        if (!OperatingSystem.IsBrowser())
        {
            builder.Services.AddScoped<Microsoft.Extensions.Hosting.IHostedService, DeviceImportWorker>();
            builder.MapPost("jobs/start", DeviceImportJobEndpoints.StartAsync).RequirePolicy("device.add").RequirePolicy("device.view");
            builder.MapPost("jobs/status", DeviceImportJobEndpoints.StatusAsync).RequirePolicy("device.add").RequirePolicy("device.view");
            builder.MapPost("jobs/list", DeviceImportJobEndpoints.ListAsync).RequirePolicy("device.add").RequirePolicy("device.view");
            builder.MapPost("jobs/cancel", DeviceImportJobEndpoints.CancelAsync).RequirePolicy("device.add").RequirePolicy("device.view");
            builder.Services.AddScoped<DeviceImportSessions>(services =>
            {
                var host = services.GetRequiredService<AmiModuleContext>().HostServices;
                return new DeviceImportSessions(host.GetRequiredService<IGXAmiModuleStorage>(),
                    host.GetRequiredService<IGXAmiAtomicOperation>());
            });
            builder.MapPost("import", DeviceImporterEndpoints.ImportAsync).RequirePolicy("device.add").RequirePolicy("device.view");
            builder.MapPost("preview", DeviceImporterEndpoints.PreviewAsync).RequirePolicy("device.add").RequirePolicy("device.view");
        }
        builder.AddView<DeviceImporterExtension>(AmiViewArea.Extension, "device.add");
    }

    /// <summary>Subscribes to per-recipient client notification batches without accessing installation state.</summary>
    /// <param name="context">Host services and the generation-scoped event hub.</param>
    /// <param name="cancellationToken">Cancels module startup before notification registration.</param>
    /// <returns>A completed task after notification handling has been configured.</returns>
    public override Task StartAsync(AmiModuleContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsBrowser())
        {
            _clientNotifications = context.Events.Subscribe<(string Channel, List<GXTarget> Notifications)>((message, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (message.Channel == "client.notifications")
                {
                    GXTarget[] compact = GXDeviceImportNotifications.ForClient(message.Notifications);
                    message.Notifications.Clear();
                    message.Notifications.AddRange(compact);
                }
                return Task.CompletedTask;
            });
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task StopAsync(AmiModuleContext context, CancellationToken cancellationToken)
    {
        _clientNotifications?.Dispose();
        _clientNotifications = null;
        return Task.CompletedTask;
    }
}
