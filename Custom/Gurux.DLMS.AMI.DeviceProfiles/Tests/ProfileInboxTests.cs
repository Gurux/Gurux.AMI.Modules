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
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gurux.DLMS.AMI.Module;
using Gurux.DLMS.AMI.Module.Enums;
using Gurux.UI.Components.Help;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.DLMS.AMI.DeviceProfiles.Tests;

/// <summary>Exercises activation, receipt privacy and durable publication leases through host operation storage.</summary>
public sealed class ProfileInboxTests
{
    /// <summary>Registers host storage services and activates without reading uncommitted installation state.</summary>
    /// <returns>A task completing after activation and asset checks.</returns>
    [Fact]
    public async Task ActivationRegistersMetadataWithoutReadingLegacyState()
    {
        await using var host = new ProfileTestHost();
        var builder = new AmiModuleBuilder(GXDeviceProfilesModule.ModuleIdentifier, new ConfigurationBuilder().Build(), host.Settings);
        var module = new GXDeviceProfilesModule();
        module.Configure(builder);
        Assert.Equal("module.edit", Assert.Single(builder.Views, view => view.Area == AmiViewArea.Extension).Policy);
        Assert.Equal("module.edit", Assert.Single(builder.Pages).Policy);
        Assert.False(builder.Pages[0].Navigation);
        Assert.Empty(builder.OwnedTables);
        builder.Services.AddSingleton(host.Repository).AddSingleton(host.Sources)
            .AddScoped(provider => host.Context(provider));
        using var services = builder.Services.BuildServiceProvider();
        using var scope = services.CreateScope();
        await module.StartAsync(host.Context(scope.ServiceProvider), default);
        Assert.Equal(0, host.Settings.Operations);
        Assert.Contains("<svg", module.Icon);
        var help = new Help.GXDeviceProfilesHelpProvider();
        Assert.NotNull(await help.GetHelpAsync(new GXHelpRequest("module:" + module.Id)));
    }

