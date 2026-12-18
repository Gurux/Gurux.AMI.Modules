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

using System.Globalization;
using Resources = Gurux.DLMS.AMI.Flag.Properties.Resources;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Gurux.DLMS.AMI.Flag;

/// <summary>Reads the same complete public JSON feed used by the DLMS FLAG directory.</summary>
/// <param name="client">HTTP transport for the fixed public DLMS directory feed.</param>
[UnsupportedOSPlatform("browser")]
public sealed class FlagDirectoryClient(HttpClient client)
{

    /// <summary>Public JSON endpoint consumed by the DLMS FLAG ID directory page.</summary>
    public const string DirectoryUrl = "https://www.dlms.com/srv/FlagIdLoader.php?internal=false&langId=0";

    /// <summary>Maximum accepted response length, including responses without Content-Length.</summary>
    public const int MaximumResponseBytes = 8 * 1024 * 1024;

    /// <summary>Downloads and validates a bounded complete directory with normalized manufacturer identities.</summary>
    /// <param name="token">Cancels the request, body reading and download deadline scope.</param>
    /// <returns>Read-only normalized manufacturer records, including distinct company alternatives.</returns>
    /// <exception cref="InvalidDataException">The directory is empty, partial, oversized or contains invalid fields.</exception>
    /// <exception cref="JsonException">The response body is not complete valid JSON.</exception>
    /// <exception cref="HttpRequestException">The source returns an unsuccessful HTTP status.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels or the 60-second deadline expires.</exception>
    public async Task<IReadOnlyList<FlagManufacturer>> DownloadAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        using var response = await client.GetAsync(DirectoryUrl, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumResponseBytes)
        {
            throw new InvalidDataException(Resources.ResponseTooLarge);
        }
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        var bytes = await ReadBoundedAsync(stream, MaximumResponseBytes, deadline.Token);
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("Items", out var items) || items.ValueKind != JsonValueKind.Array ||
            items.GetArrayLength() is 0 or > 20000)
        {
            throw new InvalidDataException(Resources.MissingManufacturers);
        }
        // This feed's TotalItems/PageSize metadata does not match Items. The public
        // page consumes the entire Items array; reject an explicitly partial feed.
        if (root.TryGetProperty("HasNext", out var next) &&
            !next.ToString().Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(Resources.IncompleteResponse);
        }
        var result = new List<FlagManufacturer>();
        foreach (var item in items.EnumerateArray())
        {
            var flag = NormalizeFlagId(Text(item, "FlagID"));
            var name = Text(item, "Company");
            if (name.Length == 0)
            {
                throw new InvalidDataException(Resources.MissingName);
            }
            result.Add(new()
            {
                Id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(flag + "\n" + NormalizeName(name)))),
                FlagId = flag, Name = name,
                Address1 = Text(item, "Address1"), Address2 = Text(item, "Address2"),
                PostalCode = Text(item, "ZIP"), City = Text(item, "City"),
                CountryRegion = Text(item, "CountryRegion"), Country = Text(item, "Country"),
                Region = Text(item, "Region"), Url = Text(item, "url"), Status = Text(item, "Status")
            });
        }
        return result.AsReadOnly();
    }

    /// <summary>Trims and normalizes the three-letter manufacturer identifier.</summary>
    /// <param name="value">FLAG ID supplied by a source record or client request.</param>
    /// <returns>A three-letter uppercase A-Z identifier.</returns>
    /// <exception cref="InvalidDataException">The supplied identifier is missing or malformed.</exception>
    public static string NormalizeFlagId(string? value)
    {
        var flag = value?.Trim().ToUpperInvariant() ?? "";
        if (flag.Length != 3 || flag.Any(character => character is < 'A' or > 'Z'))
        {
            throw new InvalidDataException(Resources.InvalidFlag);
        }
        return flag;
    }

    /// <summary>Reads a stream while enforcing its actual byte count, without relying on headers.</summary>
    /// <param name="stream">Readable response or request body.</param>
    /// <param name="limit">Maximum permitted number of bytes.</param>
    /// <param name="token">Cancels each asynchronous read and buffer write.</param>
    /// <returns>The complete body when it fits within the limit.</returns>
    /// <exception cref="InvalidDataException">The stream exceeds the limit.</exception>
    internal static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        while (true)
        {
            var count = await stream.ReadAsync(chunk, token);
            if (count == 0)
            {
                return buffer.ToArray();
            }
            if (buffer.Length + count > limit)
            {
                throw new InvalidDataException(Resources.ExceededSize);
            }
            await buffer.WriteAsync(chunk.AsMemory(0, count), token);
        }
    }

    /// <summary>Normalizes company identity for Unicode compatibility, whitespace and casing.</summary>
    /// <param name="value">Nonempty company name supplied by the source, a local edit or an exact-name lookup.</param>
    /// <returns>Stable normalized company name used for manufacturer identities and cached name lookup.</returns>
    internal static string NormalizeName(string value)
        => Regex.Replace(value.Normalize(NormalizationForm.FormKC).Trim(), @"\s+", " ").ToUpperInvariant();

    /// <summary>Reads and trims one optional bounded string field from a manufacturer object.</summary>
    /// <param name="item">Source manufacturer record.</param>
    /// <param name="name">Exact JSON field name expected from the directory feed.</param>
    /// <returns>The trimmed value, or an empty string for missing and null fields.</returns>
    /// <exception cref="InvalidDataException">The record or string field has an unexpected shape or size.</exception>
    private static string Text(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(Resources.InvalidRecord);
        }
        if (!item.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return "";
        }
        if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > 4096)
        {
            throw new InvalidDataException(string.Format(CultureInfo.CurrentCulture, Resources.InvalidField, name));
        }
        return value.GetString()!.Trim();
    }
}
