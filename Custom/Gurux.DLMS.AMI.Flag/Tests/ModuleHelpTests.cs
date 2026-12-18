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
using System.Xml.Linq;
using Gurux.UI.Components;
using Gurux.UI.Components.Help;
using Gurux.UI.Components.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Checks module-owned help delivery and packaged SVG proposals.</summary>
public sealed class ModuleHelpTests
{

    /// <summary>Resolves embedded overview/view instructions through the registered provider.</summary>
    /// <returns>A task completing after Markdown has been read and unknown topics checked.</returns>
    [Fact]
    public async Task RegisteredProviderResolvesOwnedTopicsAndRejectsUnknownTopics()
    {
        var builder = EndpointTests.Builder();
        using var services = builder.Services.BuildServiceProvider();
        var provider = services.GetRequiredService<IGXHelpProvider>();
        foreach (var topic in new[] { "module:Gurux.DLMS.AMI.Flag", "module:Gurux.DLMS.AMI.Flag:view" })
        {
            var content = await provider.GetHelpAsync(new GXHelpRequest(topic));
            Assert.NotNull(content);
            Assert.Equal(HelpKind.Markdown, content.Kind);
            Assert.Contains("FLAG", content.Value);
            Assert.Contains("cron", content.Value, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Null(await provider.GetHelpAsync(new GXHelpRequest("module:Other")));
        Assert.Null(await provider.GetHelpAsync(new GXHelpRequest("module:Gurux.DLMS.AMI.Flag:unknown")));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetHelpAsync(new GXHelpRequest("module:Gurux.DLMS.AMI.Flag"), cancelled.Token));
    }

    /// <summary>Checks the module help route returns its Markdown under host authorization.</summary>
    /// <returns>A task completing after the endpoint response is deserialized.</returns>
    [Fact]
    public async Task HelpEndpointReturnsEmbeddedMarkdownAndRequiresModulePolicy()
    {
        var builder = EndpointTests.Builder();
        using var services = builder.Services.BuildServiceProvider();
        var endpoint = builder.Endpoints.Single(e => e.Pattern == "help");
        Assert.Contains("module.view", endpoint.Policies);
        Assert.False(endpoint.IsAnonymous);
        var http = new DefaultHttpContext();
        http.Request.QueryString = new("?topic=module%3AGurux.DLMS.AMI.Flag");
        http.Response.Body = new MemoryStream();
        await endpoint.Handler(new(http, EndpointTests.Context(new MemorySettings(), services)), default);
        Assert.Equal(200, http.Response.StatusCode);
        http.Response.Body.Position = 0;
        var content = await JsonSerializer.DeserializeAsync<GXHelpContent>(http.Response.Body, JsonSerializerOptions.Web);
        Assert.Contains("FLAG", content!.Value);
    }

    /// <summary>Verifies the selected SVG is embedded and available to host module navigation.</summary>
    [Fact]
    public void SelectedSvgIconIsEmbeddedAndExposedByTheModule()
    {
        var module = new GXFlagModule();
        Assert.False(string.IsNullOrWhiteSpace(module.Icon));
        var root = XDocument.Parse(module.Icon).Root!;
        Assert.Equal("http://www.w3.org/2000/svg", root.Name.NamespaceName);
        Assert.Equal("0 0 32 32", root.Attribute("viewBox")!.Value);
        Assert.Contains("#1976D2", module.Icon);
        Assert.DoesNotContain("<script", module.Icon, StringComparison.OrdinalIgnoreCase);
        using var stream = typeof(GXFlagModule).Assembly.GetManifestResourceStream("Gurux.DLMS.AMI.Flag.assets.FlagIcon.svg");
        Assert.NotNull(stream);
    }
}
