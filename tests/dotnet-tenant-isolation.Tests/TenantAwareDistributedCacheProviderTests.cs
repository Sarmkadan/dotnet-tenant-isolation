#nullable enable

using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Caching;
using TenantIsolation.Constants;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Contains unit tests for the <see cref="TenantAwareDistributedCacheProvider"/> class.
/// Tests run against an in-memory <see cref="MemoryDistributedCache"/>; the current tenant is
/// supplied through a mocked <see cref="IHttpContextAccessor"/> whose context items are set per test.
/// </summary>
public class TenantAwareDistributedCacheProviderTests
{
    /// <summary>
    /// Tenant identifier representing the first tenant in isolation tests.
    /// </summary>
    private const string TenantA = "tenant-a";

    /// <summary>
    /// Tenant identifier representing the second tenant in isolation tests.
    /// </summary>
    private const string TenantB = "tenant-b";

    /// <summary>
    /// Shared cache key used by both tenants to prove values are not shared across tenants.
    /// </summary>
    private const string SharedKey = "profile";

    /// <summary>
    /// Underlying in-memory distributed cache that backs the system under test.
    /// </summary>
    private readonly MemoryDistributedCache _cache = new(Options.Create(new MemoryDistributedCacheOptions()));

    /// <summary>
    /// Mocked accessor that returns <see cref="_httpContext"/> as the current request context.
    /// </summary>
    private readonly Mock<IHttpContextAccessor> _mockHttpContextAccessor = new();

    /// <summary>
    /// HTTP context whose <see cref="HttpContext.Items"/> carry the resolved tenant.
    /// </summary>
    private readonly DefaultHttpContext _httpContext = new();

    /// <summary>
    /// System under test - instance of <see cref="TenantAwareDistributedCacheProvider"/> being tested.
    /// </summary>
    private readonly TenantAwareDistributedCacheProvider _sut;

    /// <summary>
    /// Initializes the system under test wired to the in-memory cache and the mocked tenant source.
    /// </summary>
    public TenantAwareDistributedCacheProviderTests()
    {
        _mockHttpContextAccessor.Setup(a => a.HttpContext).Returns(_httpContext);
        _sut = new TenantAwareDistributedCacheProvider(
            _cache,
            _mockHttpContextAccessor.Object,
            NullLogger<TenantAwareDistributedCacheProvider>.Instance);
    }

    /// <summary>
    /// Sets the tenant that the mocked request context reports as resolved.
    /// </summary>
    /// <param name="tenantId">The tenant identifier to store in the context items.</param>
    private void SetCurrentTenant(string tenantId)
    {
        _httpContext.Items[TenantConstants.CurrentTenantContextKey] = tenantId;
    }

    /// <summary>
    /// Creates a provider over the shared in-memory cache with the given in-process generation cache duration.
    /// </summary>
    /// <param name="generationCacheDuration">How long a tenant's generation token is reused in-process.</param>
    /// <returns>A new provider instance wired to the shared cache and the mocked tenant source.</returns>
    private TenantAwareDistributedCacheProvider CreateProvider(TimeSpan generationCacheDuration)
    {
        return new TenantAwareDistributedCacheProvider(
            _cache,
            _mockHttpContextAccessor.Object,
            NullLogger<TenantAwareDistributedCacheProvider>.Instance,
            Options.Create(new TenantAwareDistributedCacheOptions { GenerationCacheDuration = generationCacheDuration }));
    }

    /// <summary>
    /// Builds the physical key under which the provider stores a tenant's entry, using the generation token currently stored for that tenant.
    /// </summary>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="key">The original cache key.</param>
    /// <returns>The key in the form <c>{tenant}:{generation}:{key}</c>.</returns>
    private async Task<string> PrefixedKeyAsync(string tenantId, string key)
    {
        var generation = await _cache.GetAsync($"{tenantId}:__gen");
        generation.Should().NotBeNull();
        return $"{tenantId}:{Encoding.UTF8.GetString(generation!)}:{key}";
    }

    #region Tenant isolation

