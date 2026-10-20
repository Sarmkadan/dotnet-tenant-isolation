#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using TenantIsolation.Constants; // Assuming TenantConstants defines "TenantId" key

namespace TenantIsolation.Caching;

/// <summary>
/// A tenant-aware cache provider that wraps IDistributedCache, automatically
/// prefixing cache keys with the current tenant's identifier to ensure data isolation.
/// </summary>
public interface ITenantAwareDistributedCacheProvider : ICacheProvider { }

/// <summary>
/// Provides a tenant-aware distributed cache that automatically prefixes cache keys
/// with the current tenant identifier extracted from the HTTP context, ensuring
/// complete data isolation between tenants in a shared cache infrastructure.
/// </summary>
public class TenantAwareDistributedCacheProvider : ITenantAwareDistributedCacheProvider, IDisposable
{
    private readonly IDistributedCache _distributedCache;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<TenantAwareDistributedCacheProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantAwareDistributedCacheProvider"/> class.
    /// </summary>
    /// <param name="distributedCache">The underlying distributed cache implementation.</param>
    /// <param name="httpContextAccessor">The accessor used to retrieve the current tenant identifier from the HTTP context.</param>
    /// <param name="logger">The logger instance for diagnostic output.</param>
    /// <exception cref="ArgumentNullException">Thrown when any parameter is <see langword="null"/>.</exception>
    public TenantAwareDistributedCacheProvider(
        IDistributedCache distributedCache,
        IHttpContextAccessor httpContextAccessor,
        ILogger<TenantAwareDistributedCacheProvider> logger)
    {
        _distributedCache = distributedCache ?? throw new ArgumentNullException(nameof(distributedCache));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Gets the tenant-prefixed cache key. If no tenant is resolved, the original key is used.
    /// </summary>
    /// <param name="key">The original cache key.</param>
    /// <returns>The tenant-prefixed key or the original key if no tenant is found.</returns>
    private string GetTenantPrefixedKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        var tenantId = _httpContextAccessor.HttpContext?.Items[TenantConstants.CurrentTenantContextKey]?.ToString();

        if (string.IsNullOrEmpty(tenantId))
        {
            _logger.LogWarning("No tenant ID found in HttpContext for key '{Key}'. Using original key, which might lead to cross-tenant data leakage if not intended.", key);
            return key; // Fallback to original key if tenantId is not available
        }

        // Using string.Concat to avoid intermediate string allocations.
        return string.Concat(tenantId, ":", key);
    }

    /// <summary>
    /// Retrieves a cached value by key, automatically prefixing the key with the current tenant identifier.
    /// </summary>
    /// <typeparam name="T">The type to deserialize the cached value into.</typeparam>
    /// <param name="key">The cache key to look up.</param>
    /// <returns>The deserialized value if found; otherwise, <see langword="default"/>.</returns>
    public async ValueTask<T?> GetAsync<T>(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrWhiteSpace(key))
        {
            _logger.LogWarning("Attempted to get a value with a null or whitespace cache key.");
            return default;
        }

