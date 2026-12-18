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
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Data.Common;
using System.Globalization;
using Gurux.DLMS.AMI.Module;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Handles anonymous submission receipts and policy-protected profile review/publication requests.</summary>
public static class ProfileEndpoints
{

    /// <summary>Maximum UTF-8 bytes accepted in a profile-submission JSON request.</summary>
    public const int MaxRequestBytes = 8 * 1024 * 1024;

    /// <summary>Web JSON conventions and depth limit for module request and response bodies.</summary>
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { MaxDepth = 32 };

    /// <summary>Bounds concurrent public uploads before source parsing and remote duplicate checks.</summary>
    private static readonly SemaphoreSlim _uploadSlots = new(2);


    /// <summary>Sanitizes and validates a public submission before persisting its receipt and review record.</summary>
    /// <param name="request">Host request with module services, importer and client connection information.</param>
    /// <param name="token">Cancels validation, remote checks and persistence.</param>
    /// <returns>A task completing after the acceptance receipt or mapped error is written.</returns>
    public static Task SubmitAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async () =>
    {
        var http = request.HttpContext;
        var limiter = request.Module.Services.GetRequiredService<SubmissionRateLimiter>();
        if (!limiter.TryAcquire(http.Connection.RemoteIpAddress?.ToString() ?? "unknown"))
        {
            http.Response.Headers["Retry-After"] = "3600";
            await ReplyAsync(http, new { error = "Submission rate limit reached. Try again later." }, token, 429);
            return;
        }
        if (!await _uploadSlots.WaitAsync(0, token))
        {
            await ReplyAsync(http, new { error = "The receiver is busy. Try again later." }, token, 429);
            return;
        }
        try
        {
            var data = await ReadAsync<ProfileSubmissionRequest>(http.Request, MaxRequestBytes, token);
            var validateImport = request.Module.HostServices.GetKeyedService<Action<string>>(ProfileValidator.ImportValidationServiceKey);
            if (validateImport == null)
            {
                await ReplyAsync(http, new { error = "The AMI host does not support device template import validation. Update AMI before submitting profiles." }, token, 503);
                return;
            }
            var clean = ProfileValidator.Validate(data, validateImport);
            try
            {
                if (await request.Module.Services.GetRequiredService<GitHubProfilePublisher>().IsAlreadyPublishedAsync(clean, validateImport, token))
                {
                    await ReplyAsync(http, new { code = "profile_already_exists", error = "An identical device profile already exists in GitHub at " + clean.RepositoryPath + "." }, token, 409);
                    return;
                }
            }
            catch (Exception error) when (error is HttpRequestException or JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                http.Response.Headers["Retry-After"] = "30";
                await ReplyAsync(http, new { error = "The existing GitHub profile could not be checked. Try again later." }, token, 503);
                return;
            }
            var trackingToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trackingToken)));
            var item = await Inbox(request).SubmitAsync(clean, token, hash);
            await ReplyAsync(http, new ProfileReceipt(item.Id, "Pending", trackingToken), token, 202);
        }
        finally { _uploadSlots.Release(); }
    }, token);

    /// <summary>Returns minimal receipt status only when the caller presents the matching secret token.</summary>
    /// <param name="request">Request containing receipt credentials.</param>
    /// <param name="token">Cancels state reading and response writing.</param>
    /// <returns>A task completing after public status or an indistinguishable not-found response.</returns>
    public static Task StatusAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async () =>
    {
        var data = await ReadAsync<ProfileStatusRequest>(request.HttpContext.Request, 8192, token);
        var status = await Inbox(request).GetStatusAsync(data, token);
        if (status == null)
        {
            await ReplyAsync(request.HttpContext, new { error = "Submission not found." }, token, 404);
            return;
        }
        await ReplyAsync(request.HttpContext, status, token);
    }, token);

    private static ProfileSubmission Public(ProfileSubmission item) => item with { TrackingTokenHash = null };

    /// <summary>Lists private review metadata without GXC payloads or receipt credential hashes.</summary>
    /// <param name="request">Authorized module-review request.</param>
    /// <param name="token">Cancels state reading and response writing.</param>
    /// <returns>A task completing after the metadata list is written.</returns>
    public static Task ListAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async () =>
    {
        var query = request.HttpContext.Request.Query;
        var offset = query.ContainsKey("offset") ? ParsePageNumber(query["offset"].ToString()) : 0;
        var limit = query.ContainsKey("limit") ? ParsePageNumber(query["limit"].ToString()) : 50;
        if (offset < 0 || limit is < 1 or > 200 || query["search"].ToString().Length > 256)
        {
            throw new ProfileValidationException(Properties.Resources.InvalidPage);
        }
        var page = await Inbox(request).PageAsync(offset, limit, query["search"].ToString(), token);
        request.HttpContext.Response.Headers["X-Total-Count"] = page.TotalCount.ToString(CultureInfo.InvariantCulture);
        await ReplyAsync(request.HttpContext, page.Items, token);
    }, token);

    /// <summary>Parses invariant nonnegative paging input without accepting culture-specific separators.</summary>
    /// <param name="value">Offset or limit query value.</param>
    /// <returns>The supplied integer.</returns>
    /// <exception cref="ProfileValidationException">The value is not a valid invariant integer.</exception>
    private static int ParsePageNumber(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result)
        ? result : throw new ProfileValidationException(Properties.Resources.InvalidPage);

    /// <summary>Returns one sanitized source and review record without its private receipt hash.</summary>
    /// <param name="request">Authorized request with a submission identity in its route.</param>
    /// <param name="token">Cancels state reading and response writing.</param>
    /// <returns>A task completing after the record or not-found error is written.</returns>
    public static Task GetAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async () =>
    {
        await ReplyAsync(request.HttpContext, Public(await Inbox(request).GetAsync(Id(request), token)), token);
    }, token);

    /// <summary>Persists an authenticated approval or rejection against the latest pending submission.</summary>
    /// <param name="request">Authorized request with reviewer identity and review input.</param>
    /// <param name="token">Cancels input reading and persistence.</param>
    /// <returns>A task completing after the committed review or mapped error is written.</returns>
    public static Task ReviewAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async () =>
    {
        var decision = await ReadAsync<ProfileReviewRequest>(request.HttpContext.Request, 8192, token);
        var user = request.HttpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? request.HttpContext.User.Identity?.Name;
        if (string.IsNullOrWhiteSpace(user))
        {
            await ReplyAsync(request.HttpContext, new { error = "A named authenticated reviewer is required." }, token, 403);
            return;
        }
        var item = await Inbox(request).ReviewAsync(Id(request), decision.Approve, user, decision.Note, token);
        await ReplyAsync(request.HttpContext, Public(item), token);
    }, token);

    /// <summary>Claims and publishes an approved submission, preserving retryable remote failures.</summary>
    /// <param name="request">Authorized request identifying the approved submission.</param>
    /// <param name="token">Cancels publication and response writing.</param>
    /// <returns>A task completing after the publication outcome is written.</returns>
    public static Task PublishAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async () =>
    {
        var item = await Inbox(request).PublishAsync(Id(request), request.Module.Services.GetRequiredService<GitHubProfilePublisher>(), token);
        await ReplyAsync(request.HttpContext, Public(item), token, item.PublicationError is null ? 200 : 502);
    }, token);

    private static ProfileInbox Inbox(AmiModuleRequest request) => request.Module.Services.GetRequiredService<ProfileInbox>();
    private static Guid Id(AmiModuleRequest request)
    {
        var parts = request.HttpContext.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (parts.Length < 5 || !Guid.TryParse(parts[4], out var id))
        {
            throw new ProfileValidationException("Invalid submission identifier.");
        }
        return id;
    }
    private static async Task<T> ReadAsync<T>(HttpRequest request, int limit, CancellationToken token)
    {
        if (request.ContentType?.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase) != true)
        {
            throw new ProfileValidationException("Use application/json.");
        }
        if (request.ContentLength > limit) { throw new SubmissionTooLargeException(); }
        using var buffer = new MemoryStream();
        var bytes = new byte[16384];
        while (true)
        {
            var count = await request.Body.ReadAsync(bytes, token);
            if (count == 0) { break; }
            if (buffer.Length + count > limit) { throw new SubmissionTooLargeException(); }
            await buffer.WriteAsync(bytes.AsMemory(0, count), token);
        }
        return JsonSerializer.Deserialize<T>(buffer.ToArray(), _json) ?? throw new ProfileValidationException("A request body is required.");
    }
    private static async Task HandleAsync(AmiModuleRequest request, Func<Task> action, CancellationToken token)
    {
        try { await action(); }
        catch (SubmissionTooLargeException) { await ReplyAsync(request.HttpContext, new { error = "Request body is too large." }, token, 413); }
        catch (JsonException) { await ReplyAsync(request.HttpContext, new { error = "Invalid JSON request." }, token, 400); }
        catch (ProfileValidationException ex) { await ReplyAsync(request.HttpContext, new { error = ex.Message }, token, 400); }
        catch (FileNotFoundException) { await ReplyAsync(request.HttpContext, new { error = "Submission not found." }, token, 404); }
        catch (InvalidOperationException ex) { await ReplyAsync(request.HttpContext, new { error = ex.Message }, token, 409); }
        catch (DbException) { await ReplyAsync(request.HttpContext, new { error = Properties.Resources.StorageUnavailable }, token, 503); }
        catch (Gurux.Service.Orm.GXDatabaseException) { await ReplyAsync(request.HttpContext, new { error = Properties.Resources.StorageUnavailable }, token, 503); }
        catch (IOException) { await ReplyAsync(request.HttpContext, new { error = Properties.Resources.StorageUnavailable }, token, 503); }
        catch (UnauthorizedAccessException) { await ReplyAsync(request.HttpContext, new { error = Properties.Resources.StorageUnavailable }, token, 503); }
        catch (InvalidDataException) { await ReplyAsync(request.HttpContext, new { error = Properties.Resources.StorageUnavailable }, token, 503); }
    }
    private static Task ReplyAsync<T>(HttpContext context, T value, CancellationToken token, int status = 200)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        return context.Response.WriteAsync(JsonSerializer.Serialize(value, _json), token);
    }

    /// <summary>Signals that an incoming JSON body exceeded its streamed byte limit.</summary>
    private sealed class SubmissionTooLargeException : Exception;
}
