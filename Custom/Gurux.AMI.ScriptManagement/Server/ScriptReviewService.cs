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


using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Gurux.DLMS.AMI.Module;
using Microsoft.Extensions.DependencyInjection;
using NuGet.Versioning;
using Resources = Gurux.AMI.ScriptManagement.Properties.Resources;

namespace Gurux.AMI.ScriptManagement.Server;

/// <summary>Coordinates indexed queue metadata, immutable source files and explicit GitHub publication.</summary>
/// <param name="context">Current module operation and durable credential settings.</param>
/// <param name="publisher">Remote catalog and publication service.</param>
/// <param name="cache">Optional shared public catalog cache.</param>
public sealed class ScriptReviewService(AmiModuleContext context, IScriptCatalogPublisher publisher, ScriptCatalogCache? cache = null)
{
    /// <summary>Maximum UTF-8 bytes accepted for one submitted source.</summary>
    public const int MaximumSourceBytes = 65536;

    /// <summary>Default scalable active proposal limit; server storage options may change it.</summary>
    public const int MaximumPending = 100000;

    /// <summary>Compatibility value; host receipt storage does not enforce a global count cap.</summary>
    public const int MaximumReceipts = 1000000;

    /// <summary>Days completed receipt credentials remain available to submitters.</summary>
    public const int ReceiptRetentionDays = 90;

    /// <summary>Strict UTF-8 codec for source and decrypted credential validation.</summary>
    private static readonly UTF8Encoding _utf8 = new(false, true);

    /// <summary>Shared bounded public catalog metadata cache.</summary>
    private readonly ScriptCatalogCache _catalogCache = cache ?? new();

    /// <summary>Per-request repository using host storage and serializable transactions.</summary>
    private ScriptRepository Repository => context.Services.GetRequiredService<ScriptRepository>();

    /// <summary>Private immutable source store used only for selected source operations.</summary>
    private ScriptSourceStore Sources => context.Services.GetRequiredService<ScriptSourceStore>();

    /// <summary>Server-owned source location and active admission limits.</summary>
    private ScriptStorageOptions StorageOptions => context.Services.GetRequiredService<ScriptStorageOptions>();

    /// <summary>Returns the first bounded metadata page visible to the requesting user.</summary>
    /// <param name="userId">Authenticated owner identity, or null.</param>
    /// <param name="administrator">Whether the caller may inspect every pending proposal.</param>
    /// <param name="token">Cancels host initialization and metadata reads.</param>
    /// <returns>Up to fifty source-free active proposals.</returns>
    public async Task<IReadOnlyList<ScriptProposal>> ListAsync(string? userId, bool administrator, CancellationToken token)
        => (await PageAsync(userId, administrator, 0, 50, null, token)).Items;

    /// <summary>Pages and filters active host metadata without reading source files.</summary>
    /// <param name="userId">Authenticated owner identity, or null.</param>
    /// <param name="administrator">Whether all active proposals are visible.</param>
    /// <param name="offset">Zero-based first matching row.</param>
    /// <param name="limit">Page size from one through two hundred.</param>
    /// <param name="search">Optional public metadata substring, at most 256 characters.</param>
    /// <param name="token">Cancels host initialization and metadata queries.</param>
    /// <returns>A source-free metadata page and the total matching count.</returns>
    public async Task<ScriptPage> PageAsync(string? userId, bool administrator, int offset, int limit, string? search, CancellationToken token)
    {
        await EnsureAsync(token);
        return await Repository.PageAsync(userId, administrator, offset, limit, search, token);
    }

    /// <summary>Loads one active proposal source only after applying the same owner boundary as the queue.</summary>
    /// <param name="id">Selected pending proposal identity.</param>
    /// <param name="userId">Authenticated owner identity, or null.</param>
    /// <param name="administrator">Whether the caller may inspect every active proposal.</param>
    /// <param name="token">Cancels metadata and bounded source reading.</param>
    /// <returns>The selected proposal with verified source text.</returns>
    /// <exception cref="FileNotFoundException">The proposal is unavailable or invisible to the caller.</exception>
    public async Task<ScriptProposal> GetAsync(Guid id, string? userId, bool administrator, CancellationToken token)
    {
        await EnsureAsync(token);
        var row = await Repository.ReadAsync(id, token);
        if (row.Status != "Pending" || !administrator && (userId == null || row.SubmittedBy != userId))
        {
            throw new FileNotFoundException(Resources.SubmissionUnavailable);
        }
        var item = row.ToProposal();
        item.Source = await Sources.ReadAsync(id, row.SourceHash, token);
        return item;
    }

