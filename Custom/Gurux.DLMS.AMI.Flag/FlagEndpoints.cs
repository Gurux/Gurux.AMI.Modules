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

using Resources = Gurux.DLMS.AMI.Flag.Properties.Resources;
using System.Runtime.Versioning;
using System.Text.Json;
using Gurux.DLMS.AMI.Module;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Gurux.DLMS.AMI.Flag;

/// <summary>Registers public manufacturer search and policy-protected lookup, synchronization and administrator operations.</summary>
[UnsupportedOSPlatform("browser")]
public static class FlagEndpoints
{

    /// <summary>Shared web JSON conventions for module endpoint responses.</summary>
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>Maximum accepted JSON body size for administrator default changes.</summary>
    private const int MaximumUpdateBytes = 4096;

    /// <summary>Maximum UTF-8 request size for manufacturer detail edits.</summary>
    private const int MaximumManufacturerBytes = 65536;

    /// <summary>Declares relative routes beneath the host-owned module API prefix.</summary>
    /// <param name="builder">Module builder receiving lookup and administrator endpoints.</param>
    public static void Configure(AmiModuleBuilder builder)
    {
        builder.MapGet("manufacturers/lookup", PublicLookupAsync).AllowAnonymous();
        builder.MapGet("manufacturers/{flagId}", LookupAsync).RequirePolicy("module.view");
        builder.MapGet("manufacturers", ListAsync).RequirePolicy("module.edit");
        builder.MapMethods("manufacturers/refresh", ["POST"], RefreshAsync).RequirePolicy("module.edit");
        builder.MapMethods("manufacturers/{flagId}/default", ["PUT"], SetDefaultAsync).RequirePolicy("module.edit");
        builder.MapMethods("manufacturers/{flagId}/items/{manufacturerId}", ["PUT"], UpdateManufacturerAsync).RequirePolicy("module.edit");
        builder.MapMethods("manufacturers/{flagId}/items/{manufacturerId}", ["DELETE"], RemoveManufacturerAsync).RequirePolicy("module.edit");
    }