        var prefixedKey = GetTenantPrefixedKey(key);
        try
        {
            var bytes = await _distributedCache.GetAsync(prefixedKey);
            if (bytes == null)
            {
                _logger.LogDebug("Cache miss for key '{PrefixedKey}' (original: '{OriginalKey}')", prefixedKey, key);
                return default;
            }

            var value = System.Text.Json.JsonSerializer.Deserialize<T>(bytes);
            _logger.LogDebug("Cache hit for key '{PrefixedKey}' (original: '{OriginalKey}')", prefixedKey, key);
            return value;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting value for cache key '{PrefixedKey}' (original: '{OriginalKey}') from distributed cache.", prefixedKey, key);
            return default;
        }
    }

    /// <summary>
    /// Stores a value in the distributed cache under a tenant-prefixed key.
    /// If the value is <see langword="null"/>, the entry is removed instead.
    /// </summary>
    /// <typeparam name="T">The type of the value to cache.</typeparam>
    /// <param name="key">The cache key.</param>
    /// <param name="value">The value to store. A <see langword="null"/> value triggers removal of the key.</param>
    /// <param name="expiration">Optional absolute expiration relative to now. When <see langword="null"/>, the cache default is used.</param>
    public async ValueTask SetAsync<T>(string key, T value, TimeSpan? expiration = null)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrWhiteSpace(key))
        {
            _logger.LogWarning("Attempted to set a value with a null or whitespace cache key.");
            return;
        }

        if (value == null)
        {
            _logger.LogWarning("Attempted to set a null value for cache key '{Key}'. This will result in removal.", key);
            await RemoveAsync(key);
            return;
        }

        var prefixedKey = GetTenantPrefixedKey(key);
        try
        {
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value);
            var options = expiration.HasValue
                ? new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = expiration }
                : new DistributedCacheEntryOptions(); // No explicit expiration means it uses default/never expires

            await _distributedCache.SetAsync(prefixedKey, bytes, options);
            _logger.LogDebug("Set cache value for key '{PrefixedKey}' (original: '{OriginalKey}') with expiration {Expiration}", prefixedKey, key, expiration);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting value for cache key '{PrefixedKey}' (original: '{OriginalKey}') to distributed cache.", prefixedKey, key);
        }
    }

    /// <summary>
    /// Removes a cache entry identified by the tenant-prefixed key from the distributed cache.
    /// </summary>
    /// <param name="key">The cache key to remove.</param>
    public async ValueTask RemoveAsync(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrWhiteSpace(key))
        {
            _logger.LogWarning("Attempted to remove a value with a null or whitespace cache key.");
            return;
        }

        var prefixedKey = GetTenantPrefixedKey(key);
        try
        {
            await _distributedCache.RemoveAsync(prefixedKey);
            _logger.LogDebug("Removed cache entry for key '{PrefixedKey}' (original: '{OriginalKey}')", prefixedKey, key);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing value for cache key '{PrefixedKey}' (original: '{OriginalKey}') from distributed cache.", prefixedKey, key);
        }
    }

    /// <summary>
    /// Checks whether a cache entry exists for the given tenant-prefixed key by performing a get operation.
    /// </summary>
    /// <param name="key">The cache key to check.</param>
    /// <returns><see langword="true"/> if a non-null value exists for the key; otherwise, <see langword="false"/>.</returns>
    public async ValueTask<bool> ExistsAsync(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        // IDistributedCache doesn't have an Exists method. A 'Get' followed by a null check is the common approach.
        // This might retrieve the entire value, which could be inefficient for large objects.
        _logger.LogWarning("ExistsAsync for distributed cache will perform a Get operation, which might be inefficient for large objects.");
        return await GetAsync<object>(key) != null;
    }

    /// <summary>
    /// Clear operation is not supported for tenant-aware distributed cache. This method is a no-op
    /// because selectively clearing only the current tenant's keys is not feasible without enumerating all keys.
    /// </summary>
    public async ValueTask ClearAsync()
    {
        _logger.LogWarning("ClearAsync is not supported for tenant-aware distributed cache as it would clear ALL keys regardless of tenant prefix. This operation is a NO-OP.");
        await Task.CompletedTask; // DistributedCache doesn't provide a way to clear all tenant-specific keys efficiently without knowing all prefixes.
    }

    /// <summary>
    /// Returns all cached keys for the current tenant. This operation is not supported for distributed cache
    /// and always returns an empty collection, as enumerating keys across a distributed system is impractical.
    /// </summary>
    /// <returns>An empty enumerable of strings.</returns>
    public ValueTask<IEnumerable<string>> GetAllKeysAsync()
    {
        _logger.LogWarning("GetAllKeysAsync is not supported for distributed cache as it would require iterating over all keys, which is generally inefficient and not practical for distributed systems. Returning an empty list.");
        return ValueTask.FromResult(Enumerable.Empty<string>());
    }

    /// <summary>
    /// Releases any resources held by this instance. Currently a no-op as
    /// the underlying <see cref="IDistributedCache"/> lifetime is managed externally.
    /// </summary>
    public void Dispose()
    {
        // No managed resources to dispose for IDistributedCache itself here
    }
}
