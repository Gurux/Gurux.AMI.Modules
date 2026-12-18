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


using Gurux.DLMS.AMI.Module;
using Gurux.DLMS.AMI.DeviceProfiles.Help;
using Gurux.UI.Components;
using Gurux.UI.Components.Help;
using Gurux.DLMS.AMI.Module.Enums;
using Gurux.DLMS.AMI.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Private review and publication of anonymous GXC device profiles.</summary>
public sealed class GXDeviceProfilesModule : GXAmiModuleBase
{

    /// <summary>Loads the embedded SVG once for host navigation, matching the OpenApi module convention.</summary>
    private static readonly Lazy<string> _icon = new(() =>
    {
        using var stream = typeof(GXDeviceProfilesModule).Assembly.GetManifestResourceStream("Gurux.DLMS.AMI.DeviceProfiles.assets.DeviceProfiles.svg")
            ?? throw new System.Resources.MissingManifestResourceException();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>Stable identity used for state persistence and host routing.</summary>
    public const string ModuleIdentifier = "Gurux.DLMS.AMI.DeviceProfiles";

    /// <inheritdoc/>
    public override string Id => ModuleIdentifier;

    /// <inheritdoc/>
    public override string Name => Properties.Resources.ModuleName;

    /// <inheritdoc/>
    public override string Description => Properties.Resources.ModuleDescription;

    /// <inheritdoc/>
    public override string Icon => _icon.Value;

    /// <inheritdoc/>
    public override void Configure(AmiModuleBuilder builder)
    {
        builder.AddHelp<GXDeviceProfilesHelpProvider, GXHelpContent>("module.view",
            static (provider, request, token) => provider.GetHelpAsync(new GXHelpRequest(request.Topic, request.Version, request.Culture), token));
        builder.Services.AddSingleton<IGXHelpProvider>(services => services.GetRequiredService<GXDeviceProfilesHelpProvider>());
        builder.AddView<Review>(AmiViewArea.Extension, "module.edit", title: Properties.Resources.ModuleName);
        builder.AddPage<Review>("device-profiles", "module.edit", Properties.Resources.ModuleName, navigation: false);
        if (OperatingSystem.IsBrowser())
        {
            return;
        }
        var options = new ProfileOptions();
        builder.Configuration.GetSection("DeviceProfiles").Bind(options);
        builder.Services.AddSingleton(options);
        builder.Services.AddScoped<ProfileRepository>(services => new(
            services.GetRequiredService<AmiModuleContext>().HostServices.GetRequiredService<IGXAmiModuleStorage>(),
            services.GetRequiredService<AmiModuleContext>().HostServices.GetRequiredService<IGXAmiAtomicOperation>()));
        builder.Services.AddScoped<ProfileSourceStore>(services =>
        {
            var context = services.GetRequiredService<AmiModuleContext>();
            var host = context.HostServices.GetService<IHostEnvironment>();
            var directory = options.SourceDirectory ?? Path.Combine(host?.ContentRootPath ?? AppContext.BaseDirectory, "App_Data", ModuleIdentifier);
            return new ProfileSourceStore(directory);
        });
        builder.Services.AddScoped<ProfileInbox>();
        builder.Services.AddSingleton(new SubmissionRateLimiter(TimeProvider.System));
        builder.Services.AddSingleton(_ => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) });
        builder.Services.AddSingleton<GitHubProfilePublisher>();
        builder.MapPost("submissions", ProfileEndpoints.SubmitAsync).AllowAnonymous();
        builder.MapPost("submission-status", ProfileEndpoints.StatusAsync).AllowAnonymous();
        builder.MapGet("submissions", ProfileEndpoints.ListAsync).RequirePolicy("module.edit");
        builder.MapGet("submissions/{id:guid}", ProfileEndpoints.GetAsync).RequirePolicy("module.edit");
        builder.MapPost("submissions/{id:guid}/review", ProfileEndpoints.ReviewAsync).RequirePolicy("module.edit");
        builder.MapPost("submissions/{id:guid}/publish", ProfileEndpoints.PublishAsync).RequirePolicy("module.edit");
    }

    /// <inheritdoc/>
    public override Task StartAsync(AmiModuleContext context, CancellationToken cancellationToken)
    {
        _ = context.Services.GetRequiredService<ProfileInbox>();
        return Task.CompletedTask;
    }
}
