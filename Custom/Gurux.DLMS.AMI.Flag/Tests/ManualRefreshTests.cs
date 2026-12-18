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
using Bunit;
using Gurux.UI.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Verifies manual synchronization through the administrator page and real module endpoints.</summary>
public sealed class ManualRefreshTests
{
    /// <summary>Downloads manufacturer data on demand and displays it without waiting for cron.</summary>
    /// <returns>A task completing after the page reflects the refreshed directory.</returns>
    [Fact]
    public async Task CheckManuallyRefreshesTheDirectoryAndViewAutomatically()
    {
        using var fixture = new CatalogFixture();
        await fixture.Catalog.LoadAsync(fixture.Settings, default);
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        using var http = new HttpClient(new Handler(fixture, services)) { BaseAddress = new("https://ami.example/") };
        using var ui = new BunitContext();
        ui.JSInterop.Mode = JSRuntimeMode.Loose;
        ui.Services.AddSingleton<IGXLocalStorage>(new GXLocalStorage(null, null));
        ui.Services.AddSingleton(http);
        var page = ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains("empty", page.Markup));
        var buttons = page.FindAll("button");
        Assert.Equal("(Check manually)", buttons[0].TextContent.Trim());
        Assert.Single(buttons);
        Assert.Contains("btn-link", buttons[0].ClassList);
        buttons[0].Click();
        page.WaitForAssertion(() => Assert.Contains("Complete Ltd", page.Markup));
        Assert.NotNull(fixture.Catalog.GetView().LastSuccess);
    }

    /// <summary>Requires editing permission and retains cached manufacturers when a download fails.</summary>
    /// <returns>A task completing after the failed refresh response and cached state are verified.</returns>
    [Fact]
    public async Task RefreshRequiresEditPermissionAndPreservesCatalogOnFailure()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        fixture.Status = HttpStatusCode.ServiceUnavailable;
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var builder = EndpointTests.Builder();
        Assert.Contains("module.edit", builder.Endpoints.Single(e => e.Pattern == "manufacturers/refresh").Policies);
        var response = await EndpointTests.InvokeAsync(builder, fixture, services, "POST", "manufacturers/refresh");
        Assert.Equal(503, response.Response.StatusCode);
        Assert.Equal("Complete Ltd", fixture.Catalog.Find("TII")!.Name);
        Assert.NotNull(fixture.Catalog.GetView().LastError);
    }

    /// <summary>Routes component HTTP requests through the actual module endpoint handlers.</summary>
    /// <param name="fixture">Catalog and settings shared with the endpoints.</param>
    /// <param name="services">Services supplying the catalog.</param>
    private sealed class Handler(CatalogFixture fixture, IServiceProvider services) : HttpMessageHandler
    {
        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var pattern = request.Method == HttpMethod.Post ? "manufacturers/refresh" : "manufacturers";
            var result = await EndpointTests.InvokeAsync(EndpointTests.Builder(), fixture, services, request.Method.Method, pattern);
            return new HttpResponseMessage((HttpStatusCode)result.Response.StatusCode)
            {
                Content = new ByteArrayContent(((MemoryStream)result.Response.Body).ToArray())
            };
        }
    }
}
