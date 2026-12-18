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
using System.Text.Json;
using System.Data.Common;
using System.Globalization;
using Gurux.DLMS.AMI.Module;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NuGet.Versioning;

namespace Gurux.AMI.ScriptManagement.Server;

/// <summary>Registers public submission receipts and protected paged review/source/publication operations.</summary>
public static class ScriptEndpoints
{
    /// <summary>Maximum UTF-8 bytes accepted in a streamed submission request.</summary>
    private const int MaximumBodyBytes = 512 * 1024;

    /// <summary>Declares exact relative routes beneath the host-owned module API prefix.</summary>
    /// <param name="builder">Module builder receiving anonymous and authenticated routes.</param>
    public static void Configure(AmiModuleBuilder builder)
    {
        builder.MapGet("submit", (request, token) => HandleAsync(request, token, async service =>
        {
            request.HttpContext.Response.ContentType = "text/html; charset=utf-8";
            request.HttpContext.Response.Headers["Cache-Control"] = "no-store";
            var nonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
            request.HttpContext.Response.Headers["Content-Security-Policy"] = $"default-src 'none'; style-src 'unsafe-inline'; script-src 'nonce-{nonce}'; connect-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";
            await request.HttpContext.Response.WriteAsync(PublicSubmissionForm.Html.Replace("__NONCE__", nonce), token);
        })).AllowAnonymous();
        builder.MapGet("catalog", (request, token) => HandleAsync(request, token, async service =>
        {
            var catalog = await service.GetCatalogAsync(token);
            var latest = catalog.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(s => NuGetVersion.Parse(s.Version)).First()).OrderBy(s => s.Id).ToArray();
            await JsonAsync(request, latest, token);
        })).AllowAnonymous();
        builder.MapPost("submissions", (request, token) => HandleAsync(request, token, async service =>
        {
            var http = request.HttpContext;
            var userId = UserId(http);
            if (userId == null)
            {
                var limiter = request.Module.Services.GetRequiredService<SubmissionRateLimiter>();
                if (!limiter.TryAcquire(http.Connection.RemoteIpAddress?.ToString() ?? "unknown"))
                {
                    http.Response.Headers["Retry-After"] = "900";
                    await ProblemAsync(request, 429, Properties.Resources.TooManySubmissions, token);
                    return;
                }
            }
            var input = await PayloadAsync<SubmitScriptRequest>(request, token);
            var proposal = await service.SubmitAsync(input, userId, http.User.Identity?.Name ?? Properties.Resources.DefaultUser, token);
            http.Response.StatusCode = 201;
            // Public submitters receive a receipt, not queue contents or reviewer state.
            await JsonAsync(request, new { proposal.Id, proposal.Kind, proposal.TrackingToken, message = Properties.Resources.ScriptSubmitted }, token);
        })).AllowAnonymous();
        builder.MapPost("submission-status", (request, token) => HandleAsync(request, token, async service =>
        {
            var status = await service.GetStatusAsync(await PayloadAsync<SubmissionStatusRequest>(request, token), token);
            if (status == null)
            {
                await ProblemAsync(request, 404, Properties.Resources.ReceiptNotFound, token);
                return;
            }
            await JsonAsync(request, status, token);
        })).AllowAnonymous();
        builder.MapGet("submissions", (request, token) => HandleAsync(request, token, async service =>
        {
            var auth = request.Module.HostServices.GetRequiredService<IAuthorizationService>();
            var administrator = (await auth.AuthorizeAsync(request.HttpContext.User, null, "module.edit")).Succeeded;
            var query = request.HttpContext.Request.Query;
            var offset = query.ContainsKey("offset") ? ParseNumber(query["offset"].ToString()) : 0;
            var limit = query.ContainsKey("limit") ? ParseNumber(query["limit"].ToString()) : 50;
            var search = query["search"].ToString();
            if (offset < 0 || limit is < 1 or > 200 || search.Length > 256)
            {
                throw new ArgumentException(Properties.Resources.InvalidPage);
            }
            var page = await service.PageAsync(UserId(request.HttpContext), administrator, offset, limit, search, token);
            request.HttpContext.Response.Headers["X-Total-Count"] = page.TotalCount.ToString(CultureInfo.InvariantCulture);
            await JsonAsync(request, page.Items, token);
        }));
        builder.MapGet("submissions/{id:guid}", (request, token) => HandleAsync(request, token, async service =>
        {
            var auth = request.Module.HostServices.GetRequiredService<IAuthorizationService>();
            var administrator = (await auth.AuthorizeAsync(request.HttpContext.User, null, "module.edit")).Succeeded;
            var value = Convert.ToString(request.HttpContext.Request.RouteValues["id"]);
            if (!Guid.TryParse(value, out var id))
            {
                throw new FileNotFoundException(Properties.Resources.SubmissionUnavailable);
            }
            await JsonAsync(request, await service.GetAsync(id, UserId(request.HttpContext), administrator, token), token);
        }));
        builder.MapPost("approve", (request, token) => HandleAsync(request, token, async service =>
        {
            var review = await PayloadAsync<ReviewScriptRequest>(request, token);
            await JsonAsync(request, await service.ApproveAsync(review, token), token);
        })).RequirePolicy("module.edit");
        builder.MapPost("reject", (request, token) => HandleAsync(request, token, async service =>
        {
            await service.RejectAsync(await PayloadAsync<ReviewScriptRequest>(request, token), token);
            request.HttpContext.Response.StatusCode = 204;
        })).RequirePolicy("module.edit");
    }

    /// <summary>Parses invariant nonnegative query paging values without accepting culture-specific separators.</summary>
    /// <param name="value">Offset or page-size query value.</param>
    /// <returns>The supplied integer.</returns>
    /// <exception cref="ArgumentException">The query value is malformed.</exception>
    private static int ParseNumber(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
        ? parsed : throw new ArgumentException(Properties.Resources.InvalidPage);

    /// <summary>Obtains an authenticated stable owner identity without trusting request payload metadata.</summary>
    /// <param name="http">Host-authenticated HTTP context.</param>
    /// <returns>The name-identifier or subject claim, or null for anonymous callers.</returns>
    private static string? UserId(HttpContext http)
        => http.User.Identity?.IsAuthenticated == true ? http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? http.User.FindFirst("sub")?.Value : null;

    /// <summary>Reads typed web JSON while enforcing the actual streamed request byte limit.</summary>
    /// <typeparam name="T">Expected request payload type.</typeparam>
    /// <param name="request">Host request containing the stream and JSON conventions.</param>
    /// <param name="token">Cancels bounded streaming and deserialization.</param>
    /// <returns>The decoded request payload.</returns>
    private static async Task<T> PayloadAsync<T>(AmiModuleRequest request, CancellationToken token)
    {
        var http = request.HttpContext;
        if (http.Request.ContentType?.Split(';')[0].Trim() != "application/json") { throw new ArgumentException(Properties.Resources.SendJson); }
        if (http.Request.ContentLength > MaximumBodyBytes) { throw new PayloadTooLargeException(); }
        using var content = new MemoryStream();
        var buffer = new byte[8192];
        int length;
        while ((length = await http.Request.Body.ReadAsync(buffer, token)) != 0)
        {
            if (content.Length + length > MaximumBodyBytes) { throw new PayloadTooLargeException(); }
            content.Write(buffer, 0, length);
        }
        return JsonSerializer.Deserialize<T>(content.ToArray(), request.Module.JsonOptions) ?? throw new ArgumentException(Properties.Resources.BodyRequired);
    }

    /// <summary>Maps operation errors without exposing database or private filesystem details.</summary>
    /// <param name="request">Current host request and module scope.</param>
    /// <param name="token">Request cancellation that remains distinct from internal timeouts.</param>
    /// <param name="action">Operation using the scoped review service.</param>
    /// <returns>A task completing after the response or mapped problem document.</returns>
    private static async Task HandleAsync(AmiModuleRequest request, CancellationToken token, Func<ScriptReviewService, Task> action)
    {
        try { await action(request.Module.Services.GetRequiredService<ScriptReviewService>()); }
        catch (PayloadTooLargeException) { await ProblemAsync(request, 413, Properties.Resources.RequestTooLarge, token); }
        catch (JsonException) { await ProblemAsync(request, 400, Properties.Resources.InvalidJson, token); }
        catch (ArgumentException error) { await ProblemAsync(request, 400, error.Message, token); }
        catch (InvalidOperationException error) { await ProblemAsync(request, 409, error.Message, token); }
        catch (HttpRequestException) { await ProblemAsync(request, 502, Properties.Resources.GitHubOperationFailed, token); }
        catch (FileNotFoundException) { await ProblemAsync(request, 404, Properties.Resources.SubmissionUnavailable, token); }
        catch (Exception error) when (error is DbException or Gurux.Service.Orm.GXDatabaseException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            request.Module.HostServices.GetService<ILoggerFactory>()?.CreateLogger("Gurux.AMI.ScriptManagement.Storage")
                .LogError(error, "Script storage request failed: {Method} {Path}", request.HttpContext.Request.Method, request.HttpContext.Request.Path);
            await ProblemAsync(request, 503, Properties.Resources.StorageUnavailable, token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            await ProblemAsync(request, 504, Properties.Resources.OperationTimedOut, token);
        }
    }

    /// <summary>Writes web JSON with caching disabled for private queue and receipt data.</summary>
    /// <param name="request">HTTP response to write.</param>
    /// <param name="value">Payload serialized with the host's web JSON conventions.</param>
    /// <param name="token">Cancels response writing.</param>
    /// <returns>A task completing after the JSON response is written.</returns>
    private static Task JsonAsync(AmiModuleRequest request, object value, CancellationToken token)
    {
        request.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        request.HttpContext.Response.Headers["Cache-Control"] = "no-store";
        return request.HttpContext.Response.WriteAsync(JsonSerializer.Serialize(value, request.Module.JsonOptions), token);
    }

    /// <summary>Writes a structured operation failure using shared response conventions.</summary>
    /// <param name="request">HTTP response to write.</param>
    /// <param name="status">HTTP error status.</param>
    /// <param name="detail">Localized safe explanation.</param>
    /// <param name="token">Cancels response writing.</param>
    /// <returns>A task completing after the problem document is written.</returns>
    private static Task ProblemAsync(AmiModuleRequest request, int status, string detail, CancellationToken token)
    {
        request.HttpContext.Response.StatusCode = status;
        return JsonAsync(request, new { status, title = Properties.Resources.RequestFailed, detail }, token);
    }

    /// <summary>Signals that the incoming request exceeded the actual streamed byte limit.</summary>
    private sealed class PayloadTooLargeException : Exception;
}
