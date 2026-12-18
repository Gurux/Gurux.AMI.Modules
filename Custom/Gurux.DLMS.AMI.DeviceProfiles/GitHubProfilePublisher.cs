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
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Globalization;

namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Publishes one approved, sanitized source file on a deterministic PR branch.</summary>
/// <param name="http">Server HTTP transport used for GitHub API requests.</param>
/// <param name="options">Server-owned repository configuration and credentials.</param>
public sealed class GitHubProfilePublisher(HttpClient http, ProfileOptions options)
{
    /// <summary>Checks the target branch before retaining a submission for review.</summary>
    /// <param name="profile">Sanitized profile to compare with the current repository file.</param>
    /// <param name="validateImport">Host importer used to validate normalized repository content.</param>
    /// <param name="token">Cancels remote reads and content validation.</param>
    /// <returns>Whether an equivalent sanitized profile is already published at the destination.</returns>
    public async Task<bool> IsAlreadyPublishedAsync(ValidatedProfile profile, Action<string> validateImport, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var repository = "repos/" + Uri.EscapeDataString(options.Owner) + "/" + Uri.EscapeDataString(options.Repository);
            var existing = await SendAsync(HttpMethod.Get, repository + "/contents/" + EncodePath(profile.RepositoryPath)
                + "?ref=" + Uri.EscapeDataString(options.BaseBranch), null, deadline.Token, true);
            if (existing == null)
            {
                return false;
            }
            var file = existing.Value;
            if (file.ValueKind != JsonValueKind.Object || !file.TryGetProperty("type", out var type) || type.GetString() != "file")
            {
                throw new HttpRequestException("GitHub did not return a regular profile file.");
            }
            var sha = file.GetProperty("sha").GetString();
            if (string.Equals(sha, BlobSha(profile.Gxc), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (file.TryGetProperty("size", out var size) && size.GetInt64() > ProfileValidator.MaxGxcBytes)
            {
                return false;
            }
            if (!file.TryGetProperty("encoding", out var encoding) || encoding.GetString() != "base64")
            {
                if (sha == null || sha.Length != 40 || !sha.All(Uri.IsHexDigit))
                {
                    throw new HttpRequestException("GitHub did not return a valid profile blob identifier.");
                }
                file = (await SendAsync(HttpMethod.Get, repository + "/git/blobs/" + sha, null, deadline.Token))
                    ?? throw new HttpRequestException("GitHub did not return the profile content.");
            }
            if (file.GetProperty("encoding").GetString() != "base64")
            {
                throw new HttpRequestException("GitHub did not return base64 profile content.");
            }
            var content = file.GetProperty("content").GetString() ?? throw new HttpRequestException("GitHub profile content is missing.");
            if (content.Length > ProfileValidator.MaxGxcBytes * 2)
            {
                return false;
            }
            var bytes = Convert.FromBase64String(content);
            if (bytes.Length > ProfileValidator.MaxGxcBytes)
            {
                return false;
            }
            try
            {
                var normalized = ProfileValidator.Validate(new ProfileSubmissionRequest
                {
                    Manufacturer = profile.Manufacturer, Model = profile.Model, Firmware = profile.Firmware,
                    Interface = profile.Interface, Authentication = profile.Authentication, Description = profile.Description,
                    Gxc = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'), AcceptPublication = true
                }, validateImport);
                return string.Equals(normalized.Sha256, profile.Sha256, StringComparison.Ordinal);
            }
            catch (ProfileValidationException)
            {
                // A new valid profile may replace an existing file that AMI cannot import.
                return false;
            }
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new HttpRequestException("Checking the existing GitHub profile timed out.", error);
        }
    }

    private static string BlobSha(string source)
    {
        var bytes = Encoding.UTF8.GetBytes(source);
        var header = Encoding.ASCII.GetBytes("blob " + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\0");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(header);
        hash.AppendData(bytes);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Creates or recovers the deterministic branch and pull request for an approved profile.</summary>
    /// <param name="item">Approved submission with sanitized source and public metadata.</param>
    /// <param name="token">Cancels GitHub operations.</param>
    /// <returns>The created or recovered HTTPS GitHub pull-request URL.</returns>
    /// <exception cref="InvalidOperationException">Approval or server credentials are missing.</exception>
    /// <exception cref="HttpRequestException">GitHub rejects an operation or returns an invalid PR URL.</exception>
    public async Task<string> PublishAsync(ProfileSubmission item, CancellationToken token)
    {
        if (item.State != ProfileSubmissionState.Approved)
        {
            throw new InvalidOperationException("Only approved submissions may be published.");
        }
        if (string.IsNullOrWhiteSpace(options.GitHubToken))
        {
            throw new InvalidOperationException("Configure DeviceProfiles:GitHubToken on the server before publishing.");
        }
        var repository = "repos/" + Uri.EscapeDataString(options.Owner) + "/" + Uri.EscapeDataString(options.Repository);
        var branch = "profile-submissions/" + item.Id.ToString("N");
        var pullQuery = repository + "/pulls?state=all&head=" + Uri.EscapeDataString(options.Owner + ":" + branch)
            + "&base=" + Uri.EscapeDataString(options.BaseBranch);
        var pulls = await SendAsync(HttpMethod.Get, pullQuery, null, token);
        if (pulls is { ValueKind: JsonValueKind.Array } && pulls.Value.GetArrayLength() != 0)
        {
            return PullUrl(pulls.Value[0]);
        }
        var branchRef = await SendAsync(HttpMethod.Get, repository + "/git/ref/heads/" + branch, null, token, true);
        if (branchRef is null)
        {
            var baseRef = await SendAsync(HttpMethod.Get, repository + "/git/ref/heads/" + EncodePath(options.BaseBranch), null, token);
            await SendAsync(HttpMethod.Post, repository + "/git/refs",
                new { @ref = "refs/heads/" + branch, sha = baseRef!.Value.GetProperty("object").GetProperty("sha").GetString() }, token);
        }
        var contentsPath = repository + "/contents/" + EncodePath(item.Profile.RepositoryPath);
        var existing = await SendAsync(HttpMethod.Get, contentsPath + "?ref=" + Uri.EscapeDataString(branch), null, token, true);
        // GitHub omits inline content for files above 1 MiB; the Git blob hash still identifies them.
        var expectedBlob = BlobSha(item.Profile.Gxc);
        var same = existing is not null && existing.Value.TryGetProperty("sha", out var existingSha)
            && string.Equals(existingSha.GetString(), expectedBlob, StringComparison.OrdinalIgnoreCase);
        if (!same)
        {
            await SendAsync(HttpMethod.Put, contentsPath, new
            {
                message = "Add reviewed device profile " + item.Id.ToString("N"),
                content = Convert.ToBase64String(Encoding.UTF8.GetBytes(item.Profile.Gxc)), branch,
                sha = existing?.GetProperty("sha").GetString()
            }, token);
        }
        var pull = await SendAsync(HttpMethod.Post, repository + "/pulls", new
        {
            title = "Device profile: " + item.Profile.Manufacturer + " " + item.Profile.Model + " (" + item.Profile.Authentication + ")",
            head = branch, @base = options.BaseBranch,
            body = "Reviewed anonymous GXC submission `" + item.Id + "`.\n\n"
                + "Source: `" + item.Profile.RepositoryPath + "`\n\n"
                + "The submitter accepted public distribution under CC0. Credentials and meter values were removed before review.\n\n"
                + "Firmware: " + item.Profile.Firmware + "\n\n" + item.Profile.Description
        }, token);
        return PullUrl(pull!.Value);
    }

    private async Task<JsonElement?> SendAsync(HttpMethod method, string path, object? payload, CancellationToken token, bool allowMissing = false)
    {
        using var request = new HttpRequestMessage(method, new Uri("https://api.github.com/" + path));
        if (!string.IsNullOrWhiteSpace(options.GitHubToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.GitHubToken);
        }
        request.Headers.UserAgent.ParseAdd("Gurux-AMI-DeviceProfiles/1.0");
        request.Headers.Accept.ParseAdd(method == HttpMethod.Get && path.Contains("/contents/", StringComparison.Ordinal)
            ? "application/vnd.github.object+json" : "application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        if (payload is not null) { request.Content = JsonContent.Create(payload); }
        using var response = await http.SendAsync(request, token);
        if (allowMissing && response.StatusCode == HttpStatusCode.NotFound) { return null; }
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return json.RootElement.Clone();
    }
    private static string EncodePath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
    private static string PullUrl(JsonElement pull)
    {
        var value = pull.GetProperty("html_url").GetString();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com")
        {
            throw new HttpRequestException("GitHub did not return a valid pull request URL.");
        }
        return uri.AbsoluteUri;
    }
}
