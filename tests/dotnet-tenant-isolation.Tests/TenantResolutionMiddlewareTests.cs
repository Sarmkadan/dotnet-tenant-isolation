#nullable enable

using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Caching;
using TenantIsolation.Configuration;
using TenantIsolation.Constants;
using TenantIsolation.Middleware;
using TenantIsolation.Models;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

public class TenantResolutionMiddlewareTests : IDisposable
{
    private readonly MemoryCacheProvider _cacheProvider = new();
    private readonly MemoryCache _memoryCache = new(new MemoryCacheOptions());
    private readonly Mock<ITenantResolutionService> _resolutionServiceMock = new();

    [Fact]
    public async Task InvokeAsync_CachedTenantSuspendedSinceCaching_Returns403AndDoesNotCallNext()
    {
        // Arrange
        var tenant = new Tenant { Id = Guid.NewGuid(), Slug = "acme", Status = TenantStatus.Active };
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ReturnsAsync(tenant);
        _resolutionServiceMock.Setup(s => s.GetResolvedStrategy()).Returns(TenantResolutionStrategy.Subdomain);
        var nextCalls = 0;
        var middleware = CreateMiddleware(_ => { nextCalls++; return Task.CompletedTask; });

        await middleware.InvokeAsync(CreateContext("acme.example.com"), _resolutionServiceMock.Object);
        nextCalls.Should().Be(1);

        // The cached instance is updated in place to reflect the suspension.
        tenant.Status = TenantStatus.Suspended;
        var suspendedContext = CreateContext("acme.example.com");

        // Act
        await middleware.InvokeAsync(suspendedContext, _resolutionServiceMock.Object);

        // Assert
        suspendedContext.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        nextCalls.Should().Be(1);
        _resolutionServiceMock.Verify(s => s.ResolveTenantAsync(), Times.Once);
    }

    [Fact]
    public async Task InvokeAsync_TenantResolvedFromQueryString_IsNotServedForOtherTenantOnSameHost()
    {
        // Arrange
        var tenantA = new Tenant { Id = Guid.NewGuid(), Slug = "tenant-a", Status = TenantStatus.Active };
        var tenantB = new Tenant { Id = Guid.NewGuid(), Slug = "tenant-b", Status = TenantStatus.Active };
        _resolutionServiceMock.SetupSequence(s => s.ResolveTenantAsync())
            .ReturnsAsync(tenantA)
            .ReturnsAsync(tenantB);
        _resolutionServiceMock.Setup(s => s.GetResolvedStrategy()).Returns(TenantResolutionStrategy.QueryString);
        Tenant? resolvedInNext = null;
        var middleware = CreateMiddleware(ctx =>
        {
            resolvedInNext = (Tenant?)ctx.Items[TenantConstants.CurrentTenantContextKey];
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(CreateContext("app.example.com", $"?tenantId={tenantA.Id}"), _resolutionServiceMock.Object);
        resolvedInNext.Should().BeSameAs(tenantA);

        // Act
        await middleware.InvokeAsync(CreateContext("app.example.com", $"?tenantId={tenantB.Id}"), _resolutionServiceMock.Object);

        // Assert
        resolvedInNext.Should().BeSameAs(tenantB);
        _resolutionServiceMock.Verify(s => s.ResolveTenantAsync(), Times.Exactly(2));
    }

    [Fact]
    public async Task InvokeAsync_CacheHitForSubdomainTenant_SetsResolvedStrategyInContext()
    {
        // Arrange
        var tenant = new Tenant { Id = Guid.NewGuid(), Slug = "acme", Status = TenantStatus.Active };
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ReturnsAsync(tenant);
        _resolutionServiceMock.Setup(s => s.GetResolvedStrategy()).Returns(TenantResolutionStrategy.Subdomain);
        var middleware = CreateMiddleware(_ => Task.CompletedTask);

        await middleware.InvokeAsync(CreateContext("acme.example.com"), _resolutionServiceMock.Object);

        var cachedContext = CreateContext("acme.example.com");

        // Act
        await middleware.InvokeAsync(cachedContext, _resolutionServiceMock.Object);

        // Assert
        cachedContext.Items[TenantConstants.ResolvedStrategyContextKey].Should().Be(TenantResolutionStrategy.Subdomain);
        cachedContext.Items[TenantConstants.CurrentTenantContextKey].Should().BeSameAs(tenant);
        _resolutionServiceMock.Verify(s => s.ResolveTenantAsync(), Times.Once);
    }

    public void Dispose()
    {
        _cacheProvider.Dispose();
        _memoryCache.Dispose();
    }

    private TenantResolutionMiddleware CreateMiddleware(RequestDelegate next)
    {
        var options = Options.Create(new TenantIsolationOptions { EnableCaching = true, CacheExpirationMinutes = 5 });
        return new TenantResolutionMiddleware(next, NullLogger<TenantResolutionMiddleware>.Instance, options, _cacheProvider, _memoryCache);
    }

    private static DefaultHttpContext CreateContext(string host, string? queryString = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString(host);
        context.Request.Path = "/api/orders";
        context.Request.QueryString = new QueryString(queryString ?? string.Empty);
        return context;
    }
}
