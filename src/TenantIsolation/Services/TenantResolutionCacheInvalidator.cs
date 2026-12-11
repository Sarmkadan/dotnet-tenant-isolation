#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TenantIsolation.Caching;

namespace TenantIsolation.Services;

/// <summary>
/// Removes cached tenant resolutions when <see cref="IDynamicTenantStore"/> registers, updates or removes a tenant,
/// so that a changed status or slug applies to the next request instead of after the cache entry expires.
/// </summary>
/// <remarks>
/// Resolutions written by <c>TenantResolutionMiddleware</c> are recorded through <see cref="Track"/>.
/// The entry keyed by tenant ID is always removed, even when it was not recorded, for example after a restart
/// with a persistent cache provider.
/// </remarks>
public sealed class TenantResolutionCacheInvalidator : IDisposable
{
    // Must match the prefix used by TenantResolutionMiddleware when it builds its cache keys.
    private const string CacheKeyPrefix = "tenant:resolution";

    private readonly IDynamicTenantStore _tenantStore;
    private readonly ICacheProvider _cacheProvider;
    private readonly ILogger<TenantResolutionCacheInvalidator> _logger;
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>> _keysByTenant = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantResolutionCacheInvalidator"/> class and subscribes to the
    /// tenant registration and removal events of <paramref name="tenantStore"/>.
    /// </summary>
    /// <param name="tenantStore">The store whose tenant events trigger eviction.</param>
    /// <param name="cacheProvider">The cache that holds the resolved tenants.</param>
    /// <param name="logger">The logger used to report eviction failures.</param>
    /// <exception cref="ArgumentNullException">Thrown when any of the parameters is <c>null</c>.</exception>
    public TenantResolutionCacheInvalidator(
        IDynamicTenantStore tenantStore,
        ICacheProvider cacheProvider,
        ILogger<TenantResolutionCacheInvalidator> logger)
    {
        ArgumentNullException.ThrowIfNull(tenantStore);
        ArgumentNullException.ThrowIfNull(cacheProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _tenantStore = tenantStore;
        _cacheProvider = cacheProvider;
        _logger = logger;

        _tenantStore.OnTenantRegistered += OnTenantChanged;
        _tenantStore.OnTenantRemoved += OnTenantChanged;
    }

    /// <summary>
    /// Records that <paramref name="cacheKey"/> holds a cached resolution of the tenant <paramref name="tenantId"/>,
    /// so the entry is removed when that tenant changes. Recording the same key again has no further effect.
    /// </summary>
    /// <param name="tenantId">The identifier of the resolved tenant.</param>
    /// <param name="cacheKey">The cache key the resolution was written under. Ignored when null or empty.</param>
    public void Track(Guid tenantId, string? cacheKey)
    {
        if (string.IsNullOrEmpty(cacheKey))
        {
            return;
        }

        _keysByTenant
            .GetOrAdd(tenantId, _ => new ConcurrentDictionary<string, byte>())
            .TryAdd(cacheKey, 0);
    }

    private void OnTenantChanged(object? sender, TenantEventArgs e)
    {
        // The event handler is synchronous; eviction errors are logged inside EvictAsync.
        _ = EvictAsync(e.Tenant.Id);
    }

    private async Task EvictAsync(Guid tenantId)
    {
        try
        {
            var keys = new HashSet<string>(StringComparer.Ordinal) { BuildTenantCacheKey(tenantId) };
            if (_keysByTenant.TryRemove(tenantId, out var tracked))
            {
                keys.UnionWith(tracked.Keys);
            }

            foreach (var key in keys)
            {
                await _cacheProvider.RemoveAsync(key);
            }

            _logger.LogDebug("Evicted {Count} cached tenant resolutions for tenant {TenantId}", keys.Count, tenantId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to evict cached tenant resolutions for tenant {TenantId}", tenantId);
        }
    }

    private static string BuildTenantCacheKey(Guid tenantId) =>
        new CacheKeyBuilder(CacheKeyPrefix).WithTenant(tenantId.ToString()).Build();

    /// <summary>
    /// Unsubscribes from the store events and forgets the recorded cache keys.
    /// </summary>
    public void Dispose()
    {
        _tenantStore.OnTenantRegistered -= OnTenantChanged;
        _tenantStore.OnTenantRemoved -= OnTenantChanged;
        _keysByTenant.Clear();
    }
}
