#nullable enable

using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Caching;
using TenantIsolation.Configuration;
using TenantIsolation.Constants;
using TenantIsolation.Data;
using TenantIsolation.Middleware;
using TenantIsolation.Models;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="TenantResolutionCacheInvalidator"/>, using a real <see cref="MemoryCacheProvider"/>
/// and a real <see cref="DynamicTenantStore"/> whose events are raised by <see cref="IDynamicTenantStore.InvalidateTenantAsync"/>.
/// </summary>
public class TenantResolutionCacheInvalidatorTests : IDisposable
{
    private static readonly Guid TenantAId = Guid.NewGuid();
    private static readonly Guid TenantBId = Guid.NewGuid();

    private readonly Mock<TenantRepository> _mockTenantRepository;
    private readonly DynamicTenantStore _store;
    private readonly MemoryCacheProvider _cacheProvider = new();
    private readonly MemoryCache _memoryCache = new(new MemoryCacheOptions());
    private readonly Mock<ITenantResolutionService> _resolutionServiceMock = new();
    private readonly TenantResolutionCacheInvalidator _sut;

    public TenantResolutionCacheInvalidatorTests()
    {
        var options = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"TenantResolutionCacheInvalidatorTests_{Guid.NewGuid()}")
            .Options;
        _mockTenantRepository = new Mock<TenantRepository>(MockBehavior.Loose, new InMemoryTenantDbContextFactory(new TenantDbContext(options)));
        _mockTenantRepository
            .Setup(r => r.GetActiveTenantAsync())
            .ReturnsAsync(new List<Tenant>());

        _store = new DynamicTenantStore(
            _mockTenantRepository.Object,
            NullLogger<DynamicTenantStore>.Instance,
            Options.Create(new TenantIsolationOptions()));

