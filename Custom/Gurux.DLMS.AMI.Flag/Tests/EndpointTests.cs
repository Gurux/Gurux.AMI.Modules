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

using System.Text;
using System.Text.Json;
using Gurux.DLMS.AMI.Module;
using Gurux.DLMS.AMI.Module.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Checks endpoint policies, cached responses, request validation and module lifecycle integration.</summary>
public sealed class EndpointTests
{
    /// <summary>Checks host scheduling support and authorization for relative module routes.</summary>
    [Fact]
    public void SchedulingPageAndEndpointsUseHostPoliciesAndRelativeRoutes()
    {
        var module = new GXFlagModule();
        Assert.True(module.CanSchedule);
        Assert.Equal("Gurux.DLMS.AMI.Flag", module.Id);
        var builder = Builder();
        Assert.Equal("module.edit", Assert.Single(builder.Pages).Policy);
        Assert.False(builder.Pages[0].Navigation);
        Assert.Equal("module.edit", Assert.Single(builder.Views, view => view.Area == AmiViewArea.Extension).Policy);
        Assert.Contains("module.view", builder.Endpoints.Single(e => e.Pattern == "manufacturers/{flagId}").Policies);
        Assert.Contains("module.edit", builder.Endpoints.Single(e => e.Pattern == "manufacturers").Policies);
        Assert.Contains("module.edit", builder.Endpoints.Single(e => e.Pattern == "manufacturers/{flagId}/default").Policies);
        Assert.All(builder.Endpoints, endpoint =>
        {
            Assert.Equal(endpoint.Pattern == "manufacturers/lookup", endpoint.IsAnonymous);
            Assert.DoesNotContain("/api/", endpoint.Pattern);
        });
        Assert.Empty(builder.OwnedTables);
    }