    /// <summary>Finds the default manufacturer by FLAG ID or every exact normalized name match without reading persistent state.</summary>
    /// <param name="request">Anonymous lookup request supplying exactly one flagId or name query value.</param>
    /// <param name="token">Cancels response serialization and writing.</param>
    /// <returns>A task completing after a public manufacturer array or an appropriate client error is written.</returns>
    private static Task PublicLookupAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async catalog =>
    {
        var flagIds = request.HttpContext.Request.Query["flagId"];
        var names = request.HttpContext.Request.Query["name"];
        if (flagIds.Count > 1 || names.Count > 1 || (flagIds.Count == 1) == (names.Count == 1))
        {
            throw new ArgumentException(Resources.LookupQueryRequired);
        }
        IReadOnlyList<FlagManufacturer> matches;
        if (flagIds.Count == 1)
        {
            var manufacturer = catalog.Find(flagIds[0] ?? "");
            matches = manufacturer == null ? [] : [manufacturer];
        }
        else
        {
            matches = catalog.FindByName(names[0] ?? "");
        }
        if (matches.Count == 0)
        {
            await ReplyAsync(request, new { error = Resources.LookupNotFound }, token, 404);
            return;
        }
        await ReplyAsync(request, matches, token);
    }, token);

    /// <summary>Validates and persists local edits to an existing active manufacturer.</summary>
    /// <param name="request">Authorized request with route identity and replacement details.</param>
    /// <param name="token">Cancels reading, persistence and response writing.</param>
    /// <returns>A task completing after the committed catalog or validation error is written.</returns>
    private static Task UpdateManufacturerAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async catalog =>
    {
        using var document = await ReadJsonAsync(request, MaximumManufacturerBytes, Resources.ManufacturerTooLarge, token);
        if (document == null)
        {
            return;
        }
        var update = document.RootElement.Deserialize<FlagManufacturer>(_json) ?? throw new ArgumentException(Resources.InvalidRecord);
        await catalog.UpdateManufacturerAsync(request.Module.Settings, FlagId(request), ManufacturerId(request), update, token);
        await ReplyAsync(request, catalog.GetView(), token);
    }, token);

    /// <summary>Persists a tombstone so future downloads cannot restore the removed manufacturer.</summary>
    /// <param name="request">Authorized request containing the manufacturer route identity.</param>
    /// <param name="token">Cancels persistence and response writing.</param>
    /// <returns>A task completing after the filtered committed catalog is written.</returns>
    private static Task RemoveManufacturerAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async catalog =>
    {
        await catalog.RemoveManufacturerAsync(request.Module.Settings, FlagId(request), ManufacturerId(request), token);
        await ReplyAsync(request, catalog.GetView(), token);
    }, token);

    /// <summary>Retrieves the stable source identity supplied by host routing.</summary>
    /// <param name="request">Request matched to a manufacturer mutation route.</param>
    /// <returns>The manufacturer identity, or an empty string when absent.</returns>
    private static string ManufacturerId(AmiModuleRequest request)
        => Convert.ToString(request.HttpContext.Request.RouteValues["manufacturerId"]) ?? "";

    /// <summary>Synchronizes manufacturer data immediately using the scheduled refresh operation.</summary>
    /// <param name="request">Current HTTP request and module context.</param>
    /// <param name="token">Cancels the download, persistence and response writing.</param>
    /// <returns>A task completing after the refreshed catalog or an error response is written.</returns>
    private static Task RefreshAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async catalog =>
    {
        await catalog.RefreshAsync(request.Module.Settings, token);
        await ReplyAsync(request, catalog.GetView(), token);
    }, token);

    /// <summary>Returns one cached default manufacturer or an appropriate client error.</summary>
    /// <param name="request">Current HTTP request and module context.</param>
    /// <param name="token">Cancels response writing.</param>
    /// <returns>A task completing after the lookup response is written.</returns>
    private static Task LookupAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async catalog =>
    {
        var item = catalog.Find(FlagId(request));
        if (item == null)
        {
            await ReplyAsync(request, new { error = Resources.NotFound }, token, 404);
            return;
        }
        await ReplyAsync(request, item, token);
    }, token);

    /// <summary>Returns the complete in-memory administrator projection.</summary>
    /// <param name="request">Authorized module administrator request.</param>
    /// <param name="token">Cancels response writing.</param>
    /// <returns>A task completing after catalog serialization.</returns>
    private static Task ListAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request,
        catalog => ReplyAsync(request, catalog.GetView(), token), token);

    /// <summary>Validates an administrator selection and commits it through the catalog service.</summary>
    /// <param name="request">Authorized request carrying the FLAG ID and selection JSON.</param>
    /// <param name="token">Cancels body reading, persistence and response writing.</param>
    /// <returns>A task completing after the updated administrator view or validation error is written.</returns>
    private static Task SetDefaultAsync(AmiModuleRequest request, CancellationToken token) => HandleAsync(request, async catalog =>
    {
        using var document = await ReadJsonAsync(request, MaximumUpdateBytes, Resources.DefaultTooLarge, token);
        if (document == null)
        {
            return;
        }
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("manufacturerId", out var selection) ||
            selection.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
        {
            throw new ArgumentException(Resources.SupplyManufacturer);
        }
        await catalog.SetDefaultAsync(request.Module.Settings, FlagId(request), selection.GetString(), token);
        await ReplyAsync(request, catalog.GetView(), token);
    }, token);

    /// <summary>Reads a bounded JSON body, mapping media-type and size failures to HTTP responses.</summary>
    /// <param name="request">HTTP request whose stream is read.</param>
    /// <param name="limit">Maximum permitted UTF-8 body size.</param>
    /// <param name="tooLarge">Localized error for an oversized body.</param>
    /// <param name="token">Cancels request reading and error response writing.</param>
    /// <returns>The parsed document owned by the caller, or null after an error response.</returns>
    private static async Task<JsonDocument?> ReadJsonAsync(AmiModuleRequest request, int limit, string tooLarge, CancellationToken token)
    {
        var http = request.HttpContext.Request;
        if (!string.Equals(http.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
        {
            await ReplyAsync(request, new { error = Resources.UseJson }, token, 415);
            return null;
        }
        if (http.ContentLength > limit)
        {
            await ReplyAsync(request, new { error = tooLarge }, token, 413);
            return null;
        }
        byte[] bytes;
        try
        {
            bytes = await FlagDirectoryClient.ReadBoundedAsync(http.Body, limit, token);
        }
        catch (InvalidDataException)
        {
            await ReplyAsync(request, new { error = tooLarge }, token, 413);
            return null;
        }
        return JsonDocument.Parse(bytes);
    }

    /// <summary>Retrieves the route value populated by host endpoint routing.</summary>
    /// <param name="request">Request matched to a manufacturer route.</param>
    /// <returns>The supplied route value, or an empty string for validation when absent.</returns>
    private static string FlagId(AmiModuleRequest request)
        => Convert.ToString(request.HttpContext.Request.RouteValues["flagId"]) ?? "";

    /// <summary>Dispatches a catalog operation and maps validation, download and storage errors to HTTP responses.</summary>
    /// <param name="request">HTTP context and module service scope.</param>
    /// <param name="action">Operation using the shared module catalog.</param>
    /// <param name="token">Request cancellation that must propagate instead of becoming an error response.</param>
    /// <returns>A task completing after the operation or mapped error response.</returns>
    private static async Task HandleAsync(AmiModuleRequest request, Func<FlagCatalog, Task> action, CancellationToken token)
    {
        var catalog = request.Module.Services.GetRequiredService<FlagCatalog>();
        try
        {
            if (!catalog.IsLoaded)
            {
                await ReplyAsync(request, new { error = Resources.NotInitialized }, token, 503);
                return;
            }
            await action(catalog);
        }
        catch (InvalidDataException error)
        {
            await ReplyAsync(request, new { error = error.Message }, token, 400);
        }
        catch (ArgumentException error)
        {
            await ReplyAsync(request, new { error = error.Message }, token, 400);
        }
        catch (JsonException)
        {
            await ReplyAsync(request, new { error = Resources.InvalidJson }, token, 400);
        }
        catch (KeyNotFoundException error)
        {
            await ReplyAsync(request, new { error = error.Message }, token, 404);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OperationCanceledException)
        {
            await ReplyAsync(request, new { error = Resources.StorageUnavailable }, token, 503);
        }
    }

    /// <summary>Writes a web JSON response without permitting stale client caching of defaults.</summary>
    /// <typeparam name="T">Serializable response payload type.</typeparam>
    /// <param name="request">Request whose HTTP response is being written.</param>
    /// <param name="value">Response object to serialize.</param>
    /// <param name="token">Cancels writing the HTTP response.</param>
    /// <param name="status">HTTP status code for the payload.</param>
    /// <returns>A task completing once the serialized payload is written.</returns>
    private static Task ReplyAsync<T>(AmiModuleRequest request, T value, CancellationToken token, int status = 200)
    {
        var response = request.HttpContext.Response;
        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        return response.WriteAsync(JsonSerializer.Serialize(value, _json), token);
    }
}