        _sut = new TenantResolutionCacheInvalidator(
            _store,
            _cacheProvider,
            NullLogger<TenantResolutionCacheInvalidator>.Instance);
    }

    [Fact]
    public async Task OnTenantRemoved_WhenTenantResolvedByHeader_RemovesCachedResolution()
    {
        // Arrange
        var tenant = CreateTenant(TenantAId, "acme", TenantStatus.Active);
        await LoadIntoStoreAsync(tenant);
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        SetupResolution(tenant, TenantResolutionStrategy.Header);

        await middleware.InvokeAsync(CreateContextWithTenantHeader(tenant.Id), _resolutionServiceMock.Object);
        (await _cacheProvider.GetAllKeysAsync()).Should().HaveCount(1);

        // Act
        await SuspendInStoreAsync(tenant.Id);

        // Assert
        (await _cacheProvider.GetAllKeysAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task OnTenantRemoved_WhenTenantResolvedBySubdomain_RemovesHostKeyedResolution()
    {
        // Arrange
        var tenant = CreateTenant(TenantAId, "acme", TenantStatus.Active);
        await LoadIntoStoreAsync(tenant);
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        SetupResolution(tenant, TenantResolutionStrategy.Subdomain);

        await middleware.InvokeAsync(CreateContext("acme.example.com"), _resolutionServiceMock.Object);
        (await _cacheProvider.GetAllKeysAsync()).Should().HaveCount(1);

        // Act
        await SuspendInStoreAsync(tenant.Id);

        // Assert
        (await _cacheProvider.GetAllKeysAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task OnTenantRemoved_WhenOtherTenantIsCached_KeepsOtherTenantsEntries()
    {
        // Arrange
        var tenantA = CreateTenant(TenantAId, "acme", TenantStatus.Active);
        var tenantB = CreateTenant(TenantBId, "globex", TenantStatus.Active);
        await LoadIntoStoreAsync(tenantA);
        await LoadIntoStoreAsync(tenantB);
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        _resolutionServiceMock.SetupSequence(s => s.ResolveTenantAsync())
            .ReturnsAsync(tenantA)
            .ReturnsAsync(tenantB);
        _resolutionServiceMock.SetupSequence(s => s.GetResolvedStrategy())
            .Returns(TenantResolutionStrategy.Header)
            .Returns(TenantResolutionStrategy.Subdomain);

        await middleware.InvokeAsync(CreateContextWithTenantHeader(tenantA.Id), _resolutionServiceMock.Object);
        await middleware.InvokeAsync(CreateContext("globex.example.com"), _resolutionServiceMock.Object);
        (await _cacheProvider.GetAllKeysAsync()).Should().HaveCount(2);

        // Act
        await SuspendInStoreAsync(tenantA.Id);

        // Assert
        (await _cacheProvider.GetAllKeysAsync()).Should().HaveCount(1);
    }

    [Fact]
    public async Task OnTenantRegistered_WhenTenantSlugChanges_RemovesCachedResolution()
    {
        // Arrange: a cached resolution holds the old slug, so it must not outlive the update.
        var tenant = CreateTenant(TenantAId, "acme", TenantStatus.Active);
        await LoadIntoStoreAsync(tenant);
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        SetupResolution(tenant, TenantResolutionStrategy.Subdomain);

        await middleware.InvokeAsync(CreateContext("acme.example.com"), _resolutionServiceMock.Object);
        (await _cacheProvider.GetAllKeysAsync()).Should().HaveCount(1);

        // Act
        _mockTenantRepository.Setup(r => r.GetByIdAsync(TenantAId))
            .ReturnsAsync(CreateTenant(TenantAId, "acme-renamed", TenantStatus.Active));
        await _store.InvalidateTenantAsync(TenantAId);

        // Assert
        (await _cacheProvider.GetAllKeysAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Dispose_AfterDispose_RemovedTenantDoesNotEvictCachedEntries()
    {
        // Arrange
        var tenant = CreateTenant(TenantAId, "acme", TenantStatus.Active);
        await LoadIntoStoreAsync(tenant);
        await _cacheProvider.SetAsync("tracked-key", "value");
        _sut.Track(tenant.Id, "tracked-key");

        // Act
        _sut.Dispose();
        await SuspendInStoreAsync(tenant.Id);

        // Assert
        (await _cacheProvider.ExistsAsync("tracked-key")).Should().BeTrue();
    }

    public void Dispose()
    {
        _sut.Dispose();
        _store.Dispose();
        _cacheProvider.Dispose();
        _memoryCache.Dispose();
    }

    private async Task LoadIntoStoreAsync(Tenant tenant)
    {
        _mockTenantRepository.Setup(r => r.GetByIdAsync(tenant.Id)).ReturnsAsync(tenant);
        await _store.InvalidateTenantAsync(tenant.Id);
    }

    private async Task SuspendInStoreAsync(Guid tenantId)
    {
        _mockTenantRepository.Setup(r => r.GetByIdAsync(tenantId))
            .ReturnsAsync(CreateTenant(tenantId, "acme", TenantStatus.Suspended));
        await _store.InvalidateTenantAsync(tenantId);
    }

    private void SetupResolution(Tenant tenant, TenantResolutionStrategy strategy)
    {
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ReturnsAsync(tenant);
        _resolutionServiceMock.Setup(s => s.GetResolvedStrategy()).Returns(strategy);
    }

    private TenantResolutionMiddleware CreateMiddleware(RequestDelegate next)
    {
        var options = Options.Create(new TenantIsolationOptions { EnableCaching = true, CacheExpirationMinutes = 5 });
        return new TenantResolutionMiddleware(
            next,
            NullLogger<TenantResolutionMiddleware>.Instance,
            options,
            _cacheProvider,
            _memoryCache,
            _sut);
    }

    private static Tenant CreateTenant(Guid id, string slug, TenantStatus status) => new()
    {
        Id = id,
        Slug = slug,
        Name = slug,
        AdminEmail = $"admin@{slug}.test",
        Status = status,
        IsolationStrategy = TenantIsolationStrategy.DatabasePerTenant
    };

    private static DefaultHttpContext CreateContext(string host)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString(host);
        context.Request.Path = "/api/orders";
        return context;
    }

    private static DefaultHttpContext CreateContextWithTenantHeader(Guid tenantId)
    {
        var context = CreateContext("api.example.com");
        context.Request.Headers[TenantConstants.TenantIdHeader] = tenantId.ToString();
        return context;
    }
}
