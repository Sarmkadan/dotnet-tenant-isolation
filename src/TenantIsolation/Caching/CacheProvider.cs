#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Buffers;
using System.Collections.Concurrent;
using TenantIsolation.Utilities;

namespace TenantIsolation.Caching;

/// <summary>
/// In-memory cache provider with TTL support.
/// Implements sliding expiration and automatic cleanup.
/// Used as fallback when distributed cache is unavailable.
/// </summary>
public interface ICacheProvider
{
    /// <summary>
    /// Gets the cached value for <paramref name="key"/>.
    /// </summary>
    /// <typeparam name="T">The expected type of the cached value.</typeparam>
    /// <param name="key">The cache key.</param>
    /// <returns>The cached value, or <c>default</c> if the key is missing, expired, or blank.</returns>
    ValueTask<T?> GetAsync<T>(string key);

    /// <summary>
    /// Stores <paramref name="value"/> under <paramref name="key"/>, replacing any existing entry.
    /// </summary>
    /// <typeparam name="T">The type of the value to store.</typeparam>
    /// <param name="key">The cache key.</param>
    /// <param name="value">The value to store.</param>
    /// <param name="expiration">How long the entry remains valid, or <c>null</c> for no expiration.</param>
    ValueTask SetAsync<T>(string key, T value, TimeSpan? expiration = null);

    /// <summary>
    /// Removes the entry stored under <paramref name="key"/>, if any.
    /// </summary>
    /// <param name="key">The cache key.</param>
    ValueTask RemoveAsync(string key);

    /// <summary>
    /// Determines whether a non-expired entry exists for <paramref name="key"/>.
    /// </summary>
    /// <param name="key">The cache key.</param>
    /// <returns><c>true</c> if a live entry exists; otherwise <c>false</c>.</returns>
    ValueTask<bool> ExistsAsync(string key);

    /// <summary>
    /// Removes all entries from the cache.
    /// </summary>
    ValueTask ClearAsync();

    /// <summary>
    /// Gets the keys of all non-expired entries.
    /// </summary>
    /// <returns>A snapshot of the live cache keys.</returns>
    ValueTask<IEnumerable<string>> GetAllKeysAsync();
}