    /// <summary>Returns paged metadata and source details without exposing private receipt hashes.</summary>
    /// <returns>A task completing after endpoint status, paging validation and privacy checks.</returns>
    [Fact]
    public async Task EndpointsPreserveReceiptPrivacyAndReadCommittedReviews()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        const string receipt = "private-receipt-token";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(receipt)));
        var item = await host.Inbox().SubmitAsync(HybridStorageTests.Profile(), default, hash);
        using var services = new ServiceCollection().AddSingleton(new ProfileOptions()).AddSingleton(host.Repository)
            .AddSingleton(host.Sources).AddScoped<ProfileInbox>()
            .AddScoped(provider => host.Context(provider)).BuildServiceProvider();
        async Task<DefaultHttpContext> Invoke(Func<AmiModuleRequest, CancellationToken, Task> endpoint, string payload = "", string query = "")
        {
            using var scope = services.CreateScope();
            var http = new DefaultHttpContext();
            http.Request.Path = "/api/modules/" + GXDeviceProfilesModule.ModuleIdentifier + "/submissions/" + item.Id;
            http.Request.QueryString = new(query);
            http.Request.ContentType = "application/json";
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
            http.Response.Body = new MemoryStream();
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "reviewer")], "test"));
            await endpoint(new(http, host.Context(scope.ServiceProvider)), default);
            return http;
        }
        var listed = await Invoke(ProfileEndpoints.ListAsync, query: "?offset=0&limit=1");
        Assert.Equal("1", listed.Response.Headers["X-Total-Count"].ToString());
        var listJson = Encoding.UTF8.GetString(((MemoryStream)listed.Response.Body).ToArray());
        Assert.DoesNotContain(hash, listJson);
        using var list = JsonDocument.Parse(listJson);
        Assert.Empty(list.RootElement[0].GetProperty("profile").GetProperty("gxc").GetString()!);
        Assert.Equal(400, (await Invoke(ProfileEndpoints.ListAsync, query: "?offset=-1")).Response.StatusCode);
        Assert.Equal(400, (await Invoke(ProfileEndpoints.ListAsync, query: "?limit=201")).Response.StatusCode);
        var details = await Invoke(ProfileEndpoints.GetAsync);
        var detailJson = Encoding.UTF8.GetString(((MemoryStream)details.Response.Body).ToArray());
        Assert.DoesNotContain("trackingTokenHash", detailJson);
        using var detail = JsonDocument.Parse(detailJson);
        Assert.Equal("<private-source/>", detail.RootElement.GetProperty("profile").GetProperty("gxc").GetString());
        Assert.Equal(404, (await Invoke(ProfileEndpoints.StatusAsync, JsonSerializer.Serialize(new ProfileStatusRequest(item.Id, "wrong")))).Response.StatusCode);
        host.Storage.FailSaves = true;
        var failed = await Invoke(ProfileEndpoints.ReviewAsync, "{\"approve\":false,\"note\":\"Not reusable\"}");
        Assert.Equal(503, failed.Response.StatusCode);
        Assert.DoesNotContain("Simulated", Encoding.UTF8.GetString(((MemoryStream)failed.Response.Body).ToArray()));
        Assert.Equal(ProfileSubmissionState.Pending, (await host.Inbox().GetAsync(item.Id, default)).State);
        host.Storage.FailSaves = false;
        Assert.Equal(200, (await Invoke(ProfileEndpoints.ReviewAsync, "{\"approve\":false,\"note\":\"Not reusable\"}")).Response.StatusCode);
        var status = await Invoke(ProfileEndpoints.StatusAsync, JsonSerializer.Serialize(new ProfileStatusRequest(item.Id, receipt)));
        using var statusBody = JsonDocument.Parse(((MemoryStream)status.Response.Body).ToArray());
        Assert.Equal("Rejected", statusBody.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, statusBody.RootElement.EnumerateObject().Count());
    }

    /// <summary>Preserves approval after remote failure and recovers a deterministic PR on retry.</summary>
    /// <returns>A task completing after the stored publication can be retried idempotently.</returns>
    [Fact]
    public async Task PublicationFailureAndRetryPreserveDurableOutcome()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        var item = await host.Inbox().SubmitAsync(HybridStorageTests.Profile(), default);
        await host.Inbox().ReviewAsync(item.Id, true, "reviewer", null, default);
        using var failedHttp = new HttpClient(new GitHubHandler(true));
        var failedPublisher = new GitHubProfilePublisher(failedHttp, new() { GitHubToken = "test-token" });
        var failed = await host.Inbox().PublishAsync(item.Id, failedPublisher, default);
        Assert.Equal(ProfileSubmissionState.Approved, failed.State);
        Assert.NotNull(failed.PublicationError);
        using var http = new HttpClient(new GitHubHandler());
        var success = await host.Inbox().PublishAsync(item.Id, new(http, new() { GitHubToken = "test-token" }), default);
        Assert.Equal(ProfileSubmissionState.Published, success.State);
        Assert.Null(success.PublicationError);
        Assert.Equal(success, await host.Inbox().PublishAsync(item.Id, failedPublisher, default));
    }

    /// <summary>Prevents competing publishers while allowing unrelated metadata transactions during GitHub I/O.</summary>
    /// <returns>A task completing after the only claimant commits publication.</returns>
    [Fact]
    public async Task PublicationLeaseDoesNotHoldDatabaseTransactionDuringRemoteIo()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        var item = await host.Inbox().SubmitAsync(HybridStorageTests.Profile(), default);
        await host.Inbox().ReviewAsync(item.Id, true, "reviewer", null, default);
        using var handler = new BlockingGitHubHandler();
        using var http = new HttpClient(handler);
        var publishing = host.Inbox().PublishAsync(item.Id, new(http, new() { GitHubToken = "test-token" }), default);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => host.Inbox().PublishAsync(item.Id,
                new(http, new() { GitHubToken = "test-token" }), default));
            await host.Inbox().SubmitAsync(HybridStorageTests.Profile("unrelated"), default);
        }
        finally
        {
            handler.Release.TrySetResult();
        }
        Assert.Equal(ProfileSubmissionState.Published, (await publishing).State);
        Assert.Null((await host.Repository.ReadAsync(item.Id, default)).LeaseId);
    }

    /// <summary>Releases canceled publication claims and allows immediate retry.</summary>
    /// <returns>A task completing after cancellation cleanup and publication recovery.</returns>
    [Fact]
    public async Task CancelledPublicationReleasesItsClaim()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        var item = await host.Inbox().SubmitAsync(HybridStorageTests.Profile(), default);
        await host.Inbox().ReviewAsync(item.Id, true, "reviewer", null, default);
        using var cancellation = new CancellationTokenSource();
        using var handler = new BlockingGitHubHandler();
        using var http = new HttpClient(handler);
        var publishing = host.Inbox().PublishAsync(item.Id, new(http, new() { GitHubToken = "test-token" }), cancellation.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publishing);
        Assert.Null((await host.Repository.ReadAsync(item.Id, default)).LeaseId);
        using var retryHttp = new HttpClient(new GitHubHandler());
        Assert.Equal(ProfileSubmissionState.Published,
            (await host.Inbox().PublishAsync(item.Id, new(retryHttp, new() { GitHubToken = "test-token" }), default)).State);
    }

    /// <summary>Recovers expired claims and prevents an older publisher from overwriting the recovered result.</summary>
    /// <returns>A task completing after the superseded publisher is rejected.</returns>
    [Fact]
    public async Task ExpiredClaimsRejectStalePublicationCommits()
    {
        await using var host = new ProfileTestHost();
        await host.InitializeAsync();
        var item = await host.Inbox().SubmitAsync(HybridStorageTests.Profile(), default);
        await host.Inbox().ReviewAsync(item.Id, true, "reviewer", null, default);
        using var handler = new BlockingGitHubHandler();
        using var http = new HttpClient(handler);
        var stale = host.Inbox().PublishAsync(item.Id, new(http, new() { GitHubToken = "test-token" }), default);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await host.Repository.UpdateAsync(item.Id, row => row.LeaseExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1), default);
            using var retryHttp = new HttpClient(new GitHubHandler());
            await host.Inbox().PublishAsync(item.Id, new(retryHttp, new() { GitHubToken = "test-token" }), default);
        }
        finally
        {
            handler.Release.TrySetResult();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => stale);
        Assert.Equal(ProfileSubmissionState.Published, (await host.Inbox().GetAsync(item.Id, default)).State);
    }

    /// <summary>Returns a controlled GitHub failure or an already existing PR without external networking.</summary>
    /// <param name="fail">Whether to simulate remote unavailability.</param>
    private sealed class GitHubHandler(bool fail = false) : HttpMessageHandler
    {
        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            {
                Content = new StringContent(fail ? "{}" : "[{\"html_url\":\"https://github.com/Gurux/Gurux.DLMS.DeviceProfiles/pull/42\"}]")
            });
    }

    /// <summary>Holds the remote response to interleave independent database operations.</summary>
    private sealed class BlockingGitHubHandler : HttpMessageHandler
    {
        /// <summary>Signals that publication has reached remote I/O.</summary>
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Controls completion of the fake remote response.</summary>
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[{\"html_url\":\"https://github.com/Gurux/Gurux.DLMS.DeviceProfiles/pull/42\"}]")
            };
        }
    }
}
