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

using System.Text.Json;
using Gurux.AMI.Device.Importer.Import;
using System.Security.Claims;
using Gurux.DLMS.AMI.Module;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
namespace Gurux.AMI.Device.Importer;

/// <summary>Handles authenticated HTTP requests for device import previews and writes.</summary>
/// <remarks>Endpoint registration enforces <c>device.add</c> and <c>device.view</c>; repository and policy services are resolved from the HTTP request scope.</remarks>
public static class DeviceImporterEndpoints
{

    /// <summary>Validates and saves one JSON import batch and writes a JSON response containing its device IDs.</summary>
    /// <param name="request">The HTTP context and module serialization options.</param>
    /// <param name="token">A token used to cancel request processing and repository operations.</param>
    /// <returns>A task that completes after the response is written.</returns>
    /// <exception cref="OperationCanceledException">The request was cancelled.</exception>
    /// <remarks>
    /// Returns HTTP 400 for invalid input, HTTP 403 for denied access, HTTP 409 for preview or retry conflicts, HTTP 413 for bodies larger than 16 MiB, and HTTP 500 for unexpected failures.
    /// Error responses use <c>application/problem+json</c>. Unexpected failures are logged without exposing
    /// internal exception details in the response. A valid user-bound preview token is required; identical successful retries return the authorized database receipt.
    /// </remarks>
    public static Task ImportAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, false, token);

    /// <summary>Validates one JSON batch and returns device names, resolved IDs, and create or update indicators without saving data.</summary>
    /// <param name="request">The HTTP context and module serialization options.</param>
    /// <param name="token">A token used to cancel validation, lookups, and response writing.</param>
    /// <returns>A task that completes after the preview response is written.</returns>
    /// <exception cref="OperationCanceledException">The request was cancelled.</exception>
    /// <remarks>
    /// Uses the same validation and error responses as <see cref="ImportAsync"/>.
    /// Issues a user-bound token valid for one hour and retained in host operation storage across restarts. The response excludes device settings and security keys. It does not reserve records or
    /// guarantee the result of a later import; name matches and permissions are checked again on save.
    /// </remarks>
    public static Task PreviewAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, true, token);

    /// <summary>Deserializes and processes a preview or write request and converts failures into problem responses.</summary>
    /// <param name="request">The current HTTP and module context.</param>
    /// <param name="preview">Whether to resolve devices without saving them.</param>
    /// <param name="token">The request processing cancellation token.</param>
    /// <returns>A task that completes when request handling finishes.</returns>
    private static async Task HandleAsync(AmiModuleRequest request, bool preview, CancellationToken token)
    {
        try
        {
            var batch = await DeviceImportRequestReader.ReadAsync(request.HttpContext.Request, request.Module.JsonOptions, token)
                ?? throw new ArgumentException(Properties.Resources.ImportBatchIsRequired);
            DeviceImportWriter.Validate(batch);
            // Keep repository dependencies in the authenticated HTTP request scope.
            var services = request.Module.HostServices;
            var sessions = request.Module.Services.GetRequiredService<DeviceImportSessions>();
            string userId = request.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? request.HttpContext.User.FindFirstValue("sub")
                ?? throw new UnauthorizedAccessException(Properties.Resources.AnAuthenticatedUserIdentifierIsRequired);
            if (preview)
            {
                string fingerprint = DeviceImportSessions.Fingerprint(batch);
                var result = new DeviceImportPreview
                {
                    Devices = await GXDeviceImporterServices.PrepareAsync(services, batch, request.HttpContext.User, token)
                };
                result.PreviewToken = await sessions.CreateAsync(userId, fingerprint, result.Devices, token);
                await request.HttpContext.Response.WriteAsJsonAsync(result, request.Module.JsonOptions, token);
            }
            else
            {
                var ids = await GXDeviceImporterServices.ExecuteAsync(services, sessions, batch,
                    request.HttpContext.User, userId, token);
                await request.HttpContext.Response.WriteAsJsonAsync(new { Ids = ids }, request.Module.JsonOptions, token);
            }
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
                DeviceImportConflictException => StatusCodes.Status409Conflict,
                BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => StatusCodes.Status413PayloadTooLarge,
                JsonException or ArgumentException or BadHttpRequestException => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status500InternalServerError
            };
            if (status == StatusCodes.Status500InternalServerError)
            {
                request.Module.HostServices.GetService<ILogger<DeviceImporterModule>>()?.LogError(error, "Device import request failed.");
            }
            if (request.HttpContext.Response.HasStarted)
            {
                throw;
            }
            request.HttpContext.Response.StatusCode = status;
            await request.HttpContext.Response.WriteAsJsonAsync(new
            {
                title = Properties.Resources.DeviceImportFailed,
                detail = error switch
                {
                    JsonException => Properties.Resources.InvalidImportJSON,
                    ArgumentException or UnauthorizedAccessException or DeviceImportConflictException => error.Message,
                    BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } =>
                        Properties.Resources.ResourceManager.GetString("ImportRequestTooLarge") ?? Properties.Resources.InvalidImportRequest,
                    BadHttpRequestException => Properties.Resources.InvalidImportRequest,
                    _ => Properties.Resources.DeviceImportFailedCheckTheDeviceListBeforeRetrying
                },
                status = request.HttpContext.Response.StatusCode
            }, request.Module.JsonOptions, contentType: "application/problem+json", cancellationToken: token);
        }
    }
}

