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
using Gurux.DLMS.AMI.Module;
using Resources = Gurux.DLMS.AMI.DeviceProfiles.Properties.Resources;

namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Coordinates per-row AMI metadata and immutable private GXC source files.</summary>
public sealed class ProfileInbox
{
    /// <summary>Current request and module lifetime used for durable publication completion.</summary>
    private readonly AmiModuleContext _context;

    /// <summary>Admission limits and server-owned repository options.</summary>
    private readonly ProfileOptions _options;

    /// <summary>Transactional per-submission metadata store.</summary>
    private readonly ProfileRepository _repository;

    /// <summary>Immutable source files loaded only for individual source operations.</summary>
    private readonly ProfileSourceStore _sources;

    /// <summary>Creates a scoped inbox without reading database or module installation state.</summary>
    /// <param name="context">Current module request context.</param>
    /// <param name="options">Server-owned admission limits.</param>
    /// <param name="repository">Transactional metadata repository.</param>
    /// <param name="sources">Private immutable source store.</param>
    /// <exception cref="InvalidOperationException">The count limit is outside the supported range.</exception>
    public ProfileInbox(AmiModuleContext context, ProfileOptions options, ProfileRepository repository,
        ProfileSourceStore sources)
    {
        if (options.MaxSubmissions is < 1 or > 1000000)
        {
            throw new InvalidOperationException(Resources.InvalidMaxSubmissions);
        }
        _context = context;
        _options = options;
        _repository = repository;
        _sources = sources;
    }

    /// <summary>Checks count and duplicates atomically, persists immutable source, then commits metadata.</summary>
    /// <param name="profile">Sanitized and validated profile.</param>
    /// <param name="token">Cancels source and database work before commit.</param>
    /// <param name="trackingTokenHash">Optional private receipt credential hash.</param>
    /// <returns>The committed pending submission.</returns>
    public async Task<ProfileSubmission> SubmitAsync(ValidatedProfile profile, CancellationToken token, string? trackingTokenHash = null)
    {
        await EnsureAsync(token);
        var item = new ProfileSubmission
        {
            Id = Guid.NewGuid(), SubmittedAt = DateTimeOffset.UtcNow, Profile = profile, TrackingTokenHash = trackingTokenHash
        };
        var row = await _repository.CreateAsync(item, _sources, _options.MaxSubmissions, token);
        return row.ToSubmission() with { Profile = profile };
    }

