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

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Runs the real catalog against a controlled public-directory HTTP response and serialized state.</summary>
internal sealed class CatalogFixture : IDisposable
{

    /// <summary>Representative duplicate, sparse and historical manufacturer rows used by catalog tests.</summary>
    public const string InitialFeed = """
        {"Items":[
          {"FlagID":"TII","Company":"Sparse Ltd","Country":"India"},
          {"FlagID":"TII","Company":"Complete Ltd","Country":"India","City":"New Delhi","Address1":"Street","ZIP":"110015"},
          {"FlagID":"NAS","Company":"NAS Instruments OÜ","Country":null},
          {"FlagID":"NAS","Company":"NAS INSTRUMENTS OÜ","Country":"Estonia","City":"Kuressaare"},
          {"FlagID":"ABC","Company":"Historical Ltd"}]}
        """;

    /// <summary>Host settings simulation shared across catalog restarts.</summary>
    public MemorySettings Settings { get; } = new();

    /// <summary>JSON body returned by the next directory request.</summary>
    public string Feed { get; set; } = InitialFeed;

    /// <summary>HTTP status returned by directory requests.</summary>
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    /// <summary>Owned transport serving the controlled directory response.</summary>
    public HttpClient Http { get; }

    /// <summary>Real module-lifetime catalog used by each test.</summary>
    public FlagCatalog Catalog { get; }

    /// <summary>Creates an isolated catalog with its own transport and state store.</summary>
    public CatalogFixture()
    {
        Http = new HttpClient(new Handler(this));
        Catalog = new FlagCatalog(new FlagDirectoryClient(Http));
    }

    /// <summary>Initializes the startup snapshot and runs the first scheduled refresh.</summary>
    /// <returns>A task completing once manufacturer fixtures are available through lookup.</returns>
    public async Task InitializeAsync()
    {
        await Catalog.LoadAsync(Settings, default);
        await Catalog.RefreshAsync(Settings, default);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Catalog.Dispose();
        Http.Dispose();
    }

    /// <summary>Serves directory responses configured by its owning test fixture.</summary>
    /// <param name="fixture">Fixture supplying the response status and JSON body.</param>
    private sealed class Handler(CatalogFixture fixture) : HttpMessageHandler
    {

        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(fixture.Status) { Content = new StringContent(fixture.Feed) });
        }
    }
}
