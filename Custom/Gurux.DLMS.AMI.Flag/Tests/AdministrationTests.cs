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

/// <summary>Checks searching and default selection through the real administration component and endpoints.</summary>
public sealed class AdministrationTests
{
    /// <summary>Filters the displayed manufacturers and persists the selected client-facing default.</summary>
    /// <returns>A task completing after explicit and automatic default selection are verified.</returns>
    [Fact]
    public async Task AdminCanSearchAndSelectTheDefaultUsedBySubsequentClientLookups()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        using var http = new HttpClient(new ModuleHandler(fixture, services)) { BaseAddress = new("https://ami.example/") };
        using var ui = new BunitContext();
        ui.JSInterop.Mode = JSRuntimeMode.Loose;
        ui.Services.AddSingleton<IGXLocalStorage>(new GXLocalStorage(null, null));
        ui.Services.AddSingleton(http);
        var page = ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains("Complete Ltd", page.Markup));
        Assert.Empty(page.FindAll("#flag-search"));
        page.Find("#flag-filter").Input("TII");
        Assert.DoesNotContain("Historical Ltd", page.Markup);
        var sparse = fixture.Catalog.GetView().Entries.Single(e => e.FlagId == "TII").Manufacturers.Single(e => e.Name == "Sparse Ltd");
        page.Find($"input[data-manufacturer='{sparse.Id}']").Change(true);
        page.WaitForAssertion(() => Assert.Equal("Sparse Ltd", fixture.Catalog.Find("TII")!.Name));
        page.WaitForAssertion(() => Assert.True(page.Find($"input[data-manufacturer='{sparse.Id}']").HasAttribute("checked")));
        page.Find("button[data-automatic='TII']").Click();
        page.WaitForAssertion(() => Assert.Equal("Complete Ltd", fixture.Catalog.Find("TII")!.Name));
    }

    /// <summary>Explains manual loading and scheduling when no manufacturers have been imported.</summary>
    [Fact]
    public void EmptyDirectoryExplainsHowToPopulateIt()
    {
        using var ui = new BunitContext();
        ui.JSInterop.Mode = JSRuntimeMode.Loose;
        ui.Services.AddSingleton<IGXLocalStorage>(new GXLocalStorage(null, null));
        ui.Services.AddSingleton(new HttpClient(new EmptyHandler()) { BaseAddress = new("https://ami.example/") });
        var page = ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains("cron", page.Markup, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Offers Set default only for multiple alternatives and preserves the chosen default across refreshes.</summary>
    /// <param name="flagId">FLAG ID with one or more manufacturer alternatives.</param>
    /// <param name="canSetDefault">Whether the group has multiple manufacturers.</param>
    /// <returns>A task completing after button visibility or a saved default is verified.</returns>
    [Theory]
    [InlineData("TII", true)]
    [InlineData("ABC", false)]
    public async Task SetDefaultIsOfferedOnlyForMultipleManufacturers(string flagId, bool canSetDefault)
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var original = fixture.Catalog.Find(flagId)!;
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        using var http = new HttpClient(new ModuleHandler(fixture, services)) { BaseAddress = new("https://ami.example/") };
        using var ui = new BunitContext();
        ui.JSInterop.Mode = JSRuntimeMode.Loose;
        ui.Services.AddSingleton<IGXLocalStorage>(new GXLocalStorage(null, null));
        ui.Services.AddSingleton(http);
        var page = ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains(original.Name, page.Markup));
        foreach (var expand in page.FindAll($"button[data-expand='{flagId}']"))
        {
            expand.Click();
        }
        if (!canSetDefault)
        {
            Assert.Empty(page.FindAll($"button[data-pin='{flagId}']"));
            return;
        }
        var setDefault = page.Find($"button[data-pin='{flagId}']");
        Assert.Equal("Set default", setDefault.TextContent.Trim());
        setDefault.Click();
        page.WaitForAssertion(() => Assert.True(fixture.Catalog.GetView().Entries.Single(e => e.FlagId == flagId).AdministratorSelected));
        fixture.Feed = System.Text.Json.JsonSerializer.Serialize(new
        {
            Items = new[] { new { FlagID = flagId, Company = "New fullest manufacturer", Address1 = "One", Address2 = "Two", ZIP = "12345",
                City = "City", CountryRegion = "State", Country = "Country", Region = "Region", url = "https://example.org" } }
        });
        await fixture.Catalog.RefreshAsync(fixture.Settings, default);
        Assert.Equal(original.Id, fixture.Catalog.Find(flagId)!.Id);
    }

    /// <summary>Retains the committed default and restores radio selection after a failed save.</summary>
    /// <returns>A task completing after the failure and native control state are checked.</returns>
    [Fact]
    public async Task FailedSaveRestoresRadioButtonsToCommittedDefault()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        using var http = new HttpClient(new ModuleHandler(fixture, services, failUpdates: true)) { BaseAddress = new("https://ami.example/") };
        using var ui = new BunitContext();
        ui.JSInterop.Mode = JSRuntimeMode.Loose;
        ui.Services.AddSingleton<IGXLocalStorage>(new GXLocalStorage(null, null));
        ui.Services.AddSingleton(http);
        var page = ui.Render<FlagAdministration>();
        var original = fixture.Catalog.Find("TII")!;
        var sparse = fixture.Catalog.GetView().Entries.Single(e => e.FlagId == "TII").Manufacturers.Single(e => e.Name == "Sparse Ltd");
        page.WaitForAssertion(() => Assert.Contains("Complete Ltd", page.Markup));
        page.Find("button[data-expand='TII']").Click();
        // Model the native browser state change that precedes the HTTP save.
        ((AngleSharp.Html.Dom.IHtmlInputElement)page.Find($"input[data-manufacturer='{original.Id}']")).IsChecked = false;
        ((AngleSharp.Html.Dom.IHtmlInputElement)page.Find($"input[data-manufacturer='{sparse.Id}']")).IsChecked = true;
        page.Find($"input[data-manufacturer='{sparse.Id}']").Change(true);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[role=alert]")));
        Assert.Equal(original.Id, fixture.Catalog.Find("TII")!.Id);
        Assert.True(((AngleSharp.Html.Dom.IHtmlInputElement)page.Find($"input[data-manufacturer='{original.Id}']")).IsChecked);
        Assert.False(((AngleSharp.Html.Dom.IHtmlInputElement)page.Find($"input[data-manufacturer='{sparse.Id}']")).IsChecked);
    }

    /// <summary>Routes component requests to the real catalog endpoints with an optional simulated write failure.</summary>
    /// <param name="fixture">Catalog and settings for the requests.</param>
    /// <param name="services">Services supplying the shared catalog.</param>
    /// <param name="failUpdates">Whether PUT requests return a storage failure.</param>
    private sealed class ModuleHandler(CatalogFixture fixture, IServiceProvider services, bool failUpdates = false) : HttpMessageHandler
    {

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (failUpdates && request.Method == HttpMethod.Put)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            var parts = request.RequestUri!.AbsolutePath.Split('/');
            var isDefault = request.Method == HttpMethod.Put;
            var result = await EndpointTests.InvokeAsync(EndpointTests.Builder(), fixture, services, request.Method.Method,
                isDefault ? "manufacturers/{flagId}/default" : "manufacturers", isDefault ? parts[5] : "",
                request.Content == null ? "" : await request.Content.ReadAsStringAsync(token));
            return new HttpResponseMessage((HttpStatusCode)result.Response.StatusCode)
            {
                Content = new ByteArrayContent(((MemoryStream)result.Response.Body).ToArray())
            };
        }
    }

    /// <summary>Returns a valid empty catalog for the first-installation view.</summary>
    private sealed class EmptyHandler : HttpMessageHandler
    {

        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"entries\":[],\"lastAttempt\":null,\"lastSuccess\":null,\"lastError\":null}")
            });
    }
}
