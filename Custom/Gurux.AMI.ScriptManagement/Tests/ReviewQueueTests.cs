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
using System.Text.Json;
using Gurux.AMI.ScriptManagement.Server;
using Xunit;

namespace Gurux.AMI.ScriptManagement.Tests;

/// <summary>Exercises the public review workflow over real database metadata and immutable source files.</summary>
public sealed class ReviewQueueTests
{
    /// <summary>Preserves IDs, revisions and receipts across scopes while hiding completed proposals from the active queue.</summary>
    /// <returns>A task completing after anonymous rejection and receipt checks.</returns>
    [Fact]
    public async Task AnonymousSubmissionSurvivesRestartAndRejectionCompletesIt()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var publisher = new FakePublisher();
        var proposal = await host.Service(publisher).SubmitAsync(Input(), null, "Anonymous", default);
        var restarted = host.Service(publisher);
        Assert.Equal("New", proposal.Kind);
        Assert.Single(await restarted.ListAsync(null, true, default));
        Assert.Empty(await restarted.ListAsync("other-user", false, default));
        Assert.Equal(proposal.Source, (await restarted.GetAsync(proposal.Id, null, true, default)).Source);
        await Assert.ThrowsAsync<FileNotFoundException>(() => restarted.GetAsync(proposal.Id, "other-user", false, default));
        var receipt = new SubmissionStatusRequest(proposal.Id, proposal.TrackingToken);
        Assert.Equal("Pending", (await restarted.GetStatusAsync(receipt, default))!.Status);
        Assert.Null(await restarted.GetStatusAsync(receipt with { TrackingToken = new string('x', 43) }, default));
        Assert.DoesNotContain(proposal.TrackingToken, JsonSerializer.Serialize(await restarted.ListAsync(null, true, default)));
        await restarted.RejectAsync(new(proposal.Id, proposal.Revision), default);
        Assert.Empty(await restarted.ListAsync(null, true, default));
        Assert.Equal("Rejected", (await host.Service(publisher).GetStatusAsync(receipt, default))!.Status);
        Assert.Equal("Rejected", (await host.Repository.ReadAsync(proposal.Id, default)).Status);
        Assert.Equal(0, publisher.Publications);
    }

    /// <summary>Retains active source after a remote failure and commits publication plus every receipt on retry.</summary>
    /// <returns>A task completing after recovered publication outcomes are verified across scopes.</returns>
    [Fact]
    public async Task FailureRetainsProposalAndRetryCompletesAllDuplicateReceipts()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var publisher = new FakePublisher { Fail = true };
        var service = host.Service(publisher);
        var first = await service.SubmitAsync(Input(), "user", "User", default);
        var second = await service.SubmitAsync(Input(), "user", "User", default);
        Assert.Equal(first.Id, second.Id);
        Assert.NotEqual(first.TrackingToken, second.TrackingToken);
        await Assert.ThrowsAsync<HttpRequestException>(() => service.ApproveAsync(new(first.Id, first.Revision), default));
        Assert.Single(await service.ListAsync(null, true, default));
        publisher.Fail = false;
        await host.Service(publisher).ApproveAsync(new(first.Id, first.Revision), default);
        Assert.Empty(await service.ListAsync(null, true, default));
        Assert.Equal(2, publisher.Publications);
        foreach (var receipt in new[] { first, second })
        {
            var status = await host.Service(publisher).GetStatusAsync(new(receipt.Id, receipt.TrackingToken), default);
            Assert.Equal("Approved", status!.Status);
            Assert.Equal("4.1.2611.1101", status.Version);
        }
    }

    /// <summary>Requires the current published base version and preserves update classification.</summary>
    /// <returns>A task completing after stale and current version selections are checked.</returns>
    [Fact]
    public async Task UpdatesRequireCurrentBaseAndAreMarkedAsUpdates()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var publisher = new FakePublisher { Catalog = [new() { Id = "Example", Version = "4.1.2611.1101" }] };
        var service = host.Service(publisher);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(Input(), "user", "User", default));
        var input = Input();
        input.BaseVersion = "4.1.2611.1101";
        Assert.True((await service.SubmitAsync(input, "user", "User", default)).IsUpdate);
        input.BaseVersion = "4.1.2611.1001";
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SubmitAsync(input, "user", "User", default));
    }

    /// <summary>Rejects stale reviews without altering the pending metadata or source.</summary>
    /// <returns>A task completing after revision validation and remaining queue state.</returns>
    [Fact]
    public async Task ReviewRejectsChangedRevisionAndRetainsProposal()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var service = host.Service(new FakePublisher());
        var proposal = await service.SubmitAsync(Input(), null, "Anonymous", default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RejectAsync(new(proposal.Id, "different"), default));
        Assert.Single(await service.ListAsync(null, true, default));
        Assert.Equal(proposal.Source, (await service.GetAsync(proposal.Id, null, true, default)).Source);
    }

    /// <summary>Excludes competing reviewers while publishing without blocking unrelated database work.</summary>
    /// <returns>A task completing after the claimed publisher commits exactly once.</returns>
    [Fact]
    public async Task ConcurrentReviewIsBlockedUntilPublicationFinishes()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var publisher = new FakePublisher
        {
            Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Resume = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var service = host.Service(publisher);
        var proposal = await service.SubmitAsync(Input(), "user", "User", default);
        var request = new ReviewScriptRequest(proposal.Id, proposal.Revision);
        var publishing = service.ApproveAsync(request, default);
        await publisher.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.Equal("Publishing", (await service.GetStatusAsync(new(proposal.Id, proposal.TrackingToken), default))!.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() => host.Service(publisher).ApproveAsync(request, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => host.Service(publisher).RejectAsync(request, default));
            var other = Input();
            other.ScriptId = "Other";
            await host.Service(publisher).SubmitAsync(other, "user", "User", default);
        }
        finally
        {
            publisher.Resume.TrySetResult();
        }
        await publishing;
        Assert.Equal(1, publisher.Publications);
    }

    /// <summary>Enforces a configured active count independently of retained historical rows.</summary>
    /// <returns>A task completing after a full queue is rejected and completion frees one active slot.</returns>
    [Fact]
    public async Task QueueCapacityCannotBeExceededAndCompletedHistoryDoesNotConsumeSlots()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var service = host.Service(new FakePublisher(), 1);
        var proposal = await service.SubmitAsync(Input(), null, "Anonymous", default);
        var other = Input();
        other.ScriptId = "Other";
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SubmitAsync(other, null, "Anonymous", default));
        await service.RejectAsync(new(proposal.Id, proposal.Revision), default);
        await service.SubmitAsync(other, null, "Anonymous", default);
        Assert.Single(await service.ListAsync(null, true, default));
    }

    /// <summary>Validates source bounds and portable filenames before any persistence.</summary>
    /// <returns>A task completing after unsafe submissions are rejected.</returns>
    [Fact]
    public async Task OversizedSourceAndUnsafeFileNameAreRejected()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var service = host.Service(new FakePublisher());
        var input = Input();
        input.Source = new string('x', 65537);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(input, null, "Anonymous", default));
        input = Input();
        input.FileName = "../escape.cs";
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(input, null, "Anonymous", default));
        Assert.Empty(await service.ListAsync(null, true, default));
    }

    /// <summary>Builds a valid source proposal for workflow tests.</summary>
    /// <returns>Portable source and metadata using default version compatibility.</returns>
    internal static SubmitScriptRequest Input() => new()
    {
        ScriptId = "Example", FileName = "Example.cs", Source = "public int Example() { return 1; }\r\n",
        Description = "Example source", Author = "User"
    };

    /// <summary>Controls public catalog metadata and publication without external networking.</summary>
    internal sealed class FakePublisher : IScriptCatalogPublisher
    {
        /// <summary>Whether publication simulates a remote failure.</summary>
        public bool Fail { get; set; }

        /// <summary>Number of explicit remote publication attempts.</summary>
        public int Publications { get; private set; }

        /// <summary>Optional signal when publication reaches remote I/O.</summary>
        public TaskCompletionSource? Started { get; set; }

        /// <summary>Optional response boundary for concurrency tests.</summary>
        public TaskCompletionSource? Resume { get; set; }

        /// <summary>Controlled public metadata used for version checks.</summary>
        public IReadOnlyList<ScriptManifest> Catalog { get; set; } = [];

        /// <inheritdoc/>
        public Task<IReadOnlyList<ScriptManifest>> GetCatalogAsync(ScriptManagementOptions options, CancellationToken token)
            => Task.FromResult(Catalog);

        /// <inheritdoc/>
        public async Task<PublicationResult> PublishAsync(ScriptProposal proposal, ScriptManagementOptions options, CancellationToken token)
        {
            Publications++;
            Assert.Equal("test-token", options.GitHubToken);
            Assert.Equal("test-user", options.GitHubUserName);
            Assert.NotEmpty(proposal.Source);
            Started?.TrySetResult();
            if (Resume != null)
            {
                await Resume.Task.WaitAsync(token);
            }
            if (Fail)
            {
                throw new HttpRequestException("Unavailable");
            }
            return new("4.1.2611.1101", "commit");
        }
    }
}
