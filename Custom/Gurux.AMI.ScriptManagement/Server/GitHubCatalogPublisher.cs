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

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace Gurux.AMI.ScriptManagement;

/// <summary>Publishes reviewed scripts and immutable catalog entries through the GitHub Git database API.</summary>
/// <param name="client">HTTP transport configured by the host for GitHub requests.</param>
public sealed class GitHubCatalogPublisher(HttpClient client) : IScriptCatalogPublisher
{
    private const string Repo = "/repos/Gurux/Gurux.AMI.Catalog";
    private const string IndexPath = "scripts/script-index.json";
    private const int MaximumCatalogFileBytes = 4 * 1024 * 1024;
    private static readonly UTF8Encoding _utf8 = new(false, true);
    private static readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    /// <summary>Reads and validates catalog entries from the current main-branch commit.</summary>
    /// <param name="options">Server-side GitHub connection settings.</param>
    /// <param name="token">Cancels GitHub reads.</param>
    /// <returns>The validated published script manifests.</returns>
    public async Task<IReadOnlyList<ScriptManifest>> GetCatalogAsync(ScriptManagementOptions options, CancellationToken token)
    {
        var index = await Index(await Head(options, token), options, token);
        return Items(index).Select(Manifest).ToList();
    }

    /// <summary>Commits reviewed source and its next catalog version, retrying concurrent branch updates.</summary>
    /// <param name="proposal">Reviewed script source and publication metadata.</param>
    /// <param name="options">GitHub account credentials for publication.</param>
    /// <param name="token">Cancels remote publication work.</param>
    /// <returns>The committed version and commit identity, including an already published result.</returns>
    /// <exception cref="InvalidOperationException">Credentials, source, catalog state or remote responses prevent safe publication.</exception>
    public async Task<PublicationResult> PublishAsync(ScriptProposal proposal, ScriptManagementOptions options, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(options.GitHubToken) || string.IsNullOrWhiteSpace(options.GitHubUserName))
        {
            throw new InvalidOperationException("GitHub credentials are required.");
        }
        Name(proposal.ScriptId);
        FileName(proposal.FileName);
        var source = _utf8.GetBytes(proposal.Source);
        if (source.Length > 65536)
        {
            throw new InvalidOperationException("Script source exceeds 64 KiB.");
        }
        var user = await Send(HttpMethod.Get, "/user", null, options, token);
        if (!string.Equals(user?["login"]?.GetValue<string>(), options.GitHubUserName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("GitHub user name does not match the authenticated account.");
        }
        var hash = Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant();
        for (var attempt = 0; attempt < 3; ++attempt)
        {
            var head = await Head(options, token);
            var index = await Index(head, options, token);
            var items = Items(index);
            var matches = items.Where(n => string.Equals(Manifest(n).Id, proposal.ScriptId, StringComparison.OrdinalIgnoreCase)).ToList();
            var latestNode = matches.OrderByDescending(n => Version(Manifest(n).Version)).FirstOrDefault();
            var latest = latestNode == null ? null : Manifest(latestNode);
            if (latest != null && Regex.IsMatch(latest.Version, "\\A4\\.1\\.\\d+\\.\\d+\\z") && string.Equals(latest.Sha256, hash, StringComparison.OrdinalIgnoreCase) && latest.Size == source.Length && latest.FileName == proposal.FileName && latest.Description == proposal.Description && latest.Author == proposal.Author && latest.License == proposal.License && latest.AmiVersionRange == proposal.AmiVersionRange)
            {
                return new(latest.Version, head, true);
            }
            if (proposal.BaseVersion == null && latest != null)
            {
                throw new InvalidOperationException("The script already exists. Submit an update against its latest version.");
            }
            if (proposal.BaseVersion != null && (latest == null || !Version(proposal.BaseVersion).Equals(Version(latest.Version))))
            {
                throw new InvalidOperationException("The script changed. Review its latest version before publishing.");
            }
            var now = DateTime.UtcNow;
            var month = int.Parse(now.ToString("yyMM", System.Globalization.CultureInfo.InvariantCulture));
            var revision = now.Day * 100 + 1;
            foreach (var item in matches)
            {
                var v = Version(Manifest(item).Version).Version;
                if (v.Major > 4 || (v.Major == 4 && v.Minor > 1) || (v.Major == 4 && v.Minor == 1 && v.Build > month))
                {
                    throw new InvalidOperationException("The catalog contains a newer release series. Check the server clock before publishing.");
                }
                if (v.Major == 4 && v.Minor == 1 && v.Build == month)
                {
                    revision = Math.Max(revision, checked(v.Revision + 1));
                }
            }
            if (revision > 65534) { throw new InvalidOperationException("The monthly script revision range is exhausted."); }
            var next = $"4.1.{month}.{revision}";
            var manifest = latestNode?.DeepClone().AsObject() ?? new JsonObject();
            var current = new ScriptManifest { Id = proposal.ScriptId, Version = next, FileName = proposal.FileName, Description = proposal.Description, Author = proposal.Author, License = proposal.License, AmiVersionRange = proposal.AmiVersionRange, Sha256 = hash, Size = source.Length, Path = $"files/{hash}/{proposal.FileName}" };
            foreach (var property in JsonSerializer.SerializeToNode(current, _json)!.AsObject())
            {
                manifest[property.Key] = property.Value?.DeepClone();
            }
            items.Add(manifest);
            var indexBytes = _utf8.GetBytes(index.ToJsonString(_json) + "\r\n");
            if (indexBytes.Length > MaximumCatalogFileBytes)
            {
                throw new InvalidOperationException("Publication would exceed the catalog's 4 MiB index limit. The existing catalog has not been changed.");
            }
            var commit = await Send(HttpMethod.Get, Repo + "/git/commits/" + head, null, options, token);
            var tree = new JsonArray();
            await Blob(tree, "scripts/" + current.Path!, source, options, token);
            await Blob(tree, IndexPath, indexBytes, options, token);
            var attributes = await File(".gitattributes", head, options, token);
            var existing = attributes == null ? "" : _utf8.GetString(attributes);
            const string rule = "scripts/files/** -text";
            if (!existing.TrimEnd().EndsWith(rule, StringComparison.Ordinal))
            {
                await Blob(tree, ".gitattributes", _utf8.GetBytes(existing + (existing.Length != 0 && !existing.EndsWith('\n') ? "\r\n" : "") + rule + "\r\n"), options, token);
            }
            var newTree = await Send(HttpMethod.Post, Repo + "/git/trees", new { base_tree = commit!["tree"]!["sha"]!.GetValue<string>(), tree }, options, token);
            var newCommit = await Send(HttpMethod.Post, Repo + "/git/commits", new { message = $"Publish script {proposal.ScriptId} {next}", tree = newTree!["sha"]!.GetValue<string>(), parents = new[] { head } }, options, token);
            var sha = newCommit!["sha"]!.GetValue<string>();
            try
            {
                await Send(HttpMethod.Patch, Repo + "/git/refs/heads/main", new { sha, force = false }, options, token);
                return new(next, sha);
            }
            catch (RefConflictException)
            {
                // Re-read the branch instead of overwriting another publisher.
            }
        }
        throw new InvalidOperationException("The catalog changed repeatedly. Retry publication.");
    }

