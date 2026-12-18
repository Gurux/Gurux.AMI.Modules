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
using Gurux.AMI.ScriptManagement.Server;
using Gurux.DLMS.AMI.Shared.DTOs.Module;
using Xunit;

namespace Gurux.AMI.ScriptManagement.Tests;

/// <summary>Exercises host paging, receipt credentials, serializable reviews and source isolation.</summary>
public sealed class ScriptRepositoryTests
{
    /// <summary>Requires host storage and atomic operations without a private connection fallback.</summary>
    [Fact]
    public void RepositoryRequiresHostStorageAndAtomicOperation()
    {
        var constructor = Assert.Single(typeof(ScriptRepository).GetConstructors());
        Assert.Equal(new[] { typeof(IGXAmiModuleStorage), typeof(IGXAmiAtomicOperation) },
            constructor.GetParameters().Select(parameter => parameter.ParameterType));
    }

    /// <summary>Filters thousands of source-free rows through host pages while keeping anonymous and other owners private.</summary>
    /// <returns>A task completing after stable metadata pages and counts are checked.</returns>
    [Fact]
    public async Task ThousandsOfRowsUseBoundedHostPagingAndOwnerFilters()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        await host.Storage.RunAsync(async (services, token) =>
        {
            for (var index = 0; index != 1100; ++index)
            {
                var proposal = Proposal("item-" + index);
                proposal.SubmittedBy = index % 3 == 0 ? null : index % 3 == 1 ? "owner" : "other";
                proposal.SubmittedAt = new DateTimeOffset(638700000000000001 + index, TimeSpan.Zero);
                await host.Storage.SaveOperationAsync(ScriptRepository.SubmissionOperation(GXScriptSubmission.FromProposal(proposal, new string('0', 64))));
            }
            return true;
        }, default);
        var first = await host.Repository.PageAsync(null, true, 0, 50, null, default);
        var last = await host.Repository.PageAsync(null, true, 1000, 50, null, default);
        Assert.Equal(1100, last.TotalCount);
        Assert.Equal(50, last.Items.Count);
        Assert.DoesNotContain(first.Items, item => last.Items.Any(other => other.Id == item.Id));
        Assert.All(last.Items, item => Assert.Empty(item.Source));
        Assert.False(Directory.Exists(host.Sources.RootDirectory));
        var owner = await host.Repository.PageAsync("owner", false, 0, 200, "description", default);
        Assert.Equal(367, owner.TotalCount);
        Assert.All(owner.Items, item => Assert.Equal("owner", item.SubmittedBy));
        Assert.Equal(0, (await host.Repository.PageAsync(null, false, 0, 20, null, default)).TotalCount);
        Assert.Equal(0, (await host.Repository.PageAsync("missing", false, 0, 20, null, default)).TotalCount);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => host.Repository.PageAsync(null, true, 0, 201, null, default));
    }

    /// <summary>Attaches retry credentials before quota and retains both completed outcomes while freeing the duplicate fingerprint.</summary>
    /// <returns>A task completing after duplicate, completion and resubmission are checked.</returns>
    [Fact]
    public async Task DuplicateRetriesHaveIndependentReceiptsAndCompletionFreesFingerprint()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var original = Proposal();
        var first = await host.Repository.CreateAsync(original, Hash('A'), host.Sources, 1, default);
        var second = await host.Repository.CreateAsync(Proposal(), Hash('B'), host.Sources, 1, default);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.Revision, second.Revision);
        Assert.Single(Directory.GetFiles(host.Sources.RootDirectory, "*.source"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Repository.CreateAsync(Proposal("different"), Hash('C'), host.Sources, 1, default));
        var lease = Guid.NewGuid();
        await host.Repository.ClaimAsync(new(first.Id, first.Revision), lease, default);
        Assert.Equal("Publishing", (await host.Repository.GetStatusAsync(first.Id, Hash('A'), default))!.Status);
        await host.Repository.CompleteAsync(new(first.Id, first.Revision), lease, "Approved", "1.0.0", default);
        foreach (var hash in new[] { Hash('A'), Hash('B') })
        {
            var status = await host.Repository.GetStatusAsync(first.Id, hash, default);
            Assert.Equal("Approved", status!.Status);
            Assert.Equal("1.0.0", status.Version);
        }
        Assert.Null(await host.Repository.GetStatusAsync(Guid.NewGuid(), Hash('A'), default));
        var again = await host.Repository.CreateAsync(Proposal(), Hash('D'), host.Sources, 1, default);
        Assert.NotEqual(first.Id, again.Id);
        Assert.Equal(1, (await host.Repository.PageAsync(null, true, 0, 20, null, default)).TotalCount);
        Assert.Equal("Approved", (await host.Repository.ReadAsync(first.Id, default)).Status);
        Assert.DoesNotContain(original.Source, (await host.Repository.ReadAsync(first.Id, default)).MetadataJson);
    }

    /// <summary>Rolls back metadata and all receipt changes if receipt completion fails.</summary>
    /// <returns>A task completing after rollback and safe claim release are checked.</returns>
    [Fact]
    public async Task ReviewDecisionAndReceiptUpdatesAreAtomic()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var item = await host.Repository.CreateAsync(Proposal(), Hash('A'), host.Sources, 10, default);
        var lease = Guid.NewGuid();
        var request = new ReviewScriptRequest(item.Id, item.Revision);
        await host.Repository.ClaimAsync(request, lease, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Repository.ClaimAsync(request, Guid.NewGuid(), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Repository.CompleteAsync(request, null, "Rejected", null, default));
        await host.Repository.ReleaseAsync(item.Id, Guid.NewGuid(), default);
        Assert.Equal(lease, (await host.Repository.ReadAsync(item.Id, default)).LeaseId);
        host.Storage.FailKind = "receipt";
        await Assert.ThrowsAsync<IOException>(() => host.Repository.CompleteAsync(request, lease, "Approved", "1.0.0", default));
        Assert.Equal("Pending", (await host.Repository.ReadAsync(item.Id, default)).Status);
        Assert.Equal("Publishing", (await host.Repository.GetStatusAsync(item.Id, Hash('A'), default))!.Status);
        host.Storage.FailKind = null;
        await host.Repository.ReleaseAsync(item.Id, lease, default);
        await host.Repository.CompleteAsync(request, null, "Rejected", null, default);
        Assert.Equal("Rejected", (await host.Repository.GetStatusAsync(item.Id, Hash('A'), default))!.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Repository.ClaimAsync(request, Guid.NewGuid(), default));
    }

    /// <summary>Uses host expiry for completed credentials while retaining pending credentials.</summary>
    /// <returns>A task completing after historical expiry and active receipt retention are checked.</returns>
    [Fact]
    public async Task HostExpiryHidesCompletedReceiptsOnly()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var expiredId = Guid.NewGuid();
        await host.Storage.RunAsync(async (services, token) =>
        {
            await host.Storage.SaveOperationAsync(ScriptRepository.ReceiptOperation(new GXScriptReceipt { SubmissionId = expiredId, Id = Hash('A'), Status = "Rejected", CompletedAtTicks = DateTimeOffset.UtcNow.AddDays(-91).UtcTicks }));
            return true;
        });
        Assert.Null(await host.Repository.GetStatusAsync(expiredId, Hash('A'), default));
        var active = await host.Repository.CreateAsync(Proposal(), Hash('B'), host.Sources, 10, default);
        Assert.Null(await host.Storage.ReadOperationAsync("Gurux.AMI.ScriptManagement", "receipt", Hash('A'), "$receipt:" + expiredId.ToString("N")));
        Assert.Equal("Pending", (await host.Repository.GetStatusAsync(active.Id, Hash('B'), default))!.Status);
    }

    /// <summary>Serializes competing admissions so a full queue cannot create another source file.</summary>
    /// <returns>A task completing after the winning admission and rejected competitor are verified.</returns>
    [Fact]
    public async Task ConcurrentAdmissionsCannotExceedQuota()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(index => Task.Run(async () =>
        {
            try
            {
                await host.Repository.CreateAsync(Proposal(index.ToString()), Hash(index == 0 ? 'A' : 'B'), host.Sources, 1, default);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        })));
        Assert.Single(results, success => success);
        Assert.Equal(1, (await host.Repository.PageAsync(null, true, 0, 20, null, default)).TotalCount);
        Assert.Single(Directory.GetFiles(host.Sources.RootDirectory, "*.source"));
    }

    /// <summary>Retains durable source after uncertain host storage failures so an idempotent retry can recover it.</summary>
    /// <returns>A task completing after rollback and same-identity recovery are verified.</returns>
    [Fact]
    public async Task DatabaseFailureRetainsSourceForSafeRetry()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var proposal = Proposal();
        host.Storage.FailKind = "submission";
        await Assert.ThrowsAsync<IOException>(() => host.Repository.CreateAsync(proposal, Hash('A'), host.Sources, 10, default));
        Assert.Single(Directory.GetFiles(host.Sources.RootDirectory, "*.source"));
        Assert.Equal(0, (await host.Repository.PageAsync(null, true, 0, 20, null, default)).TotalCount);
        host.Storage.FailKind = null;
        await host.Repository.CreateAsync(proposal, Hash('A'), host.Sources, 10, default);
        var row = await host.Repository.ReadAsync(proposal.Id, default);
        Assert.Equal(proposal.Source, await host.Sources.ReadAsync(row.Id, row.SourceHash, default));
        Assert.Single(Directory.GetFiles(host.Sources.RootDirectory, "*.source"));
    }

    /// <summary>Rolls back metadata and credentials when the source directory cannot be created.</summary>
    /// <returns>A task completing after a controlled disk failure leaves no stored proposal.</returns>
    [Fact]
    public async Task SourceWriteFailureDoesNotCommitMetadata()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        await File.WriteAllTextAsync(host.Sources.RootDirectory, "Occupied by a file");
        await Assert.ThrowsAsync<IOException>(() => host.Repository.CreateAsync(Proposal(), Hash('A'), host.Sources, 10, default));
        Assert.Equal(0, (await host.Repository.PageAsync(null, true, 0, 20, null, default)).TotalCount);
        Assert.Equal("Occupied by a file", await File.ReadAllTextAsync(host.Sources.RootDirectory));
    }

    /// <summary>Accepts more than the legacy aggregate source and total receipt limits.</summary>
    /// <returns>A task completing after independent source files and an additional credential are admitted.</returns>
    [Fact]
    public async Task SourceAndReceiptCapacityAreIndependentOfLegacyJsonLimits()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var source = new string('s', 65536);
        for (var index = 0; index != 65; ++index)
        {
            var proposal = Proposal("item-" + index);
            proposal.Source = source;
            await host.Repository.CreateAsync(proposal, index.ToString("X64"), host.Sources, 100000, default);
        }
        await host.Storage.RunAsync(async (services, token) =>
        {
            for (var index = 65; index != 10001; ++index)
            {
                await host.Storage.SaveOperationAsync(ScriptRepository.ReceiptOperation(new GXScriptReceipt { Id = index.ToString("X64"), SubmissionId = Guid.NewGuid() }));
            }
            return true;
        }, default);
        await host.Repository.CreateAsync(Proposal("after-legacy-cap"), Hash('F'), host.Sources, 100000, default);
        Assert.Equal(66, (await host.Repository.PageAsync(null, true, 0, 20, null, default)).TotalCount);
        Assert.Equal(66, Directory.GetFiles(host.Sources.RootDirectory, "*.source").Length);
    }
    /// <summary>Completes receipts across host pages without skipping mutated operations.</summary>
    /// <returns>A task completing after every retry credential reports the review outcome.</returns>
    [Fact]
    public async Task CompletionUpdatesEveryReceiptAcrossBoundedPages()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var proposal = Proposal();
        var unrelatedId = Guid.NewGuid();
        await host.Repository.CreateAsync(proposal, Hash('A'), host.Sources, 10, default);
        await host.Storage.RunAsync(async (services, token) =>
        {
            for (var index = 0; index < 405; ++index)
            {
                await host.Storage.SaveOperationAsync(ScriptRepository.ReceiptOperation(new GXScriptReceipt
                {
                    Id = index.ToString("X64"), SubmissionId = proposal.Id
                }));
            }
            await host.Storage.SaveOperationAsync(ScriptRepository.ReceiptOperation(new GXScriptReceipt
            {
                Id = Hash('B'), SubmissionId = unrelatedId, Status = "Rejected",
                CompletedAtTicks = DateTimeOffset.UtcNow.AddDays(-91).UtcTicks
            }));
            return true;
        });
        await host.Repository.CompleteAsync(new(proposal.Id, proposal.Revision), null, "Rejected", null, default);
        for (var index = 0; index < 405; ++index)
        {
            Assert.Equal("Rejected", (await host.Repository.GetStatusAsync(proposal.Id, index.ToString("X64"), default))!.Status);
        }
        Assert.Equal(200, host.Storage.MaximumPageSize);
        Assert.NotEmpty(host.Storage.ReceiptListOwners);
        Assert.All(host.Storage.ReceiptListOwners, owner => Assert.Equal("$receipt:" + proposal.Id.ToString("N"), owner));
    }

    /// <summary>Retains deterministic nonoverlapping pages when all acceptance timestamps match.</summary>
    /// <returns>A task completing after all identities are returned exactly once.</returns>
    [Fact]
    public async Task EqualTimestampPagesUseStableHostOrdering()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var timestamp = DateTimeOffset.UtcNow;
        await host.Storage.RunAsync(async (services, token) =>
        {
            for (var index = 0; index < 405; ++index)
            {
                var proposal = Proposal(index.ToString());
                proposal.SubmittedAt = timestamp;
                await host.Storage.SaveOperationAsync(ScriptRepository.SubmissionOperation(GXScriptSubmission.FromProposal(proposal, Hash('A'))));
            }
            return true;
        });
        var first = await host.Repository.PageAsync(null, true, 0, 200, null, default);
        var second = await host.Repository.PageAsync(null, true, 200, 200, null, default);
        var last = await host.Repository.PageAsync(null, true, 400, 200, null, default);
        Assert.Equal(405, last.TotalCount);
        Assert.Equal(405, first.Items.Concat(second.Items).Concat(last.Items).Select(item => item.Id).Distinct().Count());
        Assert.Equal(first.Items.Select(item => item.Id), (await host.Repository.PageAsync(null, true, 0, 200, null, default)).Items.Select(item => item.Id));
    }

    /// <summary>Rejects reused submission and credential identities instead of blindly updating existing operations.</summary>
    /// <returns>A task completing after both collisions leave original metadata and credentials intact.</returns>
    [Fact]
    public async Task AdmissionNeverOverwritesExistingIdentities()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var original = Proposal();
        await host.Repository.CreateAsync(original, Hash('A'), host.Sources, 10, default);
        await host.Repository.CompleteAsync(new(original.Id, original.Revision), null, "Rejected", null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Repository.CreateAsync(original, Hash('B'), host.Sources, 10, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Repository.CreateAsync(Proposal("different"), Hash('A'), host.Sources, 10, default));
        Assert.Equal("Rejected", (await host.Repository.ReadAsync(original.Id, default)).Status);
        Assert.Equal("Rejected", (await host.Repository.GetStatusAsync(original.Id, Hash('A'), default))!.Status);
        Assert.Equal(0, (await host.Repository.PageAsync(null, true, 0, 20, null, default)).TotalCount);
    }

    /// <summary>Rejects metadata whose embedded submission identity disagrees with its host operation.</summary>
    /// <returns>A task completing after corrupt payload rejection is verified.</returns>
    [Fact]
    public async Task InvalidOperationPayloadIsRejected()
    {
        await using var host = new ScriptRepositoryTestHost();
        await host.InitializeAsync();
        var proposal = Proposal();
        var operation = ScriptRepository.SubmissionOperation(GXScriptSubmission.FromProposal(proposal, Hash('A')));
        operation.OperationId = Guid.NewGuid().ToString("N");
        await host.Storage.RunAsync(async (services, token) =>
        {
            await host.Storage.SaveOperationAsync(operation);
            return true;
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => host.Repository.PageAsync(null, true, 0, 20, null, default));
    }

    /// <summary>Builds a valid distinct proposal while keeping duplicate-relevant metadata repeatable.</summary>
    /// <param name="id">Catalog identity.</param>
    /// <returns>A proposal containing a recognizable private source.</returns>
    private static ScriptProposal Proposal(string id = "Example") => new()
    {
        ScriptId = id, FileName = "Example.cs", Source = "private-source-payload", Description = "Example description",
        Author = "Author", License = "CC0-1.0", AmiVersionRange = "[4.1.0,5.0.0)", SubmittedBy = "owner", SubmitterName = "Owner"
    };

    /// <summary>Builds deterministic fixture credential hashes without storing plaintext tracking tokens.</summary>
    /// <param name="value">Hexadecimal fixture character.</param>
    /// <returns>A 64-character credential hash.</returns>
    private static string Hash(char value) => new(value, 64);
}
