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

using Gurux.AMI.Device.Importer.Import;
using System.Security.Claims;
using System.Text.Json;
using Gurux.DLMS.AMI.Module;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
namespace Gurux.AMI.Device.Importer;

/// <summary>Exposes bounded owner-authorized durable import operations through module endpoints.</summary>
public static class DeviceImportJobEndpoints
{

    /// <summary>Accepts a confirmed import and returns HTTP 202 after the durable transaction commits.</summary>
    /// <param name="request">Authenticated module HTTP context.</param>
    /// <param name="token">Cancels acceptance before commit.</param>
    /// <returns>Completes after the acknowledgement or problem response is written.</returns>
    public static Task StartAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, "start", token);

    /// <summary>Returns one owned job and its committed device report.</summary>
    /// <param name="request">Authenticated context with a JobId JSON body.</param>
    /// <param name="token">Cancels the status query.</param>
    /// <returns>Completes after the status response is written.</returns>
    public static Task StatusAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, "status", token);

    /// <summary>Returns the authenticated account's fifty most recent retained jobs.</summary>
    /// <param name="request">Authenticated module HTTP context.</param>
    /// <param name="token">Cancels discovery.</param>
    /// <returns>Completes after the list response is written.</returns>
    public static Task ListAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, "list", token);

    /// <summary>Cancels further batches while preserving previously committed devices and reports.</summary>
    /// <param name="request">Authenticated context with a JobId JSON body.</param>
    /// <param name="token">Cancels cancellation persistence.</param>
    /// <returns>Completes after the persisted status response is written.</returns>
    public static Task CancelAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, "cancel", token);

    /// <summary>Dispatches a bounded operation and converts controlled failures into localized problem responses.</summary>
    /// <param name="request">Authenticated module request.</param>
    /// <param name="action">Server-selected operation name.</param>
    /// <param name="token">Cancels processing.</param>
    /// <returns>Completes after writing the response.</returns>
    private static async Task HandleAsync(AmiModuleRequest request, string action, CancellationToken token)
    {
        try
        {
            var user = request.HttpContext.User;
            string owner = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub")
                ?? throw new UnauthorizedAccessException(Properties.Resources.AnAuthenticatedUserIdentifierIsRequired);
            var jobs = new DeviceImportJobs(request.Module.HostServices);
            object result;
            if (action == "list")
            {
                result = await jobs.ListAsync(owner, token);
            }
            else
            {
                var body = await DeviceImportRequestReader.ReadAsync<DeviceImportJobRequest>(request.HttpContext.Request, request.Module.JsonOptions, token)
                    ?? throw new ArgumentException(Properties.Resources.ImportBatchIsRequired);
                result = action switch
                {
                    "start" => await jobs.EnqueueAsync(user, body, token),
                    "cancel" => await jobs.CancelAsync(owner, body.JobId, token),
                    _ => await jobs.GetAsync(owner, body.JobId, token)
                };
            }
            request.HttpContext.Response.StatusCode = action == "start" ? StatusCodes.Status202Accepted : StatusCodes.Status200OK;
            await request.HttpContext.Response.WriteAsJsonAsync(result, request.Module.JsonOptions, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || request.HttpContext.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            int status = error switch
            {
                UnauthorizedAccessException => StatusCodes.Status403Forbidden,
                KeyNotFoundException => StatusCodes.Status404NotFound,
                DeviceImportConflictException => StatusCodes.Status409Conflict,
                BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => StatusCodes.Status413PayloadTooLarge,
                JsonException or ArgumentException or BadHttpRequestException => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status500InternalServerError
            };
            if (status == StatusCodes.Status500InternalServerError)
            {
                request.Module.HostServices.GetService<ILogger<DeviceImportJobs>>()?.LogError(error, "Device import job request failed.");
            }
            request.HttpContext.Response.StatusCode = status;
            await request.HttpContext.Response.WriteAsJsonAsync(new
            {
                title = Properties.Resources.DeviceImportFailed,
                detail = error is ArgumentException or DeviceImportConflictException or KeyNotFoundException ? error.Message
                    : Properties.Resources.ResourceManager.GetString("BackgroundImportFailed"),
                status
            }, request.Module.JsonOptions, contentType: "application/problem+json", cancellationToken: token);
        }
    }
}
