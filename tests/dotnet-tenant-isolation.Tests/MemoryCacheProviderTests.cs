#nullable enable

using System.Reflection;
using System.Threading;
using FluentAssertions;
using TenantIsolation.Caching;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Contains unit tests for the <see cref="MemoryCacheProvider"/> and <see cref="CacheKeyBuilder"/> classes.
/// Expiration tests use 50 ms lifetimes and waits of at most 150 ms.
/// </summary>
public class MemoryCacheProviderTests : IDisposable
{
    /// <summary>
    /// Lifetime used for entries that must still be live when they are read.
    /// </summary>
    private static readonly TimeSpan LiveLifetime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Lifetime used for entries that are expected to expire during the test.
    /// </summary>
    private static readonly TimeSpan ShortLifetime = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Wait applied after setting a short-lived entry, long enough for it to expire.
    /// </summary>
    private static readonly TimeSpan ExpiryWait = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// System under test - instance of <see cref="MemoryCacheProvider"/> being tested.
    /// </summary>
    private readonly MemoryCacheProvider _sut = new();

    /// <summary>
    /// Disposes the system under test.
    /// </summary>
    public void Dispose()
    {
        _sut.Dispose();
    }

    #region Expiration

    /// <summary>
    /// Tests that GetAsync returns the default value for an expired entry and removes it from the cache.
    /// </summary>
    [Fact]
    public async Task GetAsync_WithExpiredEntry_ReturnsDefaultAndEvictsEntry()
    {
        // Arrange
        await _sut.SetAsync("expired", "value", ShortLifetime);
        await Task.Delay(ExpiryWait);

        // Act
        var result = await _sut.GetAsync<string>("expired");

        // Assert
        result.Should().BeNull();
        GetEntryCount().Should().Be(0);
    }

    /// <summary>
    /// Tests that ExistsAsync returns false for an expired entry and removes it from the cache.
    /// </summary>
    [Fact]
    public async Task ExistsAsync_WithExpiredEntry_ReturnsFalseAndEvictsEntry()
    {
        // Arrange
        await _sut.SetAsync("expired", "value", ShortLifetime);
        await Task.Delay(ExpiryWait);

        // Act
        var exists = await _sut.ExistsAsync("expired");

        // Assert
        exists.Should().BeFalse();
        GetEntryCount().Should().Be(0);
    }

    /// <summary>
    /// Tests that ExistsAsync returns true for a live entry.
    /// </summary>
    [Fact]
    public async Task ExistsAsync_WithLiveEntry_ReturnsTrue()
    {
        // Arrange
        await _sut.SetAsync("live", "value", LiveLifetime);

        // Act
        var exists = await _sut.ExistsAsync("live");

        // Assert
        exists.Should().BeTrue();
    }

    /// <summary>
    /// Tests that an entry stored with a null expiration is still readable after a wait
    /// that is long enough to expire a short-lived sibling.
    /// </summary>
    [Fact]
    public async Task SetAsync_WithNullExpiration_NeverExpires()
    {
        // Arrange
        await _sut.SetAsync("forever", "value", expiration: null);
        await _sut.SetAsync("short", "value", ShortLifetime);
        await Task.Delay(ExpiryWait);

        // Act
        var forever = await _sut.GetAsync<string>("forever");
        var shortLived = await _sut.GetAsync<string>("short");
        var keys = (await _sut.GetAllKeysAsync()).ToList();

        // Assert
        forever.Should().Be("value");
        shortLived.Should().BeNull();
        keys.Should().ContainSingle().Which.Should().Be("forever");
    }

    /// <summary>
    /// Tests that GetAllKeysAsync excludes expired keys and includes live ones.
    /// </summary>
    [Fact]
    public async Task GetAllKeysAsync_ExcludesExpiredKeys()
    {
        // Arrange
        await _sut.SetAsync("live-1", 1, LiveLifetime);
        await _sut.SetAsync("live-2", 2, LiveLifetime);
        await _sut.SetAsync("expired", 3, ShortLifetime);
        await Task.Delay(ExpiryWait);

        // Act
        var keys = (await _sut.GetAllKeysAsync()).ToList();

        // Assert
        keys.Should().BeEquivalentTo(new[] { "live-1", "live-2" });
    }

