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

using System.Buffers;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Gurux.AMI.Device.Importer.Import;

/// <summary>Bounds encoded request bytes before allocating deserialized device records.</summary>
internal static class DeviceImportRequestReader
{

    /// <summary>Reads at most the allowed body size and then deserializes a device import batch.</summary>
    /// <param name="request">The request whose declared and actual body sizes are checked.</param>
    /// <param name="options">The module's JSON serialization contract.</param>
    /// <param name="token">Cancels buffering and JSON deserialization.</param>
    /// <returns>The deserialized batch, or null when the JSON body contains null.</returns>
    /// <exception cref="BadHttpRequestException">The declared or streamed body exceeds the allowed size.</exception>
    /// <exception cref="JsonException">The bounded body does not contain a valid batch.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
    /// <remarks>Content length is only a fast rejection check. Actual encoded bytes are counted even when it is absent or inaccurate. The caller retains ownership of the request body.</remarks>
    internal static Task<DeviceImportBatch?> ReadAsync(HttpRequest request, JsonSerializerOptions options, CancellationToken token)
        => ReadAsync<DeviceImportBatch>(request, options, token);

    /// <summary>Reads a bounded JSON request using the existing encoded-byte limit.</summary>
    /// <typeparam name="T">The module request contract.</typeparam>
    /// <param name="request">Request with declared and streamed length checks.</param>
    /// <param name="options">Module JSON options.</param>
    /// <param name="token">Cancels buffering and deserialization.</param>
    /// <returns>The deserialized request, or null for a JSON null body.</returns>
    /// <exception cref="BadHttpRequestException">The body exceeds the allowed size.</exception>
    /// <exception cref="JsonException">The body is invalid JSON.</exception>
    internal static async Task<T?> ReadAsync<T>(HttpRequest request, JsonSerializerOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.ContentLength > DeviceImportLimits.MaxRequestBytes)
        {
            throw BodyTooLarge();
        }
        byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            using var body = new MemoryStream(65536);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int remaining = DeviceImportLimits.MaxRequestBytes - (int)body.Length;
                int count = await request.Body.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining + 1)), token);
                token.ThrowIfCancellationRequested();
                if (count == 0)
                {
                    break;
                }
                if (count > remaining)
                {
                    throw BodyTooLarge();
                }
                body.Write(buffer, 0, count);
            }
            body.Position = 0;
            return await JsonSerializer.DeserializeAsync<T>(body, options, token);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>Creates a localized request rejection without reflecting request content.</summary>
    /// <returns>An HTTP payload-too-large failure for endpoint error mapping.</returns>
    private static BadHttpRequestException BodyTooLarge() => new(
        Properties.Resources.ResourceManager.GetString("ImportRequestTooLarge") ?? Properties.Resources.InvalidImportRequest,
        StatusCodes.Status413PayloadTooLarge);
}
