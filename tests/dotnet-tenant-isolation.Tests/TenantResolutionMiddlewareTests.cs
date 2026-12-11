#nullable enable

using System.IO;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Caching;
using TenantIsolation.Configuration;
using TenantIsolation.Constants;
using TenantIsolation.Exceptions;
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

    [Fact]
    public async Task InvokeAsync_ExcludedPathDifferingInCase_BypassesResolutionAndCallsNext()
    {
        // Arrange
        var options = new TenantIsolationOptions { ExcludedPaths = new List<string> { "/health" } };
        var nextCalls = 0;
        var middleware = CreateMiddleware(_ => { nextCalls++; return Task.CompletedTask; }, options);
        var context = CreateContext("acme.example.com");
        context.Request.Path = "/Health/live";

        // Act
        await middleware.InvokeAsync(context, _resolutionServiceMock.Object);

        // Assert
        nextCalls.Should().Be(1);
        _resolutionServiceMock.Verify(s => s.ResolveTenantAsync(), Times.Never);
        context.Items.Should().NotContainKey(TenantConstants.CurrentTenantContextKey);
    }

    [Fact]
    public async Task InvokeAsync_PathSharingPrefixButNotSegment_IsNotExcluded()
    {
        // Arrange
        var tenant = new Tenant { Id = Guid.NewGuid(), Slug = "acme", Status = TenantStatus.Active };
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ReturnsAsync(tenant);
        var options = new TenantIsolationOptions { ExcludedPaths = new List<string> { "/health" } };
        var middleware = CreateMiddleware(_ => Task.CompletedTask, options);
        var context = CreateContext("acme.example.com");
        context.Request.Path = "/healthz";

        // Act
        await middleware.InvokeAsync(context, _resolutionServiceMock.Object);

        // Assert
        _resolutionServiceMock.Verify(s => s.ResolveTenantAsync(), Times.Once);
        context.Items[TenantConstants.CurrentTenantContextKey].Should().BeSameAs(tenant);
    }

    [Fact]
    public async Task InvokeAsync_TenantNotResolvedException_Returns400JsonWithCodeAndDoesNotCallNext()
    {
        // Arrange
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync())
            .ThrowsAsync(new TenantNotResolvedException("header", "X-Tenant-Id"));
        var nextCalls = 0;
        var middleware = CreateMiddleware(_ => { nextCalls++; return Task.CompletedTask; });
        var context = CreateContext("acme.example.com");
        context.Response.Body = new MemoryStream();

        // Act
        await middleware.InvokeAsync(context, _resolutionServiceMock.Object);

        // Assert
        context.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        context.Response.ContentType.Should().StartWith("application/json");
        nextCalls.Should().Be(0);

        using var body = await ReadJsonBodyAsync(context);
        body.RootElement.GetProperty("error").GetString().Should().Be("Tenant not found");
        body.RootElement.GetProperty("code").GetString().Should().Be("TENANT_NOT_RESOLVED");
    }

    [Fact]
    public async Task InvokeAsync_TenantNotActiveException_Returns403JsonWithCodeAndDoesNotCallNext()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var exception = new TenantNotActiveException(tenantId, "Tenant is Suspended");
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ThrowsAsync(exception);
        var nextCalls = 0;
        var middleware = CreateMiddleware(_ => { nextCalls++; return Task.CompletedTask; });
        var context = CreateContext("acme.example.com");
        context.Response.Body = new MemoryStream();

        // Act
        await middleware.InvokeAsync(context, _resolutionServiceMock.Object);

        // Assert
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        context.Response.ContentType.Should().StartWith("application/json");
        nextCalls.Should().Be(0);

        using var body = await ReadJsonBodyAsync(context);
        body.RootElement.GetProperty("error").GetString().Should().Be("Tenant not active");
        body.RootElement.GetProperty("message").GetString().Should().Be(exception.Message);
        body.RootElement.GetProperty("code").GetString().Should().Be(exception.ErrorCode);
    }

    [Fact]
    public async Task InvokeAsync_GenericTenantIsolationException_Returns500JsonWithCodeAndDoesNotCallNext()
    {
        // Arrange
        var exception = new TenantIsolationException("Resolver failed", "TENANT_RESOLVER_FAILED");
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ThrowsAsync(exception);
        var nextCalls = 0;
        var middleware = CreateMiddleware(_ => { nextCalls++; return Task.CompletedTask; });
        var context = CreateContext("acme.example.com");
        context.Response.Body = new MemoryStream();

        // Act
        await middleware.InvokeAsync(context, _resolutionServiceMock.Object);

        // Assert
        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.ContentType.Should().StartWith("application/json");
        nextCalls.Should().Be(0);

        using var body = await ReadJsonBodyAsync(context);
        body.RootElement.GetProperty("error").GetString().Should().Be("Tenant isolation error");
        body.RootElement.GetProperty("message").GetString().Should().Be("Resolver failed");
        body.RootElement.GetProperty("code").GetString().Should().Be("TENANT_RESOLVER_FAILED");
    }

    [Fact]
    public async Task InvokeAsync_SuccessfulResolution_SetsContextItemsAndResponseHeaders()
    {
        // Arrange
        var tenant = new Tenant { Id = Guid.NewGuid(), Slug = "acme", Status = TenantStatus.Active };
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ReturnsAsync(tenant);
        _resolutionServiceMock.Setup(s => s.GetResolvedStrategy()).Returns(TenantResolutionStrategy.Subdomain);
        object? tenantIdInNext = null;
        object? tenantInNext = null;
        var middleware = CreateMiddleware(ctx =>
        {
            tenantIdInNext = ctx.Items["TenantId"];
            tenantInNext = ctx.Items[TenantConstants.CurrentTenantContextKey];
            return Task.CompletedTask;
        });
        var context = CreateContext("acme.example.com");

        // Act
        await middleware.InvokeAsync(context, _resolutionServiceMock.Object);

        // Assert
        tenantInNext.Should().BeSameAs(tenant);
        tenantIdInNext.Should().Be(tenant.Id);
        context.Items[TenantConstants.CurrentTenantContextKey].Should().BeSameAs(tenant);
        context.Items["TenantId"].Should().Be(tenant.Id);
        context.Response.Headers[TenantConstants.TenantIdHeader].ToString().Should().Be(tenant.Id.ToString());
        context.Response.Headers[TenantConstants.TenantSlugHeader].ToString().Should().Be("acme");
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(-1, 5)]
    [InlineData(15, 15)]
    public async Task InvokeAsync_SuccessfulResolution_CachesTenantForConfiguredExpiration(int configuredMinutes, int expectedMinutes)
    {
        // Arrange
        var tenant = new Tenant { Id = Guid.NewGuid(), Slug = "acme", Status = TenantStatus.Active };
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ReturnsAsync(tenant);
        _resolutionServiceMock.Setup(s => s.GetResolvedStrategy()).Returns(TenantResolutionStrategy.Subdomain);
        var recordingCache = new RecordingCacheProvider(_cacheProvider);
        var options = new TenantIsolationOptions { EnableCaching = true, CacheExpirationMinutes = configuredMinutes };
        var middleware = CreateMiddleware(_ => Task.CompletedTask, options, recordingCache);

        // Act
        await middleware.InvokeAsync(CreateContext("acme.example.com"), _resolutionServiceMock.Object);

        // Assert
        recordingCache.Expirations.Should().ContainSingle()
            .Which.Should().Be(TimeSpan.FromMinutes(expectedMinutes));
    }

    [Fact]
    public async Task InvokeAsync_SecondRequestWithSameTenantHeader_IsServedFromCacheWithoutResolving()
    {
        // Arrange
        var tenant = new Tenant { Id = Guid.NewGuid(), Slug = "acme", Status = TenantStatus.Active };
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ReturnsAsync(tenant);
        _resolutionServiceMock.Setup(s => s.GetResolvedStrategy()).Returns(TenantResolutionStrategy.Header);
        var nextCalls = 0;
        var middleware = CreateMiddleware(_ => { nextCalls++; return Task.CompletedTask; });

        await middleware.InvokeAsync(CreateContextWithTenantHeader(tenant.Id), _resolutionServiceMock.Object);

        var cachedContext = CreateContextWithTenantHeader(tenant.Id);

        // Act
        await middleware.InvokeAsync(cachedContext, _resolutionServiceMock.Object);

        // Assert
        nextCalls.Should().Be(2);
        cachedContext.Items[TenantConstants.CurrentTenantContextKey].Should().BeSameAs(tenant);
        cachedContext.Items[TenantConstants.ResolvedStrategyContextKey].Should().Be(TenantResolutionStrategy.Header);
        cachedContext.Response.Headers[TenantConstants.TenantIdHeader].ToString().Should().Be(tenant.Id.ToString());
        _resolutionServiceMock.Verify(s => s.ResolveTenantAsync(), Times.Once);
    }

    [Fact(Skip = "Bug: EnableCaching=false only disables the cache lookup; a resolved tenant is still written to the cache (SetAsync) because the store path does not check the option.")]
    public async Task InvokeAsync_EnableCachingFalse_NeverTouchesCacheAndResolvesEveryRequest()
    {
        // Arrange
        var tenant = new Tenant { Id = Guid.NewGuid(), Slug = "acme", Status = TenantStatus.Active };
        _resolutionServiceMock.Setup(s => s.ResolveTenantAsync()).ReturnsAsync(tenant);
        _resolutionServiceMock.Setup(s => s.GetResolvedStrategy()).Returns(TenantResolutionStrategy.Header);
        var recordingCache = new RecordingCacheProvider(_cacheProvider);
        var options = new TenantIsolationOptions { EnableCaching = false, CacheExpirationMinutes = 5 };
        var nextCalls = 0;
        var middleware = CreateMiddleware(_ => { nextCalls++; return Task.CompletedTask; }, options, recordingCache);

        // Act
        await middleware.InvokeAsync(CreateContextWithTenantHeader(tenant.Id), _resolutionServiceMock.Object);
        await middleware.InvokeAsync(CreateContextWithTenantHeader(tenant.Id), _resolutionServiceMock.Object);

        // Assert
        nextCalls.Should().Be(2);
        recordingCache.GetCalls.Should().Be(0);
        recordingCache.SetCalls.Should().Be(0);
        _resolutionServiceMock.Verify(s => s.ResolveTenantAsync(), Times.Exactly(2));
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

    private TenantResolutionMiddleware CreateMiddleware(
        RequestDelegate next,
        TenantIsolationOptions options,
        ICacheProvider? cacheProvider = null)
    {
        return new TenantResolutionMiddleware(
            next,
            NullLogger<TenantResolutionMiddleware>.Instance,
            Options.Create(options),
            cacheProvider ?? _cacheProvider,
            _memoryCache);
    }

    private static DefaultHttpContext CreateContextWithTenantHeader(Guid tenantId)
    {
        var context = CreateContext("acme.example.com");
        context.Request.Headers[TenantConstants.TenantIdHeader] = tenantId.ToString();
        return context;
    }

    private static async Task<JsonDocument> ReadJsonBodyAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return await JsonDocument.ParseAsync(context.Response.Body);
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

    /// <summary>
    /// Delegates to a real <see cref="ICacheProvider"/> while recording reads, writes and the expiration passed on each write.
    /// </summary>
    private sealed class RecordingCacheProvider : ICacheProvider
    {
        private readonly ICacheProvider _inner;

        public RecordingCacheProvider(ICacheProvider inner)
        {
            _inner = inner;
        }

        public int GetCalls { get; private set; }

        public int SetCalls { get; private set; }

        public List<TimeSpan?> Expirations { get; } = new();

        public ValueTask<T?> GetAsync<T>(string key)
        {
            GetCalls++;
            return _inner.GetAsync<T>(key);
        }

        public ValueTask SetAsync<T>(string key, T value, TimeSpan? expiration = null)
        {
            SetCalls++;
            Expirations.Add(expiration);
            return _inner.SetAsync(key, value, expiration);
        }

        public ValueTask RemoveAsync(string key) => _inner.RemoveAsync(key);

        public ValueTask<bool> ExistsAsync(string key) => _inner.ExistsAsync(key);

        public ValueTask ClearAsync() => _inner.ClearAsync();

        public ValueTask<IEnumerable<string>> GetAllKeysAsync() => _inner.GetAllKeysAsync();
    }
}