    #endregion

    #region Basic Operations

    /// <summary>
    /// Tests that GetAsync returns the stored value for a live entry.
    /// </summary>
    [Fact]
    public async Task GetAsync_WithLiveEntry_ReturnsStoredValue()
    {
        // Arrange
        await _sut.SetAsync("key", 42, LiveLifetime);

        // Act
        var result = await _sut.GetAsync<int>("key");

        // Assert
        result.Should().Be(42);
    }

    /// <summary>
    /// Tests that GetAsync returns the default value for missing, null, and whitespace keys.
    /// </summary>
    [Fact]
    public async Task GetAsync_WithMissingOrBlankKey_ReturnsDefault()
    {
        // Act & Assert
        (await _sut.GetAsync<string>("missing")).Should().BeNull();
        (await _sut.GetAsync<string>((string)null!)).Should().BeNull();
        (await _sut.GetAsync<string>("   ")).Should().BeNull();
    }

    /// <summary>
    /// Tests that SetAsync replaces an existing entry under the same key.
    /// </summary>
    [Fact]
    public async Task SetAsync_WithExistingKey_ReplacesValue()
    {
        // Arrange
        await _sut.SetAsync("key", "first", LiveLifetime);

        // Act
        await _sut.SetAsync("key", "second", LiveLifetime);

        // Assert
        (await _sut.GetAsync<string>("key")).Should().Be("second");
        GetEntryCount().Should().Be(1);
    }

    /// <summary>
    /// Tests that RemoveAsync deletes an existing entry and is a no-op for missing keys.
    /// </summary>
    [Fact]
    public async Task RemoveAsync_RemovesEntry_AndIgnoresMissingKey()
    {
        // Arrange
        await _sut.SetAsync("key", "value", LiveLifetime);

        // Act
        await _sut.RemoveAsync("key");
        await _sut.RemoveAsync("never-stored");

        // Assert
        (await _sut.ExistsAsync("key")).Should().BeFalse();
        (await _sut.GetAllKeysAsync()).Should().BeEmpty();
    }

    /// <summary>
    /// Tests that ClearAsync removes all entries, including expired ones.
    /// </summary>
    [Fact]
    public async Task ClearAsync_RemovesAllEntries()
    {
        // Arrange
        await _sut.SetAsync("live", "value", LiveLifetime);
        await _sut.SetAsync("short", "value", ShortLifetime);

        // Act
        await _sut.ClearAsync();

        // Assert
        (await _sut.GetAllKeysAsync()).Should().BeEmpty();
        GetEntryCount().Should().Be(0);
    }

    /// <summary>
    /// Tests that GetAsync with a type argument that does not match the stored value throws
    /// <see cref="InvalidCastException"/>, because the stored value is cast to <typeparamref name="T"/> without a type check.
    /// </summary>
    [Fact]
    public async Task GetAsync_WithMismatchedType_ThrowsInvalidCastException()
    {
        // Arrange
        await _sut.SetAsync("key", "not-a-number", LiveLifetime);

        // Act
        var act = async () => await _sut.GetAsync<int>("key");

        // Assert
        await act.Should().ThrowAsync<InvalidCastException>();
    }

    #endregion

    #region Dispose

