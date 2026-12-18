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
using System.Net.Http.Json;
using Bunit;
using Gurux.UI.Components;
using Gurux.UI.Components.Table;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.DLMS.AMI.DeviceProfiles.Tests;

/// <summary>Verifies real GXTable paging, server search and source-on-selection behavior.</summary>
public sealed class ReviewTests
{

    /// <summary>Requests metadata pages individually and restarts paging for server-side search.</summary>
    [Fact]
    public void PagingAndSearchRequestOnlyVisibleMetadata()
    {
        using var handler = new Handler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://ami.example/") };
        using var ui = CreateContext(http);
        var page = ui.Render<Review>();
        page.WaitForAssertion(() => Assert.Equal(50, page.FindAll("tbody tr").Count));
        Assert.Single(handler.Requests);
        Assert.Contains("offset=0&limit=50", handler.Requests[0].Query);
        Assert.DoesNotContain("SANITIZED-SOURCE", page.Markup);
        page.FindAll(".pagination .page-item").Single(item => item.TextContent.Trim() == "2").Click();
        page.WaitForAssertion(() => Assert.Equal(50, page.FindComponent<GXTable<ProfileSubmission>>().Instance.CurrentPage * 50));
        Assert.Contains("offset=50&limit=50", handler.Requests.Last().Query);
        page.Find("#profile-search").Input("Model 59");
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));
        Assert.Contains("offset=0&limit=50", handler.Requests.Last().Query);
        Assert.Equal("Model 59", QueryHelpers.ParseQuery(handler.Requests.Last().Query)["search"]);
        Assert.All(handler.Requests, request => Assert.EndsWith("/submissions", request.AbsolutePath));
    }

    /// <summary>Fetches a single selected source without downloading sources for the other visible metadata rows.</summary>
    [Fact]
    public void ReviewSelectionLoadsOnlySelectedSource()
    {
        using var handler = new Handler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://ami.example/") };
        using var ui = CreateContext(http);
        var page = ui.Render<Review>();
        page.WaitForAssertion(() => Assert.Equal(50, page.FindAll("tbody tr").Count));
        Assert.Single(handler.Requests);
        page.Find("tbody button").Click();
        page.WaitForAssertion(() => Assert.Contains("SANITIZED-SOURCE", page.Find("pre").TextContent));
        Assert.Equal(2, handler.Requests.Count);
        Assert.EndsWith("/" + handler.Items[0].Id, handler.Requests[1].AbsolutePath);
        Assert.Contains("Approve", page.Markup);
        Assert.Contains("Reject", page.Markup);
        Assert.DoesNotContain("Create GitHub pull request", page.Markup);
    }

    /// <summary>Configures browser interop and the services used by the real Gurux table.</summary>
    /// <param name="http">HTTP client recording component requests.</param>
    /// <returns>A context owned by the calling test.</returns>
    private static BunitContext CreateContext(HttpClient http)
    {
        var ui = new BunitContext();
        ui.JSInterop.Mode = JSRuntimeMode.Loose;
        ui.AddAuthorization().SetAuthorized("reviewer");
        ui.Services.AddSingleton(http);
        ui.Services.AddSingleton<IGXLocalStorage>(new GXLocalStorage(null, null));
        return ui;
    }

    /// <summary>Returns paged metadata or one source, recording every requested URI.</summary>
    private sealed class Handler : HttpMessageHandler
    {

        /// <summary>Metadata fixtures whose source is included only by the single-item route.</summary>
        public ProfileSubmission[] Items { get; } = Enumerable.Range(0, 60).Select(index => new ProfileSubmission
        {
            Id = Guid.NewGuid(),
            SubmittedAt = DateTimeOffset.UtcNow,
            Profile = new ValidatedProfile("Manufacturer", "Model " + index, "", "HDLC", "None", "", "SANITIZED-SOURCE", "profiles/model-" + index + ".gxc", "hash")
        }).ToArray();

        /// <summary>URIs observed in request order.</summary>
        public List<Uri> Requests { get; } = [];

        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);
            if (Guid.TryParse(uri.Segments.Last(), out var id))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Items.Single(item => item.Id == id)) });
            }
            var query = QueryHelpers.ParseQuery(uri.Query);
            var offset = int.Parse(query["offset"]!);
            var limit = int.Parse(query["limit"]!);
            var search = query["search"].ToString();
            var matches = Items.Where(item => item.Profile.Model.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
            var rows = matches.Skip(offset).Take(limit).Select(item => item with { Profile = item.Profile with { Gxc = "" } });
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(rows.ToArray()) };
            response.Headers.Add("X-Total-Count", matches.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return Task.FromResult(response);
        }
    }
}
