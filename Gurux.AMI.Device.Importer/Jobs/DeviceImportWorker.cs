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

using Gurux.DLMS.AMI.Module;
using Gurux.DLMS.AMI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
namespace Gurux.AMI.Device.Importer.Jobs;

/// <summary>Processes the durable queue for exactly the lifetime of the loaded module.</summary>
internal sealed class DeviceImportWorker : BackgroundService
{

    /// <summary>Supplies independent host scopes while the module remains loaded.</summary>
    private readonly IServiceProvider _host;

    /// <summary>Creates a worker from the module lifecycle scope.</summary>
    /// <param name="context">Module lifecycle services; never an individual HTTP request.</param>
    public DeviceImportWorker(AmiModuleContext context)
    {
        _host = context.HostServices;
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int maximum = int.TryParse(Environment.GetEnvironmentVariable("AMI_IMPORTER_IDLE_SECONDS"),
            out int seconds) && seconds is >= 2 and <= 60 ? seconds : 10;
        int idleSeconds = 2;
        while (!stoppingToken.IsCancellationRequested)
        {
            bool processed = false;
            try
            {
                await using var scope = _host.CreateAsyncScope();
                // Resolve the execution contract before claiming work so a missing host service cannot consume jobs.
                _ = scope.ServiceProvider.GetRequiredService<IGXAmiUserExecutionScope>();
                processed = await new DeviceImportJobs(scope.ServiceProvider).ProcessNextAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                _host.GetService<ILogger<DeviceImportWorker>>()?.LogError(error, "Device importer queue processing failed.");
            }
            try
            {
                await Task.Delay(processed ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromSeconds(idleSeconds), stoppingToken);
                idleSeconds = processed ? 2 : Math.Min(maximum, idleSeconds * 2);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