    private static NuGetVersion Version(string value)
    {
        if (!NuGetVersion.TryParse(value, out var result))
        {
            throw new InvalidOperationException("Invalid catalog script version.");
        }
        return result;
    }
    private static void Name(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || !Regex.IsMatch(value, "\\A[A-Za-z0-9][A-Za-z0-9._-]*\\z", RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("Unsafe catalog script name.");
        }
    }
    private static void FileName(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 ||
            !Regex.IsMatch(value, "\\A[A-Za-z0-9_][A-Za-z0-9_.-]*\\.(cs|csx)\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
            Regex.IsMatch(value, "\\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("Unsafe catalog script filename.");
        }
    }
    private static ScriptManifest Manifest(JsonNode? node)
    {
        var m = node?.Deserialize<ScriptManifest>(_json) ?? throw new InvalidOperationException("Invalid catalog entry.");
        Name(m.Id);
        FileName(m.FileName);
        Version(m.Version);
        if (m.SchemaVersion != 1 || m.Size < 1 || m.Size > 4 * 1024 * 1024 || !Regex.IsMatch(m.Sha256, "\\A[a-fA-F0-9]{64}\\z", RegexOptions.CultureInvariant) || m.Path != $"files/{m.Sha256.ToLowerInvariant()}/{m.FileName}")
        {
            throw new InvalidOperationException("Invalid catalog manifest or immutable source path.");
        }
        return m;
    }
    private static JsonArray Items(JsonObject index) => index["items"]?.AsArray() ?? throw new InvalidOperationException("Invalid catalog items.");
    private async Task<JsonObject> Index(string head, ScriptManagementOptions options, CancellationToken token)
    {
        var bytes = await File(IndexPath, head, options, token);
        var index = bytes == null ? new JsonObject { ["schemaVersion"] = 1, ["items"] = new JsonArray() } : JsonNode.Parse(_utf8.GetString(bytes))?.AsObject() ?? throw new InvalidOperationException("Invalid catalog.");
        if (index["schemaVersion"]?.GetValue<int>() != 1)
        {
            throw new InvalidOperationException("Unsupported catalog schema.");
        }
        foreach (var node in Items(index))
        {
            Manifest(node);
        }
        return index;
    }
    private async Task<string> Head(ScriptManagementOptions options, CancellationToken token) => (await Send(HttpMethod.Get, Repo + "/git/ref/heads/main", null, options, token))!["object"]!["sha"]!.GetValue<string>();
    private async Task<byte[]?> File(string path, string head, ScriptManagementOptions options, CancellationToken token)
    {
        var response = await Send(HttpMethod.Get, Repo + "/contents/" + path + "?ref=" + Uri.EscapeDataString(head), null, options, token, true);
        if (response == null)
        {
            return null;
        }
        // GitHub Contents JSON omits Base64 content above 1 MiB. Read that
        // exact immutable blob via the Git database API, never a download URL.
        if (response["encoding"]?.GetValue<string>() == "none")
        {
            var sha = response["sha"]?.GetValue<string>() ?? "";
            if (!Regex.IsMatch(sha, "\\A[a-fA-F0-9]{40}\\z")) { throw new InvalidOperationException("Invalid GitHub file identity."); }
            response = await Send(HttpMethod.Get, Repo + "/git/blobs/" + sha, null, options, token)
                ?? throw new InvalidOperationException("GitHub returned no file content.");
        }
        if (response["encoding"]?.GetValue<string>() != "base64")
        {
            throw new InvalidOperationException("Unsupported GitHub file encoding.");
        }
        var bytes = Convert.FromBase64String(response["content"]!.GetValue<string>());
        if (bytes.Length > MaximumCatalogFileBytes) { throw new InvalidOperationException("The catalog file exceeds 4 MiB."); }
        return bytes;
    }
    private async Task Blob(JsonArray tree, string path, byte[] bytes, ScriptManagementOptions options, CancellationToken token)
    {
        var blob = await Send(HttpMethod.Post, Repo + "/git/blobs", new { content = Convert.ToBase64String(bytes), encoding = "base64" }, options, token);
        tree.Add(new JsonObject { ["path"] = path, ["mode"] = "100644", ["type"] = "blob", ["sha"] = blob!["sha"]!.GetValue<string>() });
    }
    private async Task<JsonNode?> Send(HttpMethod method, string path, object? body, ScriptManagementOptions options, CancellationToken token, bool missingAllowed = false)
    {
        using var request = new HttpRequestMessage(method, "https://api.github.com" + path);
        request.Headers.UserAgent.ParseAdd("Gurux.AMI.ScriptManagement/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrEmpty(options.GitHubToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.GitHubToken);
        }
        if (body != null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.RequestMessage?.RequestUri?.Host != null && response.RequestMessage.RequestUri.Host != "api.github.com")
        {
            throw new InvalidOperationException("Unexpected GitHub redirect.");
        }
        if (missingAllowed && response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        if (!response.IsSuccessStatusCode)
        {
            if (method == HttpMethod.Patch && (response.StatusCode == HttpStatusCode.Conflict || response.StatusCode == HttpStatusCode.UnprocessableEntity))
            {
                throw new RefConflictException();
            }
            throw new InvalidOperationException($"GitHub request failed (HTTP {(int)response.StatusCode}).");
        }
        const int limit = 6 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > limit)
        {
            throw new InvalidOperationException("GitHub response exceeds the size limit.");
        }
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) != 0)
        {
            if (buffer.Length + count > limit)
            {
                throw new InvalidOperationException("GitHub response exceeds the size limit.");
            }
            buffer.Write(chunk, 0, count);
        }
        try
        {
            return JsonNode.Parse(buffer.ToArray());
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("GitHub returned invalid JSON.");
        }
    }
    private sealed class RefConflictException : Exception { }
}