/// <summary>
/// In-memory implementation of cache provider.
/// Thread-safe using ConcurrentDictionary; all operations complete synchronously
/// so every public method returns a pre-completed ValueTask with zero allocations.
/// </summary>
public class MemoryCacheProvider : ICacheProvider, IDisposable
{
    private readonly ConcurrentDictionary<string, CacheEntry> _cache;
    private readonly Timer _cleanupTimer;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryCacheProvider"/> class
    /// and starts a background timer that removes expired entries every five minutes.
    /// </summary>
    public MemoryCacheProvider()
    {
        _cache = new ConcurrentDictionary<string, CacheEntry>();
        _cleanupTimer = new Timer(_ => CleanupExpiredEntries(), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    /// <inheritdoc />
    public ValueTask<T?> GetAsync<T>(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return ValueTask.FromResult<T?>(default);

        if (!_cache.TryGetValue(key, out var entry))
            return ValueTask.FromResult<T?>(default);

        if (entry.IsExpired)
        {
            _cache.TryRemove(key, out _);
            return ValueTask.FromResult<T?>(default);
        }

        entry.LastAccessTime = DateTime.UtcNow;
        return ValueTask.FromResult((T?)entry.Value);
    }

    /// <inheritdoc />
    public ValueTask SetAsync<T>(string key, T value, TimeSpan? expiration = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            return ValueTask.CompletedTask;

        // Single syscall instead of three separate DateTime.UtcNow reads.
        var now = DateTime.UtcNow;
        var entry = new CacheEntry
        {
            Key = key,
            Value = value,
            CreatedTime = now,
            LastAccessTime = now,
            ExpirationTime = expiration.HasValue ? now.Add(expiration.Value) : null
        };

        _cache.AddOrUpdate(key, entry, (_, _) => entry);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RemoveAsync(string key)
    {
        if (!string.IsNullOrWhiteSpace(key))
            _cache.TryRemove(key, out _);

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> ExistsAsync(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return ValueTask.FromResult(false);

        if (!_cache.TryGetValue(key, out var entry))
            return ValueTask.FromResult(false);

        if (entry.IsExpired)
        {
            _cache.TryRemove(key, out _);
            return ValueTask.FromResult(false);
        }

        return ValueTask.FromResult(true);
    }

    /// <inheritdoc />
    public ValueTask ClearAsync()
    {
        _cache.Clear();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IEnumerable<string>> GetAllKeysAsync()
    {
        var keys = _cache
            .Where(kvp => !kvp.Value.IsExpired)
            .Select(kvp => kvp.Key)
            .ToList();

        return ValueTask.FromResult<IEnumerable<string>>(keys);
    }

    /// <summary>
    /// Removes every entry whose expiration time has passed. Invoked by the cleanup timer.
    /// </summary>
    private void CleanupExpiredEntries()
    {
        // ConcurrentDictionary is thread-safe; no lock needed for the scan.
        foreach (var kvp in _cache)
        {
            if (kvp.Value.IsExpired)
                _cache.TryRemove(kvp.Key, out _);
        }
    }

    /// <summary>
    /// Stops the background cleanup timer. Cached entries are not cleared.
    /// </summary>
    public void Dispose()
    {
        _cleanupTimer?.Dispose();
    }

    /// <summary>
    /// A single cached item together with its timestamps and optional expiration.
    /// </summary>
    private class CacheEntry
    {
        /// <summary>
        /// Gets or sets the cache key this entry is stored under.
        /// </summary>
        public required string Key { get; set; }

        /// <summary>
        /// Gets or sets the cached value.
        /// </summary>
        public object? Value { get; set; }

        /// <summary>
        /// Gets or sets the UTC time the entry was created.
        /// </summary>
        public DateTime CreatedTime { get; set; }

        /// <summary>
        /// Gets or sets the UTC time the entry was last read.
        /// </summary>
        public DateTime LastAccessTime { get; set; }

        /// <summary>
        /// Gets or sets the UTC time after which the entry expires, or <c>null</c> for no expiration.
        /// </summary>
        public DateTime? ExpirationTime { get; set; }

        /// <summary>
        /// Gets a value indicating whether the entry's expiration time has passed.
        /// </summary>
        public bool IsExpired => ExpirationTime.HasValue && DateTime.UtcNow > ExpirationTime.Value;
    }
}

/// <summary>
/// Cache key builder for consistent key generation.
/// Prevents key collisions and ensures proper tenant isolation.
/// </summary>
public class CacheKeyBuilder
{
    private readonly string _prefix;
    private readonly List<string> _segments;

    /// <summary>
    /// Initializes a new instance of the <see cref="CacheKeyBuilder"/> class.
    /// </summary>
    /// <param name="prefix">The leading segment of every generated key. Defaults to <c>cache</c>.</param>
    public CacheKeyBuilder(string prefix = "cache")
    {
        _prefix = prefix;
        _segments = new List<string>();
    }

    /// <summary>
    /// Appends a segment to the key. Null, empty, or whitespace segments are ignored.
    /// </summary>
    /// <param name="segment">The segment to append.</param>
    /// <returns>This builder, for chaining.</returns>
    public CacheKeyBuilder Add(string? segment)
    {
        if (!string.IsNullOrWhiteSpace(segment))
            _segments.Add(segment);
        return this;
    }

    /// <summary>
    /// Add tenant context to key; ensures tenant isolation in cache.
    /// </summary>
    public CacheKeyBuilder WithTenant(string? tenantId)
    {
        if (!string.IsNullOrWhiteSpace(tenantId))
            _segments.Insert(0, $"tenant:{tenantId}");
        return this;
    }

    /// <summary>
    /// Appends a <c>user:{userId}</c> segment to the key. Null, empty, or whitespace IDs are ignored.
    /// </summary>
    /// <param name="userId">The user identifier to include in the key.</param>
    /// <returns>This builder, for chaining.</returns>
    public CacheKeyBuilder WithUser(string? userId)
    {
        if (!string.IsNullOrWhiteSpace(userId))
            _segments.Add($"user:{userId}");
        return this;
    }

    /// <summary>
    /// Add hash of complex object to key.
    /// Useful for caching with parameter-dependent keys.
    /// </summary>
    public CacheKeyBuilder WithHash(object? parameter)
    {
        if (parameter != null)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(parameter);
            var hash = json.GetDeterministicHashCode().ToString("X");
            _segments.Add($"hash:{hash}");
        }
        return this;
    }

    /// <summary>
    /// Build final cache key. Uses ArrayPool to avoid a temporary List allocation
    /// when concatenating prefix and segments.
    /// </summary>
    public string Build()
    {
        if (_segments.Count == 0)
            return _prefix.ToLowerInvariant();

        var count = _segments.Count + 1;
        var pooled = ArrayPool<string>.Shared.Rent(count);
        try
        {
            pooled[0] = _prefix;
            _segments.CopyTo(pooled, 1);
            return string.Join(":", pooled, 0, count).ToLowerInvariant();
        }
        finally
        {
            ArrayPool<string>.Shared.Return(pooled, clearArray: false);
        }
    }
}