    /// <summary>
    /// Tests that Dispose disables the cleanup timer, leaves stored entries in place,
    /// and can be called more than once without throwing.
    /// </summary>
    [Fact]
    public async Task Dispose_StopsCleanupTimer_AndIsIdempotent()
    {
        // Arrange
        var sut = new MemoryCacheProvider();
        await sut.SetAsync("key", "value", LiveLifetime);
        var timer = (Timer)typeof(MemoryCacheProvider)
            .GetField("_cleanupTimer", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(sut)!;

        // Act
        sut.Dispose();
        var act = () => sut.Dispose();

        // Assert
        act.Should().NotThrow();
        timer.Change(TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan).Should().BeFalse();
        (await sut.GetAsync<string>("key")).Should().Be("value");
    }

    #endregion

    /// <summary>
    /// Reads the number of physically stored entries (including expired ones not yet evicted).
    /// </summary>
    /// <returns>The number of entries in the underlying dictionary.</returns>
    private int GetEntryCount()
    {
        var field = typeof(MemoryCacheProvider)
            .GetField("_cache", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var dictionary = (System.Collections.ICollection)field.GetValue(_sut)!;
        return dictionary.Count;
    }
}

/// <summary>
/// Contains unit tests for the <see cref="CacheKeyBuilder"/> class.
/// </summary>
public class CacheKeyBuilderTests
{
    /// <summary>
    /// Tests that WithTenant and WithUser produce the expected key layout.
    /// </summary>
    [Fact]
    public void Build_WithTenantAndUser_ProducesStableKey()
    {
        // Act
        var key = new CacheKeyBuilder("orders").WithUser("u-1").WithTenant("t-1").Build();
        var keyAgain = new CacheKeyBuilder("orders").WithUser("u-1").WithTenant("t-1").Build();

        // Assert
        key.Should().Be("orders:tenant:t-1:user:u-1");
        keyAgain.Should().Be(key);
    }

    /// <summary>
    /// Tests that WithTenant places the tenant segment first regardless of call order.
    /// </summary>
    [Fact]
    public void WithTenant_CalledAfterOtherSegments_IsPlacedFirst()
    {
        // Act
        var key = new CacheKeyBuilder("p").Add("a").WithTenant("t").Add("b").Build();

        // Assert
        key.Should().Be("p:tenant:t:a:b");
    }

    /// <summary>
    /// Tests that null, empty, and whitespace tenant or user IDs are ignored.
    /// </summary>
    [Fact]
    public void WithTenantAndWithUser_WithBlankIds_AreIgnored()
    {
        // Act
        var key = new CacheKeyBuilder("p")
            .WithTenant(null)
            .WithTenant(" ")
            .WithUser(string.Empty)
            .WithUser("\t")
            .Add(null)
            .Build();

        // Assert
        key.Should().Be("p");
    }

    /// <summary>
    /// Tests that Build lowercases the whole key, including the prefix and tenant IDs.
    /// </summary>
    [Fact]
    public void Build_LowercasesKey()
    {
        // Act
        var key = new CacheKeyBuilder("Prefix").WithTenant("TenantABC").Build();

        // Assert
        key.Should().Be("prefix:tenant:tenantabc");
    }

    /// <summary>
    /// Tests that WithHash produces the same key for equal parameters across separate builders.
    /// </summary>
    [Fact]
    public void WithHash_WithEqualParameters_ProducesSameKeyAcrossCalls()
    {
        // Arrange
        var first = new { Page = 2, Size = 50, Filter = "active" };
        var second = new { Page = 2, Size = 50, Filter = "active" };

        // Act
        var key1 = new CacheKeyBuilder("list").WithTenant("t").WithHash(first).Build();
        var key2 = new CacheKeyBuilder("list").WithTenant("t").WithHash(second).Build();
        var key3 = new CacheKeyBuilder("list").WithTenant("t").WithHash(first).Build();

        // Assert
        key1.Should().StartWith("list:tenant:t:hash:");
        key2.Should().Be(key1);
        key3.Should().Be(key1);
    }

    /// <summary>
    /// Tests that WithHash produces different keys for different parameters.
    /// </summary>
    [Fact]
    public void WithHash_WithDifferentParameters_ProducesDifferentKeys()
    {
        // Act
        var key1 = new CacheKeyBuilder("list").WithHash(new { Page = 1 }).Build();
        var key2 = new CacheKeyBuilder("list").WithHash(new { Page = 2 }).Build();

        // Assert
        key1.Should().NotBe(key2);
    }

    /// <summary>
    /// Tests that WithHash with a null parameter adds no segment.
    /// </summary>
    [Fact]
    public void WithHash_WithNullParameter_AddsNoSegment()
    {
        // Act
        var key = new CacheKeyBuilder("list").WithHash(null).Build();

        // Assert
        key.Should().Be("list");
    }
}