    /// <summary>Checks HTTP lookup returns one default and reflects committed administrator changes immediately.</summary>
    /// <returns>A task completing after the real endpoint or lifecycle behavior is verified.</returns>
    [Fact]
    public async Task HttpLookupReturnsOneDefaultAndChangesImmediatelyAfterAdministratorSelection()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var http = await InvokeAsync(Builder(), fixture, services, "GET", "manufacturers/{flagId}", "tii");
        Assert.Equal(200, http.Response.StatusCode);
        using var body = JsonDocument.Parse(((MemoryStream)http.Response.Body).ToArray());
        Assert.Equal("Complete Ltd", body.RootElement.GetProperty("name").GetString());
        Assert.False(body.RootElement.TryGetProperty("manufacturers", out _));
        var sparse = fixture.Catalog.GetView().Entries.Single(e => e.FlagId == "TII").Manufacturers.Single(e => e.Name == "Sparse Ltd");
        var changed = await InvokeAsync(Builder(), fixture, services, "PUT", "manufacturers/{flagId}/default", "TII",
            JsonSerializer.Serialize(new { manufacturerId = sparse.Id }));
        Assert.Equal(200, changed.Response.StatusCode);
        var after = await InvokeAsync(Builder(), fixture, services, "GET", "manufacturers/{flagId}", "TII");
        using var result = JsonDocument.Parse(((MemoryStream)after.Response.Body).ToArray());
        Assert.Equal("Sparse Ltd", result.RootElement.GetProperty("name").GetString());
        var reset = await InvokeAsync(Builder(), fixture, services, "PUT", "manufacturers/{flagId}/default", "TII", "{\"manufacturerId\":null}");
        Assert.Equal(200, reset.Response.StatusCode);
        Assert.Equal("Complete Ltd", fixture.Catalog.Find("TII")!.Name);
    }

    /// <summary>Distinguishes malformed identifiers from valid identifiers absent from the catalog.</summary>
    /// <param name="flag">Identifier sent to the lookup endpoint.</param>
    /// <param name="status">Expected HTTP error status.</param>
    /// <returns>A task completing after the real endpoint or lifecycle behavior is verified.</returns>
    [Theory]
    [InlineData("A1C", 400)]
    [InlineData("ZZZ", 404)]
    public async Task InvalidAndMissingFlagsReturnUsefulStatus(string flag, int status)
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var response = await InvokeAsync(Builder(), fixture, services, "GET", "manufacturers/{flagId}", flag);
        Assert.Equal(status, response.Response.StatusCode);
    }

    /// <summary>Rejects malformed or unknown default selections without changing cached results.</summary>
    /// <param name="payload">Invalid administrator update JSON.</param>
    /// <param name="status">Expected rejection status.</param>
    /// <returns>A task completing after the real endpoint or lifecycle behavior is verified.</returns>
    [Theory]
    [InlineData("{}", 400)]
    [InlineData("{\"manufacturerId\":\"unknown\"}", 400)]
    [InlineData("{\"manufacturerId\":42}", 400)]
    [InlineData("{", 400)]
    public async Task InvalidDefaultUpdatesDoNotChangeTheDefault(string payload, int status)
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var response = await InvokeAsync(Builder(), fixture, services, "PUT", "manufacturers/{flagId}/default", "TII", payload);
        Assert.Equal(status, response.Response.StatusCode);
        Assert.Equal("Complete Ltd", fixture.Catalog.Find("TII")!.Name);
    }

    /// <summary>Checks streamed request bounds and JSON content-type requirements.</summary>
    /// <returns>A task completing after the real endpoint or lifecycle behavior is verified.</returns>
    [Fact]
    public async Task ChunkedOversizeUpdateAndUnsupportedContentTypeAreRejected()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var large = await InvokeAsync(Builder(), fixture, services, "PUT", "manufacturers/{flagId}/default", "TII", new string(' ', 4097));
        Assert.Equal(413, large.Response.StatusCode);
        var text = await InvokeAsync(Builder(), fixture, services, "PUT", "manufacturers/{flagId}/default", "TII", "{}", "text/plain");
        Assert.Equal(415, text.Response.StatusCode);
    }

    /// <summary>Loads the activation snapshot without database reads and refreshes through the host scheduling hook.</summary>
    /// <returns>A task completing after the real endpoint or lifecycle behavior is verified.</returns>
    [Fact]
    public async Task ModuleLifecycleLoadsOnceAndExecutesHostScheduledRefresh()
    {
        using var fixture = new CatalogFixture();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var context = Context(fixture.Settings, services);
        var module = new GXFlagModule();
        await module.StartAsync(context, default);
        await module.StartAsync(context, default);
        Assert.Equal(0, fixture.Settings.Reads);
        await module.ExecuteAsync(context, null, default);
        Assert.Equal("Complete Ltd", fixture.Catalog.Find("TII")!.Name);
    }

    /// <summary>Keeps uninitialized catalogs and failed storage updates distinguishable from successful responses.</summary>
    /// <returns>A task completing after the real endpoint or lifecycle behavior is verified.</returns>
    [Fact]
    public async Task UninitializedCatalogAndDatabaseFailureReturnServiceUnavailable()
    {
        using var fixture = new CatalogFixture();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var notReady = await InvokeAsync(Builder(), fixture, services, "GET", "manufacturers/{flagId}", "TII");
        Assert.Equal(503, notReady.Response.StatusCode);
        await fixture.InitializeAsync();
        fixture.Settings.FailWrites = true;
        var unavailable = await InvokeAsync(Builder(), fixture, services, "PUT", "manufacturers/{flagId}/default", "TII", "{\"manufacturerId\":null}");
        Assert.Equal(503, unavailable.Response.StatusCode);
    }

    /// <summary>Collects declarations from the real module under a minimal host configuration.</summary>
    /// <returns>The configured module builder for policy and handler assertions.</returns>
    internal static AmiModuleBuilder Builder()
    {
        var builder = new AmiModuleBuilder("Gurux.DLMS.AMI.Flag", new ConfigurationBuilder().Build(), new MemorySettings());
        new GXFlagModule().Configure(builder);
        return builder;
    }

    /// <summary>Creates an operation context with the fixture's host-like settings snapshot.</summary>
    /// <param name="settings">Serialized state and configuration for the module.</param>
    /// <param name="services">Provider owning the catalog under test.</param>
    /// <returns>A module context for invoking lifecycle hooks and endpoint handlers.</returns>
    internal static AmiModuleContext Context(MemorySettings settings, IServiceProvider services) => new()
    {
        ModuleId = "Gurux.DLMS.AMI.Flag", Services = services, HostServices = services, Settings = settings,
        CancellationToken = default, JsonOptions = new(JsonSerializerDefaults.Web)
    };

    /// <summary>Runs a declared handler with route values and an in-memory HTTP request body.</summary>
    /// <param name="builder">Module declarations containing the target route.</param>
    /// <param name="fixture">Catalog and settings used for the operation.</param>
    /// <param name="services">Provider containing the real catalog instance.</param>
    /// <param name="method">HTTP method selecting the handler.</param>
    /// <param name="pattern">Relative route pattern registered by the module.</param>
    /// <param name="flagId">Manufacturer route identifier, when required.</param>
    /// <param name="payload">Request body text.</param>
    /// <param name="contentType">Declared request content type.</param>
    /// <returns>The HTTP context containing the completed response.</returns>
    internal static async Task<DefaultHttpContext> InvokeAsync(AmiModuleBuilder builder, CatalogFixture fixture, IServiceProvider services,
        string method, string pattern, string flagId = "", string payload = "", string contentType = "application/json")
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        http.Request.Path = "/api/modules/Gurux.DLMS.AMI.Flag/" + pattern.Replace("{flagId}", flagId);
        http.Request.RouteValues["flagId"] = flagId;
        http.Request.ContentType = contentType;
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        http.Response.Body = new MemoryStream();
        await builder.Endpoints.Single(e => e.Pattern == pattern && e.Methods.Contains(method))
            .Handler(new(http, Context(fixture.Settings, services)), default);
        return http;
    }
}