    /// <summary>Returns cached published catalog metadata without reading pending queue state.</summary>
    /// <param name="token">Cancels remote catalog retrieval.</param>
    /// <returns>Available public script versions without source files.</returns>
    public Task<IReadOnlyList<ScriptManifest>> GetCatalogAsync(CancellationToken token)
        => _catalogCache.GetAsync(ct => publisher.GetCatalogAsync(new ScriptManagementOptions(), ct), token);

    /// <summary>Validates an incoming source and creates or reuses its active proposal with a new private receipt.</summary>
    /// <param name="input">Untrusted source and public metadata.</param>
    /// <param name="userId">Authenticated owner identity, or null for anonymous submissions.</param>
    /// <param name="userName">Display name captured at acceptance.</param>
    /// <param name="token">Cancels catalog validation, host initialization and persistence.</param>
    /// <returns>The accepted proposal and one-time receipt secret.</returns>
    public async Task<ScriptProposal> SubmitAsync(SubmitScriptRequest input, string? userId, string userName, CancellationToken token)
    {
        Validate(input);
        var catalog = await GetCatalogAsync(token);
        var current = catalog.Where(item => string.Equals(item.Id, input.ScriptId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => NuGetVersion.Parse(item.Version)).FirstOrDefault();
        if (input.BaseVersion == null && current != null)
        {
            throw new ArgumentException(Resources.ScriptAlreadyExists);
        }
        if (input.BaseVersion != null && (current == null || !NuGetVersion.Parse(current.Version).Equals(NuGetVersion.Parse(input.BaseVersion))))
        {
            throw new InvalidOperationException(Resources.PublishedScriptChanged);
        }
        var proposal = new ScriptProposal
        {
            ScriptId = current?.Id ?? input.ScriptId, FileName = input.FileName, Source = input.Source,
            Description = input.Description, Author = input.Author, License = input.License,
            AmiVersionRange = input.AmiVersionRange, BaseVersion = current?.Version,
            SubmittedBy = userId, SubmitterName = userId == null ? Resources.Anonymous : userName[..Math.Min(userName.Length, 200)]
        };
        var trackingToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        await EnsureAsync(token);
        var accepted = await Repository.CreateAsync(proposal, TokenHash(trackingToken), Sources, StorageOptions.MaximumPending, token);
        accepted.Source = input.Source;
        accepted.TrackingToken = trackingToken;
        return accepted;
    }

    /// <summary>Claims the inspected revision, publishes outside a transaction and atomically completes every receipt.</summary>
    /// <param name="request">Proposal identity and expected revision.</param>
    /// <param name="token">Cancels claiming or remote publication.</param>
    /// <returns>The created or recovered catalog publication.</returns>
    public async Task<PublicationResult> ApproveAsync(ReviewScriptRequest request, CancellationToken token)
    {
        var options = await CredentialsAsync();
        await EnsureAsync(token);
        var lease = Guid.NewGuid();
        var claimed = await Repository.ClaimAsync(request, lease, token);
        try
        {
            var proposal = claimed.ToProposal();
            proposal.Source = await Sources.ReadAsync(proposal.Id, claimed.SourceHash, token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, context.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            var result = await publisher.PublishAsync(proposal, options, deadline.Token);
            _catalogCache.Invalidate();
            await Repository.CompleteAsync(request, lease, "Approved", result.Version, context.CancellationToken);
            return result;
        }
        catch
        {
            _catalogCache.Invalidate();
            try
            {
                await Repository.ReleaseAsync(request.Id, lease, context.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                // A stopped process leaves a durable claim that expires before recovery.
            }
            throw;
        }
    }

    /// <summary>Atomically rejects the inspected proposal and completes every matching receipt without publishing.</summary>
    /// <param name="request">Proposal identity and expected revision.</param>
    /// <param name="token">Cancels host initialization and completion before commit.</param>
    /// <returns>A task completing after the active queue and receipt outcomes are updated.</returns>
    public async Task RejectAsync(ReviewScriptRequest request, CancellationToken token)
    {
        await EnsureAsync(token);
        await Repository.CompleteAsync(request, null, "Rejected", null, token);
    }

    /// <summary>Reads one private receipt from its indexed database row without loading source or queue JSON.</summary>
    /// <param name="request">Submission identity and opaque receipt token.</param>
    /// <param name="token">Cancels host initialization and scoped receipt lookup.</param>
    /// <returns>The authorized status, or null for invalid, expired or unknown receipts.</returns>
    public async Task<SubmissionStatusResponse?> GetStatusAsync(SubmissionStatusRequest request, CancellationToken token)
    {
        if (request.Id == Guid.Empty || string.IsNullOrEmpty(request.TrackingToken) || request.TrackingToken.Length != 43)
        {
            return null;
        }
        await EnsureAsync(token);
        return await Repository.GetStatusAsync(request.Id, TokenHash(request.TrackingToken), token);
    }

    /// <summary>Derives the persisted credential hash without retaining the raw receipt secret.</summary>
    /// <param name="token">Opaque receipt secret.</param>
    /// <returns>Uppercase SHA-256 of its UTF-8 bytes.</returns>
    private static string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Initializes host-owned storage before serving durable operations.</summary>
    /// <param name="token">Cancels host-owned storage initialization.</param>
    /// <returns>A task completing after host initialization.</returns>
    private Task EnsureAsync(CancellationToken token)
        => Repository.EnsureSchemaAsync(token);

    /// <summary>Decrypts administrator credentials only for an explicitly authorized approval operation.</summary>
    /// <returns>Server-only plaintext credentials for the remote publisher.</returns>
    /// <exception cref="InvalidOperationException">Credentials are missing, malformed or cannot be decrypted.</exception>
    private async Task<ScriptManagementOptions> CredentialsAsync()
    {
        var stored = context.Settings.Read<ScriptManagementOptions>();
        if (string.IsNullOrWhiteSpace(stored.GitHubToken) || !Regex.IsMatch(stored.GitHubUserName ?? "", "^[A-Za-z0-9][A-Za-z0-9-]{0,38}$"))
        {
            throw new InvalidOperationException(Resources.ConfigureGitHub);
        }
        try
        {
            var crypto = context.HostServices.GetRequiredService<IGXAmiCryptoService>();
            var plainToken = _utf8.GetString(await crypto.DecryptAsync(stored.GitHubToken));
            if (plainToken.Length is < 1 or > 4096 || plainToken.Any(character => character < 33 || character > 126))
            {
                throw new InvalidOperationException(Resources.InvalidGitHubToken);
            }
            return new ScriptManagementOptions { GitHubUserName = stored.GitHubUserName!, GitHubToken = plainToken };
        }
        catch (Exception error) when (error is FormatException or CryptographicException or DecoderFallbackException)
        {
            throw new InvalidOperationException(Resources.CredentialsUnreadable);
        }
    }

    /// <summary>Validates portable identifiers, public metadata, supported versions and strict source byte limits.</summary>
    /// <param name="input">Untrusted proposal input to validate before any persistence.</param>
    /// <exception cref="ArgumentException">A filename, metadata field, version or source is invalid.</exception>
    public static void Validate(SubmitScriptRequest input)
    {
        if (!Regex.IsMatch(input.ScriptId ?? "", "\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,199}\\z") ||
            !Regex.IsMatch(input.FileName ?? "", "\\A[A-Za-z0-9_][A-Za-z0-9_.-]*\\.(cs|csx)\\z", RegexOptions.IgnoreCase) ||
            input.FileName!.Length > 200 || Regex.IsMatch(input.FileName, "\\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\\.", RegexOptions.IgnoreCase))
        {
            throw new ArgumentException(Resources.InvalidScriptIdentifier);
        }
        if (new[] { input.Description, input.Author, input.License, input.AmiVersionRange }.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 4000))
        {
            throw new ArgumentException(Resources.RequiredMetadata);
        }
        if (!VersionRange.TryParse(input.AmiVersionRange, out _) || (input.BaseVersion != null && !NuGetVersion.TryParse(input.BaseVersion, out _)))
        {
            throw new ArgumentException(Resources.InvalidVersionRange);
        }
        try
        {
            if (string.IsNullOrWhiteSpace(input.Source) || input.Source.Contains('\0') || _utf8.GetByteCount(input.Source) > MaximumSourceBytes)
            {
                throw new ArgumentException(Resources.InvalidSource);
            }
        }
        catch (EncoderFallbackException)
        {
            throw new ArgumentException(Resources.InvalidUnicode);
        }
    }
}
