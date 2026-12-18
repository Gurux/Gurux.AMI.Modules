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

using System.Text.Json;
using Gurux.DLMS.AMI.Module;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Exercises the public manufacturer lookup contract without downloading data or accessing host state on reads.</summary>
public sealed class PublicLookupTests
{

    /// <summary>Declares only the new read-only lookup anonymous while retaining all existing policy requirements.</summary>
    [Fact]
    public void OnlyPublicLookupIsDeclaredAnonymous()
    {
        var builder = EndpointTests.Builder();
        var lookup = Assert.Single(builder.Endpoints, endpoint => endpoint.Pattern == "manufacturers/lookup");
        Assert.True(lookup.IsAnonymous);
        Assert.Empty(lookup.Policies);
        Assert.Equal(new[] { "GET" }, lookup.Methods);
        Assert.All(builder.Endpoints.Where(endpoint => endpoint != lookup), endpoint => Assert.False(endpoint.IsAnonymous));
    }

    /// <summary>Retrieves the cached default by FLAG ID and all exact normalized manufacturer name matches.</summary>
    /// <param name="query">Encoded query selecting one supported lookup criterion.</param>
    /// <param name="name">Manufacturer name expected in the public response.</param>
    /// <returns>A task completing after the response shape and absence of persistent-state reads are verified.</returns>
    [Theory]
    [InlineData("?flagId=%20tii%20", "Complete Ltd")]
    [InlineData("?name=complete%20ltd", "Complete Ltd")]
    [InlineData("?name=%20NAS%20%20instruments%20o%C3%BC%20", "NAS INSTRUMENTS OÜ")]
    [InlineData("?name=sparse%20ltd", "Sparse Ltd")]
    public async Task LooksUpDefaultOrExactNormalizedNameFromCache(string query, string name)
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var reads = fixture.Settings.Reads;
        var response = await InvokeAsync(fixture, query);
        Assert.Equal(200, response.Response.StatusCode);
        using var json = Body(response);
        var item = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal(name, item.GetProperty("name").GetString());
        Assert.True(item.TryGetProperty("flagId", out _));
        Assert.False(item.TryGetProperty("administratorSelected", out _));
        Assert.False(item.TryGetProperty("lastError", out _));
        Assert.Equal(reads, fixture.Settings.Reads);
    }

    /// <summary>Returns every same-name manufacturer across FLAG IDs without substring matches or duplicate-name loss.</summary>
    /// <returns>A task completing after deterministic complete name matches are checked.</returns>
    [Fact]
    public async Task NameCanMatchMultipleFlagIdsWithoutReturningPartialNames()
    {
        using var fixture = new CatalogFixture
        {
            Feed = """{"Items":[{"FlagID":"DEF","Company":"Example Ltd"},{"FlagID":"ABC","Company":"EXAMPLE LTD"},{"FlagID":"GHI","Company":"Example Ltd Devices"}]}"""
        };
        await fixture.InitializeAsync();
        var response = await InvokeAsync(fixture, "?name=example%20ltd");
        Assert.Equal(200, response.Response.StatusCode);
        using var json = Body(response);
        Assert.Equal(new[] { "ABC", "DEF" }, json.RootElement.EnumerateArray().Select(item => item.GetProperty("flagId").GetString()));
    }

    /// <summary>Rejects missing, duplicate and ambiguous criteria and distinguishes a valid missing manufacturer.</summary>
    /// <param name="query">Query string sent to the public endpoint.</param>
    /// <param name="status">Expected validation or missing-result status.</param>
    /// <returns>A task completing after the rejected query's HTTP response is checked.</returns>
    [Theory]
    [InlineData("", 400)]
    [InlineData("?flagId=", 400)]
    [InlineData("?name=%20", 400)]
    [InlineData("?flagId=TII&name=Complete%20Ltd", 400)]
    [InlineData("?flagId=TII&flagId=NAS", 400)]
    [InlineData("?name=Complete%20Ltd&name=Sparse%20Ltd", 400)]
    [InlineData("?flagId=A1C", 400)]
    [InlineData("?flagId=ZZZ", 404)]
    [InlineData("?name=Unknown", 404)]
    [InlineData("?name=Complete", 404)]
    public async Task InvalidAndMissingQueriesReturnAppropriateStatus(string query, int status)
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var response = await InvokeAsync(fixture, query);
        Assert.Equal(status, response.Response.StatusCode);
    }

    /// <summary>Rejects oversized names and reports catalog startup availability without querying persistence.</summary>
    /// <returns>A task completing after query bounds and unloaded-state responses are checked.</returns>
    [Fact]
    public async Task NameLengthIsBoundedAndUninitializedCatalogReturnsUnavailable()
    {
        using var fixture = new CatalogFixture();
        Assert.Equal(503, (await InvokeAsync(fixture, "?flagId=TII")).Response.StatusCode);
        await fixture.InitializeAsync();
        Assert.Equal(400, (await InvokeAsync(fixture, "?name=" + new string('a', 4097))).Response.StatusCode);
        Assert.Equal(0, fixture.Settings.Reads);
    }

    /// <summary>Uses the committed name and default indexes after edits, failed saves and removal.</summary>
    /// <returns>A task completing after successful mutations are visible and failed mutations remain invisible.</returns>
    [Fact]
    public async Task LookupReflectsOnlyCommittedDefaultsEditsAndRemovals()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var sparse = fixture.Catalog.GetView().Entries.Single(group => group.FlagId == "TII").Manufacturers.Single(item => item.Name == "Sparse Ltd");
        await fixture.Catalog.SetDefaultAsync(fixture.Settings, "TII", sparse.Id, default);
        using (var json = Body(await InvokeAsync(fixture, "?flagId=TII")))
        {
            Assert.Equal("Sparse Ltd", Assert.Single(json.RootElement.EnumerateArray()).GetProperty("name").GetString());
        }
        await fixture.Catalog.UpdateManufacturerAsync(fixture.Settings, "TII", sparse.Id, sparse with { Name = "Renamed Company" }, default);
        Assert.Equal(404, (await InvokeAsync(fixture, "?name=Sparse%20Ltd")).Response.StatusCode);
        Assert.Equal(200, (await InvokeAsync(fixture, "?name=renamed%20company")).Response.StatusCode);
        fixture.Settings.FailWrites = true;
        await Assert.ThrowsAsync<IOException>(() => fixture.Catalog.UpdateManufacturerAsync(fixture.Settings, "TII", sparse.Id, sparse with { Name = "Uncommitted" }, default));
        Assert.Equal(404, (await InvokeAsync(fixture, "?name=Uncommitted")).Response.StatusCode);
        Assert.Equal(200, (await InvokeAsync(fixture, "?name=Renamed%20Company")).Response.StatusCode);
        fixture.Settings.FailWrites = false;
        await fixture.Catalog.RemoveManufacturerAsync(fixture.Settings, "TII", sparse.Id, default);
        Assert.Equal(404, (await InvokeAsync(fixture, "?name=Renamed%20Company")).Response.StatusCode);
    }

    /// <summary>Invokes the declared anonymous handler using the fixture's committed module context.</summary>
    /// <param name="fixture">Initialized or intentionally unloaded catalog fixture.</param>
    /// <param name="query">Query string supplied by the anonymous caller.</param>
    /// <returns>The completed HTTP response context.</returns>
    private static async Task<DefaultHttpContext> InvokeAsync(CatalogFixture fixture, string query)
    {
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var http = new DefaultHttpContext();
        http.Request.Method = "GET";
        http.Request.QueryString = new QueryString(query);
        http.Response.Body = new MemoryStream();
        var endpoint = EndpointTests.Builder().Endpoints.Single(item => item.Pattern == "manufacturers/lookup");
        await endpoint.Handler(new AmiModuleRequest(http, EndpointTests.Context(fixture.Settings, services)), default);
        return http;
    }

    /// <summary>Parses the completed JSON response before its owning test disposes the document.</summary>
    /// <param name="http">Context containing an in-memory JSON response body.</param>
    /// <returns>A JSON document owned by the caller.</returns>
    private static JsonDocument Body(DefaultHttpContext http) => JsonDocument.Parse(((MemoryStream)http.Response.Body).ToArray());
}