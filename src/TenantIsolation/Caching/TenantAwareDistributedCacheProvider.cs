#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
    /// <summary>
    /// Suffix of the per-tenant generation entry; the full key is <c>{tenant}:__gen</c>.
    /// </summary>
    private const string GenerationKeySuffix = "__gen";

    private readonly IDistributedCache _distributedCache;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<TenantAwareDistributedCacheProvider> _logger;
    private readonly TimeSpan _generationCacheDuration;
    private readonly ConcurrentDictionary<string, GenerationEntry> _generations = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantAwareDistributedCacheProvider"/> class
    /// with default <see cref="TenantAwareDistributedCacheOptions"/>.
    /// </summary>
    /// <param name="distributedCache">The underlying distributed cache implementation.</param>
    /// <param name="httpContextAccessor">The accessor used to retrieve the current tenant identifier from the HTTP context.</param>
    /// <param name="logger">The logger instance for diagnostic output.</param>
    /// <exception cref="ArgumentNullException">Thrown when any parameter is <see langword="null"/>.</exception>
    public TenantAwareDistributedCacheProvider(
        IDistributedCache distributedCache,
        IHttpContextAccessor httpContextAccessor,
        ILogger<TenantAwareDistributedCacheProvider> logger)
        : this(distributedCache, httpContextAccessor, logger, Options.Create(new TenantAwareDistributedCacheOptions()))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantAwareDistributedCacheProvider"/> class.
    /// </summary>
    /// <param name="distributedCache">The underlying distributed cache implementation.</param>
    /// <param name="httpContextAccessor">The accessor used to retrieve the current tenant identifier from the HTTP context.</param>
    /// <param name="logger">The logger instance for diagnostic output.</param>
    /// <param name="options">The options controlling how long generation tokens are cached in-process.</param>
    /// <exception cref="ArgumentNullException">Thrown when any parameter is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <see cref="TenantAwareDistributedCacheOptions.GenerationCacheDuration"/> is negative.</exception>
    public TenantAwareDistributedCacheProvider(
        IDistributedCache distributedCache,
        IHttpContextAccessor httpContextAccessor,
        ILogger<TenantAwareDistributedCacheProvider> logger,
        IOptions<TenantAwareDistributedCacheOptions> options)
    {
        _distributedCache = distributedCache ?? throw new ArgumentNullException(nameof(distributedCache));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(options);

        _generationCacheDuration = options.Value.GenerationCacheDuration;
        if (_generationCacheDuration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "GenerationCacheDuration must be zero or greater.");
        }
    }

    /// <summary>
    /// Gets the identifier of the tenant resolved for the current request, or <see langword="null"/> if none is resolved.
    /// </summary>
    /// <returns>The tenant identifier, or <see langword="null"/> when there is no HTTP context or no tenant item.</returns>
    private string? GetCurrentTenantId()
    {
        return _httpContextAccessor.HttpContext?.Items[TenantConstants.CurrentTenantContextKey]?.ToString();
    }

    /// <summary>
    /// Gets the tenant-prefixed cache key, <c>{tenant}:{generation}:{key}</c>. If no tenant is resolved, the original key is used.
    /// </summary>
    /// <param name="key">The original cache key.</param>
    /// <returns>The generation-scoped, tenant-prefixed key, or the original key if no tenant is found.</returns>
    /// <exception cref="Exception">Propagates any failure from reading or creating the tenant's generation entry in the distributed cache.</exception>
    private async ValueTask<string> GetTenantPrefixedKeyAsync(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        var tenantId = GetCurrentTenantId();

        if (string.IsNullOrEmpty(tenantId))
        {
            _logger.LogWarning("No tenant ID found in HttpContext for key '{Key}'. Using original key, which might lead to cross-tenant data leakage if not intended.", key);
            return key; // Fallback to original key if tenantId is not available
        }

        var generation = await GetGenerationAsync(tenantId);

        // Using string.Concat to avoid intermediate string allocations.
        return string.Concat(tenantId, ":", generation, ":", key);
    }

    /// <summary>
    /// Gets the generation token of a tenant, reusing an in-process copy for up to the configured duration.
    /// When the distributed cache has no token for the tenant, a new one is created and stored.
    /// </summary>
    /// <param name="tenantId">The tenant identifier. Must not be empty.</param>
    /// <returns>The current generation token for the tenant.</returns>
    private async ValueTask<string> GetGenerationAsync(string tenantId)
    {
        if (_generations.TryGetValue(tenantId, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.Token;
        }

        var generationKey = GetGenerationKey(tenantId);
        var stored = await _distributedCache.GetAsync(generationKey);
        if (stored is { Length: > 0 })
        {
            var token = Encoding.UTF8.GetString(stored);
            RememberGeneration(tenantId, token);
            return token;
        }

        // Never fall back to a fixed token: if the generation entry is evicted, a fresh random token keeps
        // entries written under the old token unreachable, whereas a reset counter would revive them.
        var created = CreateGenerationToken();
        await _distributedCache.SetAsync(generationKey, Encoding.UTF8.GetBytes(created));
        RememberGeneration(tenantId, created);
        return created;
    }

    /// <summary>
    /// Stores a tenant's generation token in process memory for the configured duration. Does nothing when the duration is zero.
    /// </summary>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="token">The generation token to remember.</param>
    private void RememberGeneration(string tenantId, string token)
    {
        if (_generationCacheDuration <= TimeSpan.Zero)
        {
            return;
        }

        _generations[tenantId] = new GenerationEntry(token, DateTimeOffset.UtcNow + _generationCacheDuration);
    }

    /// <summary>
    /// Gets the distributed cache key that stores a tenant's generation token.
    /// </summary>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <returns>The key in the form <c>{tenant}:__gen</c>.</returns>
    private static string GetGenerationKey(string tenantId)
    {
        return string.Concat(tenantId, ":", GenerationKeySuffix);
    }

    /// <summary>
    /// Creates a new random generation token.
    /// </summary>
    /// <returns>A 32-character hexadecimal token that has never been used before.</returns>
    private static string CreateGenerationToken()
    {
        return Guid.NewGuid().ToString("N");
    }

    /// <summary>
    /// A tenant's generation token together with the time until which it may be reused in-process.
    /// </summary>
    /// <param name="Token">The generation token.</param>
    /// <param name="ExpiresAt">The UTC time after which the token must be re-read from the distributed cache.</param>
    private sealed record GenerationEntry(string Token, DateTimeOffset ExpiresAt);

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

        var prefixedKey = key;
        try
        {
            prefixedKey = await GetTenantPrefixedKeyAsync(key);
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

        var prefixedKey = key;
        try
        {
            prefixedKey = await GetTenantPrefixedKeyAsync(key);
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

        var prefixedKey = key;
        try
        {
            prefixedKey = await GetTenantPrefixedKeyAsync(key);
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
    /// Removes all cache entries of the current tenant by replacing the tenant's generation token.
    /// Entries written under the previous token become unreachable and expire on their own; the
    /// distributed cache is not enumerated and other tenants are not affected.
    /// </summary>
    /// <remarks>
    /// Other application instances keep using the generation they cached for up to
    /// <see cref="TenantAwareDistributedCacheOptions.GenerationCacheDuration"/>, so the clear reaches them with that delay.
    /// Without a resolved tenant nothing is cleared, because the un-prefixed namespace cannot be scoped to one tenant.
    /// Storage failures are logged and not rethrown, consistent with the other operations on this provider.
    /// </remarks>
    public async ValueTask ClearAsync()
    {
        var tenantId = GetCurrentTenantId();
        if (string.IsNullOrEmpty(tenantId))
        {
            _logger.LogWarning("ClearAsync was called without a resolved tenant; no cache entries were cleared.");
            return;
        }

        var token = CreateGenerationToken();
        try
        {
            await _distributedCache.SetAsync(GetGenerationKey(tenantId), Encoding.UTF8.GetBytes(token));
            RememberGeneration(tenantId, token);
            _logger.LogInformation("Cleared cache entries for the current tenant by rotating its generation.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rotating the cache generation for the current tenant; its cache entries were not cleared.");
        }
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
