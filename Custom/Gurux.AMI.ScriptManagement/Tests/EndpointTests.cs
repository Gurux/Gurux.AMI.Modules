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
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Gurux.AMI.ScriptManagement.Server;
using Gurux.DLMS.AMI.Module;
using Gurux.DLMS.AMI.Module.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.AMI.ScriptManagement.Tests;

/// <summary>Checks public receipts, authenticated metadata/source boundaries and streaming request limits.</summary>
public sealed class EndpointTests
{
    /// <summary>Keeps exactly four anonymous routes without declaring module-owned metadata tables.</summary>
    [Fact]
    public void OnlySubmissionFormCatalogSubmitAndStatusDeclareAnonymousAccess()
    {
        var builder = Builder();
        Assert.Equal(4, builder.Endpoints.Count(endpoint => endpoint.IsAnonymous));
        Assert.All(builder.Endpoints.Where(endpoint => endpoint.Pattern is "approve" or "reject"), endpoint =>
        {
            Assert.False(endpoint.IsAnonymous);
            Assert.Contains("module.edit", endpoint.Policies);
        });
        Assert.False(builder.Endpoints.Single(endpoint => endpoint.Pattern == "submissions" && endpoint.Methods.Contains("GET")).IsAnonymous);
        Assert.False(builder.Endpoints.Single(endpoint => endpoint.Pattern == "submissions/{id:guid}").IsAnonymous);
        Assert.Empty(builder.OwnedTables);
        Assert.Single(builder.Pages);
        Assert.False(builder.Pages[0].Navigation);
        Assert.Equal("module.view", Assert.Single(builder.Views, view => view.Area == AmiViewArea.Extension).Policy);
    }

