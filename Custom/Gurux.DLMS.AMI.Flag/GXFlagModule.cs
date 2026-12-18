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

using Gurux.DLMS.AMI.Flag.Help;
using Gurux.DLMS.AMI.Module;
using Gurux.DLMS.AMI.Module.Enums;
using Gurux.UI.Components;
using Gurux.UI.Components.Help;
using Microsoft.Extensions.DependencyInjection;

namespace Gurux.DLMS.AMI.Flag;

/// <summary>Registers scheduled manufacturer synchronization, cached lookup and administrator defaults.</summary>
public sealed class GXFlagModule : GXAmiModuleBase
{

    /// <summary>Loads the selected embedded manufacturer-registry SVG once for host navigation.</summary>
    private static readonly Lazy<string> _icon = new(() =>
    {
        using var stream = typeof(GXFlagModule).Assembly.GetManifestResourceStream("Gurux.DLMS.AMI.Flag.assets.FlagIcon.svg")
            ?? throw new System.Resources.MissingManifestResourceException();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
    /// <summary>Stable identity used by host scheduling, persistence and module routes.</summary>
    public const string ModuleIdentifier = "Gurux.DLMS.AMI.Flag";

    /// <inheritdoc/>
    public override string Id => ModuleIdentifier;

    /// <inheritdoc/>
    public override string Name => Properties.Resources.DirectoryTitle;

    /// <inheritdoc/>
    public override string Description => Properties.Resources.DirectoryDescription;

    /// <inheritdoc/>
    public override string Icon => _icon.Value;

    /// <inheritdoc/>
    public override bool CanSchedule => true;

    /// <inheritdoc/>
    public override void Configure(AmiModuleBuilder builder)
    {
        builder.AddHelp<GXFlagHelpProvider, GXHelpContent>("module.view",
            static (provider, request, token) => provider.GetHelpAsync(new GXHelpRequest(request.Topic, request.Version, request.Culture), token));
        builder.Services.AddSingleton<IGXHelpProvider>(services => services.GetRequiredService<GXFlagHelpProvider>());
        builder.AddView<FlagAdministration>(AmiViewArea.Extension, "module.edit", title: Properties.Resources.DirectoryTitle);
        builder.AddPage<FlagAdministration>("flag-directory", "module.edit", Properties.Resources.DirectoryTitle, navigation: false);
        if (!OperatingSystem.IsBrowser())
        {
            builder.Services.AddHttpClient<FlagDirectoryClient>(client => client.Timeout = TimeSpan.FromSeconds(60));
            builder.Services.AddSingleton<FlagCatalog>();
            FlagEndpoints.Configure(builder);
        }
    }

    /// <inheritdoc/>
    public override Task StartAsync(AmiModuleContext context, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsBrowser())
        {
            return Task.CompletedTask;
        }
        return context.Services.GetRequiredService<FlagCatalog>().LoadAsync(context.Settings, cancellationToken);
    }

    /// <inheritdoc/>
    public override Task ExecuteAsync(AmiModuleContext context, string? instanceSettings, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsBrowser())
        {
            return Task.CompletedTask;
        }
        return context.Services.GetRequiredService<FlagCatalog>().RefreshAsync(context.Settings, cancellationToken);
    }
}
