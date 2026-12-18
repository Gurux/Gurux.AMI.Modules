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
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Verifies protected manufacturer edit and removal endpoints against real catalog state.</summary>
public sealed class ManufacturerEndpointTests
{
    /// <summary>Commits edits and removals and returns the resulting administrator catalog.</summary>
    /// <returns>A task completing after the endpoint responses and catalog are verified.</returns>
    [Fact]
    public async Task EditAndRemoveUseProtectedRoutesAndReturnCommittedViews()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var original = fixture.Catalog.Find("TII")!;
        var endpoints = EndpointTests.Builder().Endpoints.Where(e => e.Pattern.EndsWith("/items/{manufacturerId}"));
        Assert.Equal(2, endpoints.Count());
        Assert.All(endpoints, e => Assert.Contains("module.edit", e.Policies));
        var edited = await InvokeAsync(fixture, services, "PUT", "TII", original.Id,
            JsonSerializer.Serialize(original with { Name = "Edited locally" }));
        Assert.Equal(200, edited.Response.StatusCode);
        Assert.Contains("Edited locally", Encoding.UTF8.GetString(((MemoryStream)edited.Response.Body).ToArray()));
        var removed = await InvokeAsync(fixture, services, "DELETE", "TII", original.Id);
        Assert.Equal(200, removed.Response.StatusCode);
        Assert.Equal("Sparse Ltd", fixture.Catalog.Find("TII")!.Name);
        var missing = await InvokeAsync(fixture, services, "PUT", "TII", original.Id, JsonSerializer.Serialize(original));
        Assert.Equal(404, missing.Response.StatusCode);
    }

    /// <summary>Rejects malformed or oversized bodies and invalid manufacturer details.</summary>
    /// <param name="payload">JSON or malformed request body.</param>
    /// <param name="contentType">Declared media type.</param>
    /// <param name="status">Expected HTTP error status.</param>
    /// <returns>A task completing after validation and unchanged state are verified.</returns>
    [Theory]
    [InlineData("{", "application/json", 400)]
    [InlineData("null", "application/json", 400)]
    [InlineData("{}", "application/json", 400)]
    [InlineData("{}", "text/plain", 415)]
    public async Task InvalidEditsAreRejected(string payload, string contentType, int status)
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var original = fixture.Catalog.Find("TII")!;
        var response = await InvokeAsync(fixture, services, "PUT", "TII", original.Id, payload, contentType);
        Assert.Equal(status, response.Response.StatusCode);
        Assert.Equal(original, fixture.Catalog.Find("TII"));
        var oversized = await InvokeAsync(fixture, services, "PUT", "TII", original.Id, new string(' ', 65537));
        Assert.Equal(413, oversized.Response.StatusCode);
    }

    /// <summary>Invokes a manufacturer mutation handler with host-populated route values.</summary>
    /// <param name="fixture">Catalog and settings shared with the endpoint.</param>
    /// <param name="services">Services supplying the real catalog.</param>
    /// <param name="method">PUT or DELETE.</param>
    /// <param name="flagId">Owning FLAG ID.</param>
    /// <param name="manufacturerId">Stable manufacturer source identity.</param>
    /// <param name="payload">Edit request JSON, or an empty removal body.</param>
    /// <param name="contentType">Request content type.</param>
    /// <returns>The completed HTTP response context.</returns>
    internal static async Task<DefaultHttpContext> InvokeAsync(CatalogFixture fixture, IServiceProvider services,
        string method, string flagId, string manufacturerId, string payload = "", string contentType = "application/json")
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        http.Request.RouteValues["flagId"] = flagId;
        http.Request.RouteValues["manufacturerId"] = manufacturerId;
        http.Request.ContentType = contentType;
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        http.Response.Body = new MemoryStream();
        await EndpointTests.Builder().Endpoints.Single(e => e.Pattern == "manufacturers/{flagId}/items/{manufacturerId}" && e.Methods.Contains(method))
            .Handler(new AmiModuleRequest(http, EndpointTests.Context(fixture.Settings, services)), default);
        return http;
    }
}
