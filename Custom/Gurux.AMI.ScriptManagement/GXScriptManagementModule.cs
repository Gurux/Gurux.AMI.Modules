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


using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Gurux.AMI.ScriptManagement.Server;
using Gurux.DLMS.AMI.Module;
using Gurux.DLMS.AMI.Module.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Gurux.UI.Components;
using Gurux.UI.Components.Help;
using Gurux.AMI.ScriptManagement.Help;
using Gurux.DLMS.AMI.Services;

namespace Gurux.AMI.ScriptManagement;

/// <summary>Registers script submissions, moderated GitHub publication and module configuration.</summary>
public sealed class GXScriptManagementModule : GXAmiModuleBase
{
    /// <summary>Loads and caches the SVG asset embedded from the module's assets directory.</summary>
    private static readonly Lazy<string> _icon = new(() =>
    {
        using var stream = typeof(GXScriptManagementModule).Assembly.GetManifestResourceStream("Gurux.AMI.ScriptManagement.assets.ScriptManagement.svg")
            ?? throw new System.Resources.MissingManifestResourceException();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <inheritdoc/>
    public override string Id => "Gurux.AMI.ScriptManagement";

    /// <inheritdoc/>
    public override string Name => Properties.Resources.ModuleName;

    /// <summary>Gets the icon resource displayed for the module.</summary>
    public override string Icon => _icon.Value;

    /// <inheritdoc/>
    public override string Description => Properties.Resources.ModuleDescription;

    /// <inheritdoc/>
    public override void Configure(AmiModuleBuilder builder)
    {
        builder.AddHelp<GXScriptManagementHelpProvider, GXHelpContent>("module.view",
            static (provider, request, token) => provider.GetHelpAsync(new GXHelpRequest(request.Topic, request.Version, request.Culture), token));
        builder.Services.AddSingleton<IGXHelpProvider>(services => services.GetRequiredService<GXScriptManagementHelpProvider>());
        builder.AddSettings<ScriptManagementOptions>(1, new Dictionary<int, Func<JsonObject, JsonObject>>
        {
            // The initial typed schema keeps the existing option names and encrypted token.
            [0] = settings => settings
        }, validator: options =>
        {
            if (!string.IsNullOrEmpty(options.GitHubUserName) && !Regex.IsMatch(options.GitHubUserName, "^[A-Za-z0-9][A-Za-z0-9-]{0,38}$"))
            {
                throw new ArgumentException(Properties.Resources.InvalidGitHubUser);
            }
            if (options.GitHubToken?.Length > 8192)
            {
                throw new ArgumentException(Properties.Resources.EncryptedTokenTooLong);
            }
        });
        builder.AddView<Configuration>(AmiViewArea.Configuration, "module.edit");
        builder.AddView<ScriptManagement>(AmiViewArea.Extension, "module.view", title: Properties.Resources.ModuleName);
        builder.AddPage<ScriptManagement>("scripts", "module.view", Properties.Resources.ModuleName, navigation: false);
        if (!OperatingSystem.IsBrowser())
        {
            var storage = builder.Configuration.GetSection("ScriptManagement").Get<ScriptStorageOptions>() ?? new();
            if (storage.MaximumPending is < 1 or > 1000000)
            {
                throw new ArgumentException(Properties.Resources.InvalidMaximumPending);
            }
            builder.Services.AddSingleton(storage);
            builder.Services.AddScoped<ScriptRepository>(services => new(
                services.GetRequiredService<AmiModuleContext>().HostServices.GetRequiredService<IGXAmiModuleStorage>(),
                services.GetRequiredService<AmiModuleContext>().HostServices.GetRequiredService<IGXAmiAtomicOperation>()));
            builder.Services.AddScoped<ScriptSourceStore>(services =>
            {
                var context = services.GetRequiredService<AmiModuleContext>();
                var host = context.HostServices.GetService<IHostEnvironment>();
                var directory = storage.SourceDirectory ?? Path.Combine(host?.ContentRootPath ?? AppContext.BaseDirectory, "App_Data", Id);
                return new ScriptSourceStore(directory);
            });
            builder.Services.AddSingleton<SubmissionRateLimiter>();
            builder.Services.AddSingleton<ScriptCatalogCache>();
            builder.Services.AddHttpClient<GitHubCatalogPublisher>(client => client.Timeout = TimeSpan.FromMinutes(2))
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
            builder.Services.AddScoped<IScriptCatalogPublisher>(services => services.GetRequiredService<GitHubCatalogPublisher>());
            builder.Services.AddScoped<ScriptReviewService>();
            ScriptEndpoints.Configure(builder);
        }
    }

    /// <inheritdoc/>
    public override Task StartAsync(AmiModuleContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsBrowser())
        {
            _ = context.Services.GetRequiredService<ScriptSourceStore>();
        }
        return Task.CompletedTask;
    }
}