    /// <summary>Issues only receipts to anonymous submitters and throttles a sixth request.</summary>
    /// <returns>A task completing after the public response and durable duplicate behavior are verified.</returns>
    [Fact]
    public async Task AnonymousSubmissionReturnsOnlyReceiptAndSixthRequestIsLimited()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var provider = host.Provider(new PublicCatalog());
        var module = provider.GetRequiredService<AmiModuleContext>();
        var handler = Builder().Endpoints.Single(endpoint => endpoint.Pattern == "submissions" && endpoint.Methods.Contains("POST")).Handler;
        for (var index = 0; index != 6; ++index)
        {
            var http = Request(JsonSerializer.Serialize(ReviewQueueTests.Input()));
            await handler(new(http, module), default);
            Assert.Equal(index < 5 ? 201 : 429, http.Response.StatusCode);
            if (index == 0)
            {
                using var body = JsonDocument.Parse(((MemoryStream)http.Response.Body).ToArray());
                Assert.True(body.RootElement.TryGetProperty("id", out _));
                Assert.Equal(43, body.RootElement.GetProperty("trackingToken").GetString()!.Length);
                Assert.False(body.RootElement.TryGetProperty("source", out _));
                Assert.False(body.RootElement.TryGetProperty("githubToken", out _));
            }
        }
        Assert.Equal(1, (await host.Repository.PageAsync(null, true, 0, 50, null, default)).TotalCount);
        Assert.Equal(0, host.Legacy.StateAccesses);
    }

    /// <summary>Rejects a chunked body over the limit before catalog or source/database persistence.</summary>
    /// <returns>A task completing after the early rejection is checked.</returns>
    [Fact]
    public async Task ChunkedOversizedRequestIsRejectedBeforeStoringOrReadingCatalog()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var catalog = new PublicCatalog();
        var provider = host.Provider(catalog);
        var http = Request(new string(' ', 512 * 1024 + 1));
        await Builder().Endpoints.Single(endpoint => endpoint.Pattern == "submissions" && endpoint.Methods.Contains("POST"))
            .Handler(new(http, provider.GetRequiredService<AmiModuleContext>()), default);
        Assert.Equal(413, http.Response.StatusCode);
        Assert.Equal(0, catalog.Reads);
        Assert.Equal(0, (await host.Repository.PageAsync(null, true, 0, 50, null, default)).TotalCount);
    }

    /// <summary>Shows expired publication claims as pending so another process can recover.</summary>
    [Fact]
    public void ExpiredPublicationLeaseIsShownAsPendingForRestartRecovery()
    {
        var proposal = new ScriptProposal { LeaseId = Guid.NewGuid(), LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) };
        Assert.Equal("Pending", proposal.Status);
    }

    /// <summary>Exposes only minimal receipt status and uses identical not-found responses for wrong and unknown credentials.</summary>
    /// <returns>A task completing after public receipt privacy is verified.</returns>
    [Fact]
    public async Task AnonymousStatusRequiresReceiptAndDoesNotExposeSourceOrOwnership()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var provider = host.Provider(new PublicCatalog());
        var service = provider.GetRequiredService<ScriptReviewService>();
        var proposal = await service.SubmitAsync(ReviewQueueTests.Input(), null, "Anonymous", default);
        var module = provider.GetRequiredService<AmiModuleContext>();
        var handler = Builder().Endpoints.Single(endpoint => endpoint.Pattern == "submission-status").Handler;
        var receipt = new SubmissionStatusRequest(proposal.Id, proposal.TrackingToken);
        var http = Request(JsonSerializer.Serialize(receipt));
        await handler(new(http, module), default);
        Assert.Equal(200, http.Response.StatusCode);
        using var body = JsonDocument.Parse(((MemoryStream)http.Response.Body).ToArray());
        Assert.Equal("Pending", body.RootElement.GetProperty("status").GetString());
        Assert.False(body.RootElement.TryGetProperty("source", out _));
        Assert.False(body.RootElement.TryGetProperty("trackingToken", out _));
        Assert.False(body.RootElement.TryGetProperty("submittedBy", out _));
        var wrong = Request(JsonSerializer.Serialize(receipt with { TrackingToken = new string('x', 43) }));
        var unknown = Request(JsonSerializer.Serialize(receipt with { Id = Guid.NewGuid() }));
        await handler(new(wrong, module), default);
        await handler(new(unknown, module), default);
        Assert.Equal(404, wrong.Response.StatusCode);
        Assert.Equal(404, unknown.Response.StatusCode);
        Assert.Equal(((MemoryStream)wrong.Response.Body).ToArray(), ((MemoryStream)unknown.Response.Body).ToArray());
    }

    /// <summary>Filters metadata before paging and guards selected-source reads with the same owner boundary.</summary>
    /// <returns>A task completing after metadata, source and invalid-page responses are checked.</returns>
    [Fact]
    public async Task PagedMetadataAndSelectedSourceEnforceOwnership()
    {
        await using var host = new ScriptServiceTestHost();
        await host.InitializeAsync();
        var provider = host.Provider(new PublicCatalog());
        var module = provider.GetRequiredService<AmiModuleContext>();
        var service = provider.GetRequiredService<ScriptReviewService>();
        var proposal = await service.SubmitAsync(ReviewQueueTests.Input(), "owner", "Owner", default);
        var builder = Builder();
        var list = builder.Endpoints.Single(endpoint => endpoint.Pattern == "submissions" && endpoint.Methods.Contains("GET")).Handler;
        var detail = builder.Endpoints.Single(endpoint => endpoint.Pattern == "submissions/{id:guid}").Handler;
        var other = Request("");
        other.User = User("other");
        await list(new(other, module), default);
        Assert.Equal("0", other.Response.Headers["X-Total-Count"].ToString());
        var owned = Request("");
        owned.User = User("owner");
        owned.Request.QueryString = new("?offset=0&limit=1");
        await list(new(owned, module), default);
        Assert.Equal("1", owned.Response.Headers["X-Total-Count"].ToString());
        using var metadata = JsonDocument.Parse(((MemoryStream)owned.Response.Body).ToArray());
        Assert.Empty(metadata.RootElement[0].GetProperty("source").GetString()!);
        var denied = Request("");
        denied.User = User("other");
        denied.Request.RouteValues["id"] = proposal.Id;
        await detail(new(denied, module), default);
        Assert.Equal(404, denied.Response.StatusCode);
        var selected = Request("");
        selected.User = User("owner");
        selected.Request.RouteValues["id"] = proposal.Id;
        await detail(new(selected, module), default);
        using var full = JsonDocument.Parse(((MemoryStream)selected.Response.Body).ToArray());
        Assert.Equal(proposal.Source, full.RootElement.GetProperty("source").GetString());
        Assert.False(full.RootElement.TryGetProperty("trackingToken", out _));
        var invalid = Request("");
        invalid.User = User("owner");
        invalid.Request.QueryString = new("?limit=201");
        await list(new(invalid, module), default);
        Assert.Equal(400, invalid.Response.StatusCode);
    }

    /// <summary>Creates a named authenticated user without administrator permission.</summary>
    /// <param name="id">Host identity used for ownership filtering.</param>
    /// <returns>A claims principal for endpoint authorization tests.</returns>
    private static ClaimsPrincipal User(string id)
        => new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], "test"));

    /// <summary>Creates an isolated HTTP body and response stream.</summary>
    /// <param name="body">Request JSON or oversized test input.</param>
    /// <returns>A localhost request context.</returns>
    private static DefaultHttpContext Request(string body)
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        http.Request.ContentType = "application/json";
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        http.Response.Body = new MemoryStream();
        return http;
    }

    /// <summary>Collects real module endpoint and schema declarations without creating a live host.</summary>
    /// <returns>The configured module builder.</returns>
    private static AmiModuleBuilder Builder()
    {
        var builder = new AmiModuleBuilder("Gurux.AMI.ScriptManagement", new ConfigurationBuilder().Build(), new ScriptRepositoryTestHost.MemorySettings());
        new GXScriptManagementModule().Configure(builder);
        return builder;
    }

    /// <summary>Provides an empty public catalog without contacting GitHub.</summary>
    private sealed class PublicCatalog : IScriptCatalogPublisher
    {
        /// <summary>Number of catalog fetches performed.</summary>
        public int Reads { get; private set; }

        /// <inheritdoc/>
        public Task<IReadOnlyList<ScriptManifest>> GetCatalogAsync(ScriptManagementOptions options, CancellationToken token)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<ScriptManifest>>([]);
        }

        /// <inheritdoc/>
        public Task<PublicationResult> PublishAsync(ScriptProposal proposal, ScriptManagementOptions options, CancellationToken token)
            => throw new NotSupportedException();
    }
}