    /// <summary>Checks a receipt against indexed metadata without loading any GXC file.</summary>
    /// <param name="request">Submission identity and opaque receipt token.</param>
    /// <param name="token">Cancels metadata access.</param>
    /// <returns>Minimal public status, or null for unknown identities and invalid credentials.</returns>
    public async Task<ProfileStatusResponse?> GetStatusAsync(ProfileStatusRequest request, CancellationToken token)
    {
        if (request.Id == Guid.Empty || string.IsNullOrWhiteSpace(request.TrackingToken) || request.TrackingToken.Length > 128)
        {
            return null;
        }
        await EnsureAsync(token);
        GXProfileSubmission item;
        try
        {
            item = await _repository.ReadAsync(request.Id, token);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.TrackingToken)));
        if (item.TrackingTokenHash == null || !CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(item.TrackingTokenHash)))
        {
            return null;
        }
        var status = item.State switch
        {
            ProfileSubmissionState.Published => "Approved",
            ProfileSubmissionState.Rejected => "Rejected",
            _ => "Pending"
        };
        return new(item.Id, status);
    }

    /// <summary>Returns the first bounded metadata page for existing server callers.</summary>
    /// <param name="token">Cancels metadata queries.</param>
    /// <returns>Up to fifty source-free submissions, newest first.</returns>
    public async Task<IReadOnlyList<ProfileSubmission>> ListAsync(CancellationToken token)
        => (await PageAsync(0, 50, null, token)).Items;

    /// <summary>Counts and reads only one page of searchable source-free metadata.</summary>
    /// <param name="offset">Zero-based first matching record.</param>
    /// <param name="limit">Page size from one through two hundred.</param>
    /// <param name="search">Optional manufacturer or model filter, at most 256 characters.</param>
    /// <param name="token">Cancels host initialization or metadata access.</param>
    /// <returns>One metadata page and its total match count.</returns>
    public async Task<ProfilePage> PageAsync(int offset, int limit, string? search, CancellationToken token)
    {
        await EnsureAsync(token);
        return await _repository.PageAsync(offset, limit, search, token);
    }

    /// <summary>Loads one committed metadata row and verifies its immutable source file.</summary>
    /// <param name="id">Persistent submission identity.</param>
    /// <param name="token">Cancels metadata and bounded source reading.</param>
    /// <returns>The complete sanitized submission.</returns>
    /// <exception cref="FileNotFoundException">The submission or its source is missing.</exception>
    public async Task<ProfileSubmission> GetAsync(Guid id, CancellationToken token)
    {
        await EnsureAsync(token);
        return await WithSourceAsync(await _repository.ReadAsync(id, token), token);
    }

    /// <summary>Commits one authenticated review decision against the latest pending database row.</summary>
    /// <param name="id">Pending submission identity.</param>
    /// <param name="approve">Whether to approve instead of reject.</param>
    /// <param name="reviewer">Authenticated reviewer identity.</param>
    /// <param name="note">Optional approval note or mandatory rejection reason, at most 1000 characters.</param>
    /// <param name="token">Cancels source verification and persistence.</param>
    /// <returns>The committed review including its selected source.</returns>
    public async Task<ProfileSubmission> ReviewAsync(Guid id, bool approve, string reviewer, string? note, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(reviewer) || note?.Length > 1000 || !approve && string.IsNullOrWhiteSpace(note))
        {
            throw new ProfileValidationException(Resources.InvalidReview);
        }
        var original = await GetAsync(id, token);
        var row = await _repository.UpdateAsync(id, item =>
        {
            if (item.State != ProfileSubmissionState.Pending)
            {
                throw new InvalidOperationException(Resources.OnlyPending);
            }
            item.State = approve ? ProfileSubmissionState.Approved : ProfileSubmissionState.Rejected;
            item.Reviewer = reviewer;
            item.ReviewNote = note;
            item.ReviewedAt = DateTimeOffset.UtcNow;
            item.ReviewedAtTicks = item.ReviewedAt.Value.UtcTicks;
        }, token);
        return row.ToSubmission() with { Profile = original.Profile };
    }

    /// <summary>Uses a durable per-row lease while performing GitHub I/O outside database transactions.</summary>
    /// <param name="id">Approved submission identity.</param>
    /// <param name="publisher">Deterministic GitHub branch and pull-request publisher.</param>
    /// <param name="token">Cancels claiming or remote publication.</param>
    /// <returns>The committed publication outcome, retaining approval after retryable remote failures.</returns>
    public async Task<ProfileSubmission> PublishAsync(Guid id, GitHubProfilePublisher publisher, CancellationToken token)
    {
        await EnsureAsync(token);
        var leaseId = Guid.NewGuid();
        var claimed = await _repository.UpdateAsync(id, item =>
        {
            if (item.State == ProfileSubmissionState.Published)
            {
                return;
            }
            if (item.State != ProfileSubmissionState.Approved)
            {
                throw new InvalidOperationException(Resources.ApproveBeforePublishing);
            }
            if (item.LeaseId != null && item.LeaseExpiresAt > DateTimeOffset.UtcNow)
            {
                throw new InvalidOperationException(Resources.AlreadyPublishing);
            }
            item.LeaseId = leaseId;
            item.LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        }, token);
        if (claimed.State == ProfileSubmissionState.Published)
        {
            return await WithSourceAsync(claimed, token);
        }
        try
        {
            var submission = await WithSourceAsync(claimed, token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, _context.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            string? url = null;
            string? error = null;
            try
            {
                url = await publisher.PublishAsync(submission, deadline.Token);
            }
            catch (HttpRequestException)
            {
                error = Resources.PublicationFailed;
            }
            var saved = await _repository.UpdateAsync(id, item =>
            {
                if (item.LeaseId != leaseId)
                {
                    throw new InvalidOperationException(Resources.PublicationSuperseded);
                }
                if (error == null)
                {
                    item.State = ProfileSubmissionState.Published;
                    item.PullRequestUrl = url;
                }
                item.PublicationError = error;
                item.LeaseId = null;
                item.LeaseExpiresAt = null;
            }, _context.CancellationToken);
            return saved.ToSubmission() with { Profile = submission.Profile };
        }
        catch
        {
            try
            {
                await _repository.UpdateAsync(id, item =>
                {
                    if (item.LeaseId == leaseId)
                    {
                        item.LeaseId = null;
                        item.LeaseExpiresAt = null;
                    }
                }, _context.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                // A stopped process leaves a durable claim that expires before recovery.
            }
            throw;
        }
    }

    /// <summary>Attaches only the requested source after verifying its recorded hash.</summary>
    /// <param name="row">Stored metadata containing the immutable source identity.</param>
    /// <param name="token">Cancels bounded source reading.</param>
    /// <returns>Complete sanitized submission data.</returns>
    private async Task<ProfileSubmission> WithSourceAsync(GXProfileSubmission row, CancellationToken token)
    {
        var item = row.ToSubmission();
        var source = await _sources.ReadAsync(row.Id, row.SourceHash, token);
        return item with { Profile = item.Profile with { Gxc = source } };
    }

    /// <summary>Initializes host operation storage before serving metadata operations.</summary>
    /// <param name="token">Cancels host schema initialization.</param>
    /// <returns>A task completing when host storage is ready.</returns>
    private Task EnsureAsync(CancellationToken token)
        => _repository.InitializeAsync(token);
}
