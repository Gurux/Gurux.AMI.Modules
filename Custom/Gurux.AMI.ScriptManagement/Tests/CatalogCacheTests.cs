using Gurux.AMI.ScriptManagement.Server;
using Xunit;

namespace Gurux.AMI.ScriptManagement.Tests;

public sealed class CatalogCacheTests
{
    [Fact]
    public async Task ConcurrentFailuresDoNotRepeatUpstreamRequestsDuringCooldown()
    {
        using var cache = new ScriptCatalogCache();
        int reads = 0;
        Task<IReadOnlyList<ScriptManifest>> Read(CancellationToken token)
        {
            reads++;
            throw new HttpRequestException("Upstream is unavailable");
        }
        var requests = Enumerable.Range(0, 20).Select(async _ =>
        {
            try { await cache.GetAsync(Read, default); }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException) { }
        });
        await Task.WhenAll(requests);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task FailedRefreshRetainsLastSuccessfulCatalog()
    {
        using var cache = new ScriptCatalogCache();
        IReadOnlyList<ScriptManifest> original = [new() { Id = "Existing" }];
        await cache.GetAsync(_ => Task.FromResult(original), default);
        cache.Invalidate();
        var stale = await cache.GetAsync(_ => throw new HttpRequestException("Unavailable"), default);
        Assert.Same(original, stale);
        Assert.Same(original, await cache.GetAsync(_ => throw new Exception("Cooldown failed"), default));
    }
}
