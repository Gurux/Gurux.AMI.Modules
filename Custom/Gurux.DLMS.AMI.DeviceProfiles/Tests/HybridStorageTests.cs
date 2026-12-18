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


using Gurux.DLMS.AMI.Services;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Gurux.DLMS.AMI.DeviceProfiles.Tests;

/// <summary>Checks host metadata contracts, immutable sources, bounded paging and transactional rollback.</summary>
public sealed class HybridStorageTests
{
    /// <summary>Uses only host operation storage even when legacy settings reject access.</summary>
    /// <returns>Completes after submission and review leave module settings untouched.</returns>
    [Fact]
    public async Task InboxNeverAccessesLegacyModuleState()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        host.Settings.FailWrites = true;
        var item = await host.Inbox().SubmitAsync(Profile(), default);
        await host.Inbox().ReviewAsync(item.Id, false, "reviewer", "Rejected", default);
        Assert.Single(await host.Inbox().ListAsync(default));
        Assert.Equal(0, host.Settings.Operations);
    }

    /// <summary>Enforces a shared count quota for two independent submitters before either can write an extra source.</summary>
    /// <returns>A task completing after the winning transaction and rejected competitor are verified.</returns>
    [Fact]
    public async Task ConcurrentSubmissionsCannotExceedTheQuota()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(index => Task.Run(async () =>
        {
            try
            {
                await host.Inbox(new() { MaxSubmissions = 1 }).SubmitAsync(Profile(index.ToString()), default);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        })));
        Assert.Single(results, success => success);
        Assert.Equal(1, (await host.Inbox().PageAsync(0, 50, null, default)).TotalCount);
        Assert.Single(Directory.GetFiles(host.Sources.RootDirectory, "*.gxc"));
    }

    /// <summary>Does not commit metadata when the private source cannot be written.</summary>
    /// <returns>A task completing after a simulated disk failure leaves no submission row.</returns>
    [Fact]
    public async Task SourceWriteFailureLeavesNoMetadataRow()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        await File.WriteAllTextAsync(host.Sources.RootDirectory, "Occupied by a file");
        await Assert.ThrowsAsync<IOException>(() => host.Inbox().SubmitAsync(Profile(), default));
        Assert.Equal(0, (await host.Inbox().PageAsync(0, 50, null, default)).TotalCount);
        Assert.Equal("Occupied by a file", await File.ReadAllTextAsync(host.Sources.RootDirectory));
    }

    /// <summary>Retains the already durable source when an uncertain metadata write fails.</summary>
    /// <returns>A task completing after rollback and safe idempotent source reuse are verified.</returns>
    [Fact]
    public async Task DatabaseInsertFailureDoesNotDeleteDurableSource()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        host.Storage.FailSaves = true;
        await Assert.ThrowsAsync<SqliteException>(() => host.Inbox().SubmitAsync(Profile(), default));
        Assert.Equal(0, (await host.Inbox().PageAsync(0, 50, null, default)).TotalCount);
        var source = Assert.Single(Directory.GetFiles(host.Sources.RootDirectory, "*.gxc"));
        var id = Guid.ParseExact(Path.GetFileNameWithoutExtension(source), "N");
        host.Storage.FailSaves = false;
        var item = new ProfileSubmission { Id = id, SubmittedAt = DateTimeOffset.UtcNow, Profile = Profile() };
        await host.Repository.CreateAsync(item, host.Sources, 500, default);
        Assert.Single(Directory.GetFiles(host.Sources.RootDirectory, "*.gxc"));
        Assert.Equal(item, await host.Inbox().GetAsync(id, default));
    }

    /// <summary>Persists metadata without source payloads and retrieves the source after a new request scope.</summary>
    /// <returns>A task completing after the roundtrip is verified from files and host storage.</returns>
    [Fact]
    public async Task MetadataAndSourceSurviveIndependentConnections()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        var item = await host.Inbox().SubmitAsync(Profile(), default);
        var row = await host.Repository.ReadAsync(item.Id, default);
        Assert.DoesNotContain("private-source", row.MetadataJson);
        Assert.Equal(64, row.SourceHash.Length);
        var restored = await host.Inbox().GetAsync(item.Id, default);
        Assert.Equal(item.SubmittedAt.UtcTicks, restored.SubmittedAt.UtcTicks);
        Assert.Equal(item, restored);
        Assert.Equal("<private-source/>", await File.ReadAllTextAsync(Path.Combine(host.Sources.RootDirectory, item.Id.ToString("N") + ".gxc")));
        Assert.Empty((await host.Inbox().ListAsync(default)).Single().Profile.Gxc);
        Assert.Equal(0, host.Settings.Operations);
    }

    /// <summary>Stores more than the former four-MiB aggregate limit while preserving individual source bounds.</summary>
    /// <returns>A task completing after six MiB of independently stored source is accepted.</returns>
    [Fact]
    public async Task SourceCapacityIsNotLimitedByLegacyModuleJson()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        for (var index = 0; index != 3; ++index)
        {
            await host.Inbox().SubmitAsync(Profile(index.ToString()) with { Gxc = new string('a', 2 * 1024 * 1024) }, default);
        }
        Assert.Equal(3, (await host.Inbox().PageAsync(0, 50, null, default)).TotalCount);
    }

    /// <summary>Pages and filters thousands of metadata rows without reading source files.</summary>
    /// <returns>A task completing after stable host paging and search counts are verified.</returns>
    [Fact]
    public async Task ThousandsOfProfilesUseBoundedHostPages()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        await host.Storage.RunAsync(async (_, token) =>
        {
            for (var index = 0; index != 1100; ++index)
            {
                var submission = new ProfileSubmission
                {
                    Id = Guid.NewGuid(), SubmittedAt = DateTimeOffset.UtcNow.AddSeconds(index), Profile = Profile("item-" + index)
                };
                var row = GXProfileSubmission.FromSubmission(submission, new string('0', 64));
                await host.Storage.SaveOperationAsync(row.ToOperation(), token);
            }
            return true;
        }, default);
        var page = await host.Inbox().PageAsync(1000, 50, null, default);
        Assert.Equal(1100, page.TotalCount);
        Assert.Equal(50, page.Items.Count);
        Assert.All(page.Items, item => Assert.Empty(item.Profile.Gxc));
        var first = await host.Inbox().PageAsync(0, 50, null, default);
        Assert.DoesNotContain(first.Items, item => page.Items.Any(other => other.Id == item.Id));
        Assert.False(Directory.Exists(host.Sources.RootDirectory));
        var filtered = await host.Inbox().PageAsync(0, 50, "Maker", default);
        Assert.Equal(1100, filtered.TotalCount);
        Assert.Contains(host.Storage.Pages, page => page.Offset == 1000);
        Assert.All(host.Storage.Pages, page => Assert.InRange(page.Limit, 1, 200));
        Assert.All(host.Storage.Owners, owner => Assert.Equal("$inbox", owner));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => host.Inbox().PageAsync(0, 201, null, default));
    }

    /// <summary>Commits duplicates and count checks in the same transaction before creating another source file.</summary>
    /// <returns>A task completing after rejected submissions leave only the original row and source.</returns>
    [Fact]
    public async Task DuplicateAndQuotaFailuresDoNotCreateMoreFiles()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        var inbox = host.Inbox(new() { MaxSubmissions = 1 });
        await inbox.SubmitAsync(Profile(), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.SubmitAsync(Profile(), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.SubmitAsync(Profile("different"), default));
        Assert.Single(Directory.GetFiles(host.Sources.RootDirectory, "*.gxc"));
        Assert.Equal(1, (await host.Inbox().PageAsync(0, 50, null, default)).TotalCount);
    }

    /// <summary>Allows only one competing review to change the pending database row.</summary>
    /// <returns>A task completing after both independent transactions have finished.</returns>
    [Fact]
    public async Task CompetingReviewsDoNotOverwriteCommittedDecisions()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        var item = await host.Inbox().SubmitAsync(Profile(), default);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(index => Task.Run(async () =>
        {
            try
            {
                await host.Inbox().ReviewAsync(item.Id, index == 0, "reviewer", "Decision", default);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        })));
        Assert.Single(results, result => result);
    }

    /// <summary>Rolls back provisional metadata when cancellation occurs after the storage save.</summary>
    /// <returns>Completes after the host transaction has discarded metadata but retained its durable source.</returns>
    [Fact]
    public async Task CancellationAfterSaveRollsBackMetadata()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        using var cancellation = new CancellationTokenSource();
        host.Storage.CancelAfterSave = cancellation;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Inbox().SubmitAsync(Profile(), cancellation.Token));
        host.Storage.CancelAfterSave = null;
        Assert.Empty(await host.Inbox().ListAsync(default));
        Assert.Single(Directory.GetFiles(host.Sources.RootDirectory, "*.gxc"));
    }

    /// <summary>Keeps equal-time page boundaries deterministic and filters across multiple host batches.</summary>
    /// <returns>Completes after all matching metadata is counted without reading source files.</returns>
    [Fact]
    public async Task EqualTimestampPagesAndCrossBatchSearchRemainStable()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        var submittedAt = DateTimeOffset.UtcNow;
        await host.Storage.RunAsync(async (_, token) =>
        {
            for (var index = 0; index != 450; ++index)
            {
                var item = new ProfileSubmission
                {
                    Id = Guid.NewGuid(), SubmittedAt = submittedAt,
                    Profile = Profile(index.ToString()) with { Manufacturer = index % 2 == 0 ? "Match" : "Other" }
                };
                await host.Storage.SaveOperationAsync(GXProfileSubmission.FromSubmission(item, new string('A', 64)).ToOperation(), token);
            }
            return true;
        });
        var first = await host.Inbox().PageAsync(0, 200, null, default);
        var second = await host.Inbox().PageAsync(200, 200, null, default);
        var repeated = await host.Inbox().PageAsync(0, 200, null, default);
        Assert.Equal(first.Items.Select(item => item.Id), repeated.Items.Select(item => item.Id));
        Assert.Empty(first.Items.Select(item => item.Id).Intersect(second.Items.Select(item => item.Id)));
        var filtered = await host.Inbox().PageAsync(200, 50, "match", default);
        Assert.Equal(225, filtered.TotalCount);
        Assert.Equal(25, filtered.Items.Count);
        Assert.All(filtered.Items, item => Assert.Equal("Match", item.Profile.Manufacturer));
        Assert.False(Directory.Exists(host.Sources.RootDirectory));
        Assert.All(host.Storage.Pages, page => Assert.InRange(page.Limit, 1, 200));
        Assert.All(host.Storage.Owners, owner => Assert.Equal("$inbox", owner));
    }

    /// <summary>Builds sanitized source stand-ins with unique repository destinations.</summary>
    /// <param name="identity">Destination path component distinguishing the submission.</param>
    /// <returns>A profile for persistence and paging tests.</returns>
    internal static ValidatedProfile Profile(string identity = "first")
        => new("Maker", "Model", "", "HDLC", "None", "Reusable", "<private-source/>", "Maker/" + identity + "/none.gxc", identity);
}
