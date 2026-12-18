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
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Bunit;
using Gurux.UI.Components;
using Gurux.UI.Components.ContextMenu;
using Gurux.UI.Components.Table;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Exercises the real GXTable context commands, filters and manufacturer dialogs.</summary>
public sealed class FlagTableTests
{
    /// <summary>Keeps compiled filtering compatible with browser runtimes that lack framework inline-array helpers.</summary>
    [Fact]
    public void ModuleDoesNotRequireFrameworkInlineArrayTypes()
    {
        using var stream = File.OpenRead(typeof(FlagAdministration).Assembly.Location);
        using var executable = new PEReader(stream);
        var metadata = executable.GetMetadataReader();
        foreach (var handle in metadata.TypeReferences)
        {
            var reference = metadata.GetTypeReference(handle);
            Assert.False(metadata.GetString(reference.Namespace) == "System.Runtime.CompilerServices" &&
                metadata.GetString(reference.Name).StartsWith("InlineArray", StringComparison.Ordinal),
                "Runtime module must not depend on framework inline-array helpers unavailable in the host browser runtime.");
        }
    }

    /// <summary>Collapses duplicate groups, expands alternatives on demand and retains full context when filtering.</summary>
    /// <returns>A task completing after grouping and duplicate-only filtering are verified.</returns>
    [Fact]
    public async Task DuplicateGroupsExpandAndFiltersKeepAllAlternatives()
    {
        using var fixture = new UiFixture();
        await fixture.Catalog.InitializeAsync();
        var page = fixture.Ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains("Complete Ltd", page.Markup));
        Assert.Equal("false", page.Find("button[data-expand='TII']").GetAttribute("aria-expanded"));
        Assert.DoesNotContain("Sparse Ltd", page.Markup);
        page.Find("button[data-expand='TII']").Click();
        Assert.Equal(2, page.FindAll("#flag-details-TII input[data-manufacturer]").Count);
        page.Find("button[data-expand='TII']").Click();
        Assert.DoesNotContain("Sparse Ltd", page.Markup);
        page.Find("#name-filter").Input("Sparse");
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("#flag-details-TII input[data-manufacturer]").Count));
        Assert.Contains("Complete Ltd", page.Markup);
        Assert.DoesNotContain("Historical Ltd", page.Markup);
        page.Find("#name-filter").Input("");
        page.Find("#multiple-only").Change(true);
        page.WaitForAssertion(() => Assert.DoesNotContain("Historical Ltd", page.Markup));
        Assert.Contains("Complete Ltd", page.Markup);
        page.Find("#multiple-only").Change(false);
        page.WaitForAssertion(() => Assert.Contains("Historical Ltd", page.Markup));
    }

    /// <summary>Keeps singleton summaries compact while allowing their sole manufacturer to be edited.</summary>
    /// <returns>A task completing after the singleton expands and opens its edit dialog.</returns>
    [Fact]
    public async Task SingletonStartsCollapsedAndCanBeEdited()
    {
        using var fixture = new UiFixture();
        await fixture.Catalog.InitializeAsync();
        var page = fixture.Ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains("Historical Ltd", page.Markup));
        Assert.Empty(page.FindAll("input[data-manufacturer]"));
        page.Find("button[data-expand='ABC']").Click();
        await SelectCommandAsync(page, "edit");
        Assert.Equal("Historical Ltd", page.Find("#manufacturer-name").GetAttribute("value"));
    }

    /// <summary>Shows every alternative of a large group together and combines filters against one manufacturer.</summary>
    /// <returns>A task completing after large-group visibility and filter consistency are checked.</returns>
    [Fact]
    public async Task LargeGroupStaysTogetherAndFiltersMatchOneManufacturer()
    {
        using var fixture = new UiFixture();
        fixture.Catalog.Feed = System.Text.Json.JsonSerializer.Serialize(new
        {
            Items = Enumerable.Range(0, 60).Select(index => new
            {
                FlagID = "TII", Company = $"Manufacturer {index:D2}", Country = index == 0 ? "Finland" : "Sweden", City = $"City {60 - index:D2}"
            })
        });
        await fixture.Catalog.InitializeAsync();
        var page = fixture.Ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains("60 manufacturers", page.Markup));
        page.Find("button[data-expand='TII']").Click();
        Assert.Equal(60, page.FindAll("input[data-manufacturer]").Count);
        Assert.Empty(page.FindAll(".pagination .page-item"));
        page.Find("#flag-manufacturers-TII-Address").Click();
        var firstByAddress = fixture.Catalog.Catalog.GetView().Entries.Single().Manufacturers.Single(item => item.City == "City 01");
        Assert.Equal(firstByAddress.Id, page.FindAll("input[data-manufacturer]")[0].GetAttribute("data-manufacturer"));
        page.Find("#name-filter").Input("Manufacturer 01");
        page.Find("#country-filter").Input("Finland");
        page.WaitForAssertion(() => Assert.Equal(0, page.FindComponent<GXTable<FlagGroup>>().Instance.TotalCount));
        page.Find("#country-filter").Input("Sweden");
        page.WaitForAssertion(() => Assert.Equal(60, page.FindAll("input[data-manufacturer]").Count));
        page.Find("button[data-expand='TII']").Click();
        Assert.Empty(page.FindAll("input[data-manufacturer]"));
    }

    /// <summary>Removes a singleton group without invalidating the other rows still rendered by GXTable.</summary>
    /// <returns>A task completing after the singleton disappears while other groups remain visible.</returns>
    [Fact]
    public async Task RemovingSingletonGroupPreservesOtherRows()
    {
        using var fixture = new UiFixture();
        await fixture.Catalog.InitializeAsync();
        var page = fixture.Ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Equal(3, page.FindComponent<GXTable<FlagGroup>>().Instance.TotalCount));
        page.Find("button[data-expand='ABC']").Click();
        await SelectCommandAsync(page, "remove");
        Assert.Contains("Historical Ltd", page.FindComponent<GXDialog>().Markup);
        await page.InvokeAsync(() => page.FindComponent<GXDialog>().Instance.OnOk.InvokeAsync());
        page.WaitForAssertion(() => Assert.Equal(2, page.FindComponent<GXTable<FlagGroup>>().Instance.TotalCount));
        Assert.Null(fixture.Catalog.Catalog.Find("ABC"));
        Assert.Contains("Complete Ltd", page.Markup);
    }

    /// <summary>Pages complete FLAG groups and resets to the first group page when column filters change.</summary>
    /// <returns>A task completing after the filtered page and sorted provider results are verified.</returns>
    [Fact]
    public async Task PagingAndSortingUseWholeFlagGroups()
    {
        using var fixture = new UiFixture();
        fixture.Catalog.Feed = System.Text.Json.JsonSerializer.Serialize(new
        {
            Items = Enumerable.Range(0, 60).SelectMany(index => new[]
            {
                new { FlagID = $"A{(char)('A' + index / 26)}{(char)('A' + index % 26)}", Company = $"Manufacturer {index:D2}" },
                new { FlagID = $"A{(char)('A' + index / 26)}{(char)('A' + index % 26)}", Company = $"Alternative {index:D2}" }
            })
        });
        await fixture.Catalog.InitializeAsync();
        var page = fixture.Ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Equal(50, page.FindAll("button[data-expand]").Count));
        page.FindAll(".pagination .page-item").Single(item => item.TextContent.Trim() == "2").Click();
        page.WaitForAssertion(() => Assert.Equal(10, page.FindAll("button[data-expand]").Count));
        page.Find("button[data-expand='ABY']").Click();
        Assert.Equal(2, page.FindAll("#flag-details-ABY input[data-manufacturer]").Count);
        page.Find("#flag-groups-flagId").Click();
        page.Find("button[data-expand='AAA']").Click();
        Assert.Equal(0, page.FindComponent<GXTable<FlagGroup>>().Instance.CurrentPage);
        page.Find("#name-filter").Input("Manufacturer 5");
        page.WaitForAssertion(() => Assert.Equal(20, page.FindAll("input[data-manufacturer]").Count));
        Assert.Equal(0, page.FindComponent<GXTable<FlagGroup>>().Instance.CurrentPage);
        var provider = page.FindComponent<GXTable<FlagGroup>>().Instance.ItemsProvider!;
        var results = await provider(new GXItemsProviderRequest(0, 2, orderBy: "FlagId", descending: true));
        Assert.Equal(10, results.TotalItemCount);
        Assert.Equal(new[] { "ACH", "ACG" }, results.Items.Select(item => item.FlagId));
        Assert.All(results.Items, group => Assert.Equal(2, group.Manufacturers.Count));
    }

    /// <summary>Closes removal confirmation and shows the empty directory when the last visible record is removed.</summary>
    /// <returns>A task completing after the singleton is removed and remains absent from lookups.</returns>
    [Fact]
    public async Task RemovingLastManufacturerShowsEmptyDirectory()
    {
        using var fixture = new UiFixture();
        fixture.Catalog.Feed = "{\"Items\":[{\"FlagID\":\"ABC\",\"Company\":\"Only manufacturer\"}]}";
        await fixture.Catalog.InitializeAsync();
        var page = fixture.Ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains("Only manufacturer", page.Markup));
        page.Find("button[data-expand='ABC']").Click();
        await SelectCommandAsync(page, "remove");
        await page.InvokeAsync(() => page.FindComponent<GXDialog>().Instance.OnOk.InvokeAsync());
        page.WaitForAssertion(() => Assert.Empty(page.FindComponents<GXDialog>()));
        Assert.Contains("directory is empty", page.Markup);
        Assert.Empty(page.FindComponents<GXTable<FlagManufacturer>>());
        Assert.Null(fixture.Catalog.Catalog.Find("ABC"));
    }

    /// <summary>Combines column filters and keeps canceled edits separate from committed records.</summary>
    /// <returns>A task completing after the dialog is canceled.</returns>
    [Fact]
    public async Task FiltersCombineAndCancelDiscardsDraft()
    {
        using var fixture = new UiFixture();
        await fixture.Catalog.InitializeAsync();
        var page = fixture.Ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Equal(3, page.FindComponent<GXTable<FlagGroup>>().Instance.TotalCount));
        page.Find("#flag-filter").Input("tii");
        page.Find("#name-filter").Input("complete");
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("input[data-manufacturer]").Count));
        await SelectCommandAsync(page, "edit");
        page.Find("#manufacturer-name").Input("Discard this name");
        Assert.Equal("Complete Ltd", fixture.Catalog.Catalog.Find("TII")!.Name);
        await page.InvokeAsync(() => page.FindComponent<GXDialog>().Instance.OnCancel.InvokeAsync());
        Assert.Empty(page.FindComponents<GXDialog>());
        Assert.Contains("Complete Ltd", page.Markup);
    }

    /// <summary>Saves edited details through the endpoint and confirms removal in a separate dialog.</summary>
    /// <returns>A task completing after the removed record stays absent on refresh.</returns>
    [Fact]
    public async Task EditAndRemoveDialogsCommitOnlyOnConfirmation()
    {
        using var fixture = new UiFixture();
        await fixture.Catalog.InitializeAsync();
        var page = fixture.Ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains("Complete Ltd", page.Markup));
        page.Find("#flag-filter").Input("TII");
        await SelectCommandAsync(page, "edit");
        page.Find("#manufacturer-name").Input("Local manufacturer");
        await page.InvokeAsync(() => page.FindComponent<GXDialog>().Instance.OnOk.InvokeAsync());
        page.WaitForAssertion(() => Assert.Empty(page.FindComponents<GXDialog>()));
        Assert.Equal("Local manufacturer", fixture.Catalog.Catalog.Find("TII")!.Name);
        await SelectCommandAsync(page, "remove");
        Assert.Contains("Local manufacturer", page.FindComponent<GXDialog>().Markup);
        Assert.NotEmpty(page.FindComponent<GXDialog>().FindAll("dl"));
        await page.InvokeAsync(() => page.FindComponent<GXDialog>().Instance.OnCancel.InvokeAsync());
        Assert.Equal("Local manufacturer", fixture.Catalog.Catalog.Find("TII")!.Name);
        await SelectCommandAsync(page, "remove");
        await page.InvokeAsync(() => page.FindComponent<GXDialog>().Instance.OnOk.InvokeAsync());
        page.WaitForAssertion(() => Assert.Empty(page.FindComponents<GXDialog>()));
        Assert.Equal("Sparse Ltd", fixture.Catalog.Catalog.Find("TII")!.Name);
        await fixture.Catalog.Catalog.RefreshAsync(fixture.Catalog.Settings, default);
        Assert.DoesNotContain(fixture.Catalog.Catalog.GetView().Entries.SelectMany(e => e.Manufacturers), e => e.Name == "Complete Ltd");
    }

    /// <summary>Keeps failed edits visible for retry without publishing uncommitted details.</summary>
    /// <returns>A task completing after the failed save is displayed inside the dialog.</returns>
    [Fact]
    public async Task FailedSaveKeepsDialogOpenAndCatalogUnchanged()
    {
        using var fixture = new UiFixture();
        await fixture.Catalog.InitializeAsync();
        var page = fixture.Ui.Render<FlagAdministration>();
        page.WaitForAssertion(() => Assert.Contains("Complete Ltd", page.Markup));
        page.Find("#flag-filter").Input("TII");
        await SelectCommandAsync(page, "edit");
        page.Find("#manufacturer-name").Input("Unsaved name");
        fixture.Catalog.Settings.FailWrites = true;
        await page.InvokeAsync(() => page.FindComponent<GXDialog>().Instance.OnOk.InvokeAsync());
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindComponent<GXDialog>().FindAll("[role=alert]")));
        Assert.Equal("Complete Ltd", fixture.Catalog.Catalog.Find("TII")!.Name);
    }

    /// <summary>Selects the first visible manufacturer and activates a real registered context command.</summary>
    /// <param name="page">Rendered administration component.</param>
    /// <param name="id">Context command identity.</param>
    /// <returns>A task completing after the command opens its dialog.</returns>
    private static async Task SelectCommandAsync(IRenderedComponent<FlagAdministration> page, string id)
    {
        page.Find("table[id^='flag-manufacturers-'] tbody tr").Click();
        page.WaitForAssertion(() => Assert.Contains(page.FindComponents<GXContextMenuItem>(), item => item.Instance.Id == id));
        var command = page.FindComponents<GXContextMenuItem>().Single(item => item.Instance.Id == id);
        await page.InvokeAsync(() => command.Instance.ClickAsync());
        page.WaitForAssertion(() => Assert.Single(page.FindComponents<GXDialog>()));
    }

    /// <summary>Owns isolated UI services and routes HTTP requests through the real module handlers.</summary>
    private sealed class UiFixture : IDisposable
    {
        /// <summary>Catalog, directory feed and settings for the test.</summary>
        public CatalogFixture Catalog { get; } = new();

        /// <summary>Rendered component environment with module editing permission.</summary>
        public BunitContext Ui { get; } = new();

        /// <summary>Services shared by endpoint requests.</summary>
        private readonly ServiceProvider _services;

        /// <summary>Owned HTTP client used by the component.</summary>
        private readonly HttpClient _http;

        /// <summary>Configures real table rendering, browser interop and authorized context commands.</summary>
        public UiFixture()
        {
            _services = new ServiceCollection().AddSingleton(Catalog.Catalog).BuildServiceProvider();
            _http = new HttpClient(new Handler(Catalog, _services)) { BaseAddress = new("https://ami.example/") };
            Ui.JSInterop.Mode = JSRuntimeMode.Loose;
            var authorization = Ui.AddAuthorization();
            authorization.SetAuthorized("administrator");
            authorization.SetPolicies("module.edit");
            Ui.Services.AddSingleton(_http);
            Ui.Services.AddSingleton<IGXLocalStorage>(new GXLocalStorage(null, null));
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Ui.Dispose();
            _http.Dispose();
            _services.Dispose();
            Catalog.Dispose();
        }
    }

    /// <summary>Bridges browser requests to actual endpoint handlers without external networking.</summary>
    /// <param name="fixture">Shared directory catalog and storage.</param>
    /// <param name="services">Services supplying the catalog.</param>
    private sealed class Handler(CatalogFixture fixture, IServiceProvider services) : HttpMessageHandler
    {
        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var parts = request.RequestUri!.AbsolutePath.Split('/');
            var result = parts.Contains("items")
                ? await ManufacturerEndpointTests.InvokeAsync(fixture, services, request.Method.Method, parts[5], parts[7],
                    request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken))
                : await EndpointTests.InvokeAsync(EndpointTests.Builder(), fixture, services, "GET", "manufacturers");
            return new HttpResponseMessage((HttpStatusCode)result.Response.StatusCode)
            {
                Content = new ByteArrayContent(((MemoryStream)result.Response.Body).ToArray())
            };
        }
    }
}