    /// <summary>
    /// Tests that the same key written under two different tenants is stored and read back separately.
    /// </summary>
    [Fact]
    public async Task SetAsync_SameKeyUnderDifferentTenants_StoresSeparateValues()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "alpha");
        SetCurrentTenant(TenantB);
        await _sut.SetAsync(SharedKey, "beta");

        // Act
        var valueForB = await _sut.GetAsync<string>(SharedKey);
        SetCurrentTenant(TenantA);
        var valueForA = await _sut.GetAsync<string>(SharedKey);

        // Assert
        valueForA.Should().Be("alpha");
        valueForB.Should().Be("beta");
    }

    /// <summary>
    /// Tests that a value written under one tenant is invisible to another tenant that never wrote the key.
    /// </summary>
    [Fact]
    public async Task GetAsync_KeyWrittenByOtherTenant_ReturnsDefault()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "alpha");
        SetCurrentTenant(TenantB);

        // Act
        var result = await _sut.GetAsync<string>(SharedKey);

        // Assert
        result.Should().BeNull();
    }

    /// <summary>
    /// Tests that the underlying cache stores the entry under the tenant-prefixed key, not the raw key.
    /// </summary>
    [Fact]
    public async Task SetAsync_WithResolvedTenant_StoresEntryUnderTenantPrefixedKey()
    {
        // Arrange
        SetCurrentTenant(TenantA);

        // Act
        await _sut.SetAsync(SharedKey, "alpha");

        // Assert
        (await _cache.GetAsync(await PrefixedKeyAsync(TenantA, SharedKey))).Should().NotBeNull();
        (await _cache.GetAsync(SharedKey)).Should().BeNull();
    }

    #endregion

    #region Null and whitespace handling

    /// <summary>
    /// Tests that SetAsync with a null value removes the existing entry for the current tenant.
    /// </summary>
    [Fact]
    public async Task SetAsync_WithNullValue_RemovesExistingEntry()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "alpha");

        // Act
        await _sut.SetAsync<string?>(SharedKey, null);

        // Assert
        (await _cache.GetAsync(await PrefixedKeyAsync(TenantA, SharedKey))).Should().BeNull();
        (await _sut.GetAsync<string>(SharedKey)).Should().BeNull();
    }

    /// <summary>
    /// Tests that SetAsync with a null value leaves another tenant's entry for the same key untouched.
    /// </summary>
    [Fact]
    public async Task SetAsync_WithNullValue_DoesNotRemoveOtherTenantsEntry()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "alpha");
        SetCurrentTenant(TenantB);
        await _sut.SetAsync(SharedKey, "beta");

        // Act
        await _sut.SetAsync<string?>(SharedKey, null);

        // Assert
        SetCurrentTenant(TenantA);
        (await _sut.GetAsync<string>(SharedKey)).Should().Be("alpha");
    }

    /// <summary>
    /// Tests that GetAsync with a whitespace key returns the default value without touching the cache.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public async Task GetAsync_WithWhitespaceKey_ReturnsDefault(string key)
    {
        // Arrange
        SetCurrentTenant(TenantA);

        // Act
        var result = await _sut.GetAsync<string>(key);

        // Assert
        result.Should().BeNull();
    }

    #endregion

    #region Deserialization

    /// <summary>
    /// Tests that GetAsync returns the default value instead of throwing when the stored bytes are not valid JSON.
    /// </summary>
    [Fact]
    public async Task GetAsync_WithCorruptBytes_ReturnsDefaultInsteadOfThrowing()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "seed");
        await _cache.SetAsync(await PrefixedKeyAsync(TenantA, SharedKey), Encoding.UTF8.GetBytes("{not valid json"));

        // Act
        var result = await _sut.GetAsync<CachedProfile>(SharedKey);

        // Assert
        result.Should().BeNull();
    }

    /// <summary>
    /// Tests that GetAsync returns the default value when the stored JSON does not match the requested type.
    /// </summary>
    [Fact]
    public async Task GetAsync_WithMismatchedJsonShape_ReturnsDefault()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "seed");
        await _cache.SetAsync(await PrefixedKeyAsync(TenantA, SharedKey), Encoding.UTF8.GetBytes("[1, 2, 3]"));

        // Act
        var result = await _sut.GetAsync<CachedProfile>(SharedKey);

        // Assert
        result.Should().BeNull();
    }

    /// <summary>
    /// Tests that a complex value survives a round trip through JSON serialization.
    /// </summary>
    [Fact]
    public async Task SetAsync_ThenGetAsync_RoundTripsComplexValue()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        var profile = new CachedProfile { Name = "Ada", Score = 42 };

        // Act
        await _sut.SetAsync(SharedKey, profile);
        var result = await _sut.GetAsync<CachedProfile>(SharedKey);

        // Assert
        result.Should().BeEquivalentTo(profile);
    }

    #endregion

    #region Expiration

    /// <summary>
    /// Tests that an explicit expiration is passed to the underlying cache as the absolute expiration relative to now.
    /// </summary>
    [Fact]
    public async Task SetAsync_WithExpiration_PassesAbsoluteExpirationToUnderlyingCache()
    {
        // Arrange
        var expiration = TimeSpan.FromMinutes(5);
        var mockCache = new Mock<IDistributedCache>();
        mockCache.Setup(c => c.GetAsync($"{TenantA}:__gen", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes("gen-1"));
        var sut = new TenantAwareDistributedCacheProvider(
            mockCache.Object,
            _mockHttpContextAccessor.Object,
            NullLogger<TenantAwareDistributedCacheProvider>.Instance);
        SetCurrentTenant(TenantA);

        // Act
        await sut.SetAsync(SharedKey, "alpha", expiration);

        // Assert
        mockCache.Verify(
            c => c.SetAsync(
                $"{TenantA}:gen-1:{SharedKey}",
                It.IsAny<byte[]>(),
                It.Is<DistributedCacheEntryOptions>(o => o.AbsoluteExpirationRelativeToNow == expiration),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Tests that omitting the expiration leaves the underlying entry options without an absolute expiration.
    /// </summary>
    [Fact]
    public async Task SetAsync_WithoutExpiration_PassesNoAbsoluteExpirationToUnderlyingCache()
    {
        // Arrange
        var mockCache = new Mock<IDistributedCache>();
        mockCache.Setup(c => c.GetAsync($"{TenantA}:__gen", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes("gen-1"));
        var sut = new TenantAwareDistributedCacheProvider(
            mockCache.Object,
            _mockHttpContextAccessor.Object,
            NullLogger<TenantAwareDistributedCacheProvider>.Instance);
        SetCurrentTenant(TenantA);

        // Act
        await sut.SetAsync(SharedKey, "alpha");

        // Assert
        mockCache.Verify(
            c => c.SetAsync(
                $"{TenantA}:gen-1:{SharedKey}",
                It.IsAny<byte[]>(),
                It.Is<DistributedCacheEntryOptions>(o => o.AbsoluteExpirationRelativeToNow == null),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Clearing

    /// <summary>
    /// Tests that a value stored for the current tenant is unreadable after ClearAsync.
    /// </summary>
    [Fact]
    public async Task ClearAsync_AfterSet_GetAsyncReturnsDefault()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "alpha");

        // Act
        await _sut.ClearAsync();

        // Assert
        (await _sut.GetAsync<string>(SharedKey)).Should().BeNull();
    }

    /// <summary>
    /// Tests that ClearAsync for one tenant leaves another tenant's entries readable.
    /// </summary>
    [Fact]
    public async Task ClearAsync_DoesNotAffectOtherTenantsEntries()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "alpha");
        SetCurrentTenant(TenantB);
        await _sut.SetAsync(SharedKey, "beta");

        // Act
        SetCurrentTenant(TenantA);
        await _sut.ClearAsync();

        // Assert
        (await _sut.GetAsync<string>(SharedKey)).Should().BeNull();
        SetCurrentTenant(TenantB);
        (await _sut.GetAsync<string>(SharedKey)).Should().Be("beta");
    }

    /// <summary>
    /// Tests that a value stored after ClearAsync is readable, so the cleared tenant can keep using the cache.
    /// </summary>
    [Fact]
    public async Task SetAsync_AfterClearAsync_StoresReadableValue()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "alpha");
        await _sut.ClearAsync();

        // Act
        await _sut.SetAsync(SharedKey, "gamma");

        // Assert
        (await _sut.GetAsync<string>(SharedKey)).Should().Be("gamma");
    }

    /// <summary>
    /// Tests that ClearAsync replaces the tenant's generation token in the distributed cache.
    /// </summary>
    [Fact]
    public async Task ClearAsync_ReplacesGenerationTokenInDistributedCache()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "alpha");
        var before = await _cache.GetAsync($"{TenantA}:__gen");

        // Act
        await _sut.ClearAsync();

        // Assert
        var after = await _cache.GetAsync($"{TenantA}:__gen");
        after.Should().NotBeNull();
        after.Should().NotBeEquivalentTo(before);
    }

    /// <summary>
    /// Tests that a clear performed through one instance is seen by another instance that does not keep
    /// generation tokens in process memory.
    /// </summary>
    [Fact]
    public async Task ClearAsync_OnAnotherInstance_IsVisibleToUncachedInstance()
    {
        // Arrange
        var writer = CreateProvider(TimeSpan.Zero);
        var reader = CreateProvider(TimeSpan.Zero);
        SetCurrentTenant(TenantA);
        await reader.SetAsync(SharedKey, "alpha");

        // Act
        await writer.ClearAsync();

        // Assert
        (await reader.GetAsync<string>(SharedKey)).Should().BeNull();
    }

    /// <summary>
    /// Tests that ClearAsync without a resolved tenant leaves the un-prefixed global entries in place,
    /// because that namespace cannot be scoped to a single tenant.
    /// </summary>
    [Fact]
    public async Task ClearAsync_WithoutResolvedTenant_LeavesGlobalEntriesInPlace()
    {
        // Arrange - no tenant item on the context
        await _sut.SetAsync(SharedKey, "global");

        // Act
        await _sut.ClearAsync();

        // Assert
        (await _sut.GetAsync<string>(SharedKey)).Should().Be("global");
    }

    /// <summary>
    /// Tests that the generation token is reused in process within the configured duration, so repeated
    /// operations read it from the distributed cache only once.
    /// </summary>
    [Fact]
    public async Task GetAndSetAsync_WithinGenerationCacheDuration_ReadsGenerationOnlyOnce()
    {
        // Arrange
        var mockCache = new Mock<IDistributedCache>();
        mockCache.Setup(c => c.GetAsync($"{TenantA}:__gen", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes("gen-1"));
        var sut = new TenantAwareDistributedCacheProvider(
            mockCache.Object,
            _mockHttpContextAccessor.Object,
            NullLogger<TenantAwareDistributedCacheProvider>.Instance,
            Options.Create(new TenantAwareDistributedCacheOptions { GenerationCacheDuration = TimeSpan.FromMinutes(1) }));
        SetCurrentTenant(TenantA);

        // Act
        await sut.GetAsync<string>(SharedKey);
        await sut.SetAsync(SharedKey, "alpha");
        await sut.GetAsync<string>(SharedKey);

        // Assert
        mockCache.Verify(c => c.GetAsync($"{TenantA}:__gen", It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Tests that a zero generation cache duration makes every operation read the generation token from the distributed cache.
    /// </summary>
    [Fact]
    public async Task GetAsync_WithZeroGenerationCacheDuration_ReadsGenerationOnEveryCall()
    {
        // Arrange
        var mockCache = new Mock<IDistributedCache>();
        mockCache.Setup(c => c.GetAsync($"{TenantA}:__gen", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes("gen-1"));
        var sut = new TenantAwareDistributedCacheProvider(
            mockCache.Object,
            _mockHttpContextAccessor.Object,
            NullLogger<TenantAwareDistributedCacheProvider>.Instance,
            Options.Create(new TenantAwareDistributedCacheOptions { GenerationCacheDuration = TimeSpan.Zero }));
        SetCurrentTenant(TenantA);

        // Act
        await sut.GetAsync<string>(SharedKey);
        await sut.GetAsync<string>(SharedKey);

        // Assert
        mockCache.Verify(c => c.GetAsync($"{TenantA}:__gen", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>
    /// Tests that a negative generation cache duration is rejected when the provider is constructed.
    /// </summary>
    [Fact]
    public void Constructor_WithNegativeGenerationCacheDuration_ThrowsArgumentOutOfRangeException()
    {
        // Act
        var act = () => CreateProvider(TimeSpan.FromSeconds(-1));

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("options");
    }

    #endregion

    #region No tenant resolved

    /// <summary>
    /// Tests current behaviour when no tenant is resolved: GetTenantPrefixedKey falls back to the raw key,
    /// so the entry lives in a global namespace shared by every request without a tenant. This pins the
    /// fallback so that any change to it is deliberate; it is a potential cross-tenant leak.
    /// </summary>
    [Fact]
    public async Task SetAsync_WithoutResolvedTenant_StoresUnprefixedGlobalKey()
    {
        // Arrange - no tenant item on the context

        // Act
        await _sut.SetAsync(SharedKey, "global");

        // Assert
        (await _cache.GetAsync(SharedKey)).Should().NotBeNull();
        (await _sut.GetAsync<string>(SharedKey)).Should().Be("global");
    }

    /// <summary>
    /// Tests that a request without a tenant cannot read a value stored under a tenant prefix.
    /// </summary>
    [Fact]
    public async Task GetAsync_WithoutResolvedTenant_DoesNotReadTenantScopedEntry()
    {
        // Arrange
        SetCurrentTenant(TenantA);
        await _sut.SetAsync(SharedKey, "alpha");
        _httpContext.Items.Remove(TenantConstants.CurrentTenantContextKey);

        // Act
        var result = await _sut.GetAsync<string>(SharedKey);

        // Assert
        result.Should().BeNull();
    }

    /// <summary>
    /// Tests that a missing HTTP context is treated the same as a missing tenant and uses the raw key.
    /// </summary>
    [Fact]
    public async Task SetAsync_WithoutHttpContext_StoresUnprefixedGlobalKey()
    {
        // Arrange
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.Setup(a => a.HttpContext).Returns((HttpContext?)null);
        var sut = new TenantAwareDistributedCacheProvider(
            _cache,
            accessor.Object,
            NullLogger<TenantAwareDistributedCacheProvider>.Instance);

        // Act
        await sut.SetAsync(SharedKey, "global");

        // Assert
        (await _cache.GetAsync(SharedKey)).Should().NotBeNull();
    }

    #endregion

    /// <summary>
    /// Simple serializable payload used to verify JSON round trips and deserialization failures.
    /// </summary>
    private sealed class CachedProfile
    {
        /// <summary>
        /// Gets or sets the display name stored in the cache.
        /// </summary>
        public string? Name { get; set; }

        /// <summary>
        /// Gets or sets the numeric score stored in the cache.
        /// </summary>
        public int Score { get; set; }
    }
}
