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


using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Gurux.AMI.ScriptManagement.Server;
using Gurux.DLMS.AMI.Module;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Gurux.AMI.ScriptManagement.Tests;

/// <summary>Provides real repository/source services and reversible credentials for service and endpoint integration tests.</summary>
internal sealed class ScriptServiceTestHost : IAsyncDisposable
{
    /// <summary>Owns private host contract metadata and source files.</summary>
    private readonly ScriptRepositoryTestHost _database = new();

    /// <summary>Request providers retained until their temporary database can safely be removed.</summary>
    private readonly List<ServiceProvider> _providers = [];

    /// <summary>Initializes the production metadata and receipt tables.</summary>
    /// <returns>A task completing after the private schema exists.</returns>
    public Task InitializeAsync() => _database.InitializeAsync();

    /// <summary>Returns a fresh repository over the fixture's shared host contracts.</summary>
    public ScriptRepository Repository => _database.Repository;

    /// <summary>Returns the fixture's immutable private source store.</summary>
    public ScriptSourceStore Sources => _database.Sources;

    /// <summary>Returns settings that fail on obsolete state access.</summary>
    public ScriptRepositoryTestHost.MemorySettings Legacy => _database.Settings;

    /// <summary>Creates a request provider carrying the same persistence state and isolated public catalog cache.</summary>
    /// <param name="publisher">Controlled catalog/publication transport.</param>
    /// <param name="maximum">Active proposal limit for quota tests.</param>
    /// <returns>A provider owned by this test fixture.</returns>
    public ServiceProvider Provider(IScriptCatalogPublisher publisher, int maximum = 100000)
    {
        var settings = new CredentialSettings(_database.Settings);
        var provider = new ServiceCollection()
            .AddSingleton(Repository).AddSingleton(Sources)
            .AddSingleton(new ScriptStorageOptions { MaximumPending = maximum })
            .AddSingleton<SubmissionRateLimiter>().AddSingleton<IGXAmiCryptoService, Crypto>()
            .AddSingleton<IAuthorizationService, Authorization>()
            .AddSingleton<AmiModuleContext>(services => new()
            {
                ModuleId = "Gurux.AMI.ScriptManagement", Services = services, HostServices = services,
                Settings = settings, JsonOptions = new(JsonSerializerDefaults.Web), CancellationToken = default
            })
            .AddSingleton(services => new ScriptReviewService(services.GetRequiredService<AmiModuleContext>(), publisher))
            .BuildServiceProvider();
        _providers.Add(provider);
        return provider;
    }

    /// <summary>Creates an independent review service over the shared durable store.</summary>
    /// <param name="publisher">Controlled catalog/publication transport.</param>
    /// <param name="maximum">Active proposal limit.</param>
    /// <returns>The production review service.</returns>
    public ScriptReviewService Service(IScriptCatalogPublisher publisher, int maximum = 100000)
        => Provider(publisher, maximum).GetRequiredService<ScriptReviewService>();

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _providers)
        {
            await provider.DisposeAsync();
        }
        await _database.DisposeAsync();
    }

    /// <summary>Supplies reversible test credentials while rejecting obsolete state access.</summary>
    /// <param name="legacy">Fixture state persisted across request scopes.</param>
    private sealed class CredentialSettings(IGXAmiModuleSettingsSnapshot legacy) : IGXAmiModuleSettingsSnapshot
    {
        /// <inheritdoc/>
        public string? Value => JsonSerializer.Serialize(new ScriptManagementOptions
        {
            GitHubUserName = "test-user", GitHubToken = Convert.ToBase64String(Encoding.UTF8.GetBytes("test-token"))
        });

        /// <inheritdoc/>
        public T Read<T>() where T : new() => JsonSerializer.Deserialize<T>(Value!)!;

        /// <inheritdoc/>
        public Task<T> ReadStateAsync<T>(CancellationToken cancellationToken = default) where T : class, new()
            => legacy.ReadStateAsync<T>(cancellationToken);

        /// <inheritdoc/>
        public Task<T> UpdateStateAsync<T>(Action<T> update, CancellationToken cancellationToken = default) where T : class, new()
            => legacy.UpdateStateAsync(update, cancellationToken);
    }

    /// <summary>Models only the reversible host credential contract without external key storage.</summary>
    private sealed class Crypto : IGXAmiCryptoService
    {
        /// <inheritdoc/>
        public Task<byte[]> DecryptAsync(byte[] encrypted) => Task.FromResult(encrypted);

        /// <inheritdoc/>
        public Task<byte[]> DecryptAsync(string encrypted) => Task.FromResult(Convert.FromBase64String(encrypted));

        /// <inheritdoc/>
        public Task<byte[]> EncryptAsync(byte[] plainText) => Task.FromResult(plainText);

        /// <inheritdoc/>
        public Task<byte[]> EncryptAsync(string plainText) => Task.FromResult(Encoding.UTF8.GetBytes(plainText));
    }

    /// <summary>Allows administrator-only tests through an explicit fixture claim.</summary>
    private sealed class Authorization : IAuthorizationService
    {
        /// <inheritdoc/>
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements)
            => Task.FromResult(user.HasClaim("test-admin", "true") ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        /// <inheritdoc/>
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
            => AuthorizeAsync(user, resource, Array.Empty<IAuthorizationRequirement>());
    }
}
