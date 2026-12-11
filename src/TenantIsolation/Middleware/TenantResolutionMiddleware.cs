#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Caching.Memory;
using TenantIsolation.Caching;
using TenantIsolation.Configuration;
using TenantIsolation.Constants;
using TenantIsolation.Exceptions;
using TenantIsolation.Models;
using TenantIsolation.Services;

namespace TenantIsolation.Middleware;

/// <summary>
/// ASP.NET Core middleware for tenant resolution and context setup
/// </summary>
public class TenantResolutionMiddleware
{
    private const string TenantIdContextKey = "TenantId";

    private readonly RequestDelegate _next;
    private readonly ILogger<TenantResolutionMiddleware> _logger;
    private readonly TenantIsolationOptions _tenantIsolationOptions;
    private readonly ICacheProvider _cacheProvider;
    private readonly IMemoryCache _memoryCache;
    private readonly TenantResolutionCacheInvalidator? _cacheInvalidator;

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantResolutionMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next request delegate in the middleware pipeline.</param>
    /// <param name="logger">The logger used to record tenant resolution activity.</param>
    /// <param name="tenantIsolationOptions">The tenant isolation configuration options.</param>
    /// <param name="cacheProvider">The provider used to cache resolved tenants.</param>
    /// <param name="memoryCache">The in-memory cache used by the middleware.</param>
    /// <param name="cacheInvalidator">
    /// Optional. Records each cache key written for a resolved tenant so that the entry is removed when the tenant changes.
    /// When <c>null</c>, cached resolutions are not evicted on tenant changes and expire only after their TTL.
    /// </param>
    public TenantResolutionMiddleware(
        RequestDelegate next,
        ILogger<TenantResolutionMiddleware> logger,
        IOptions<TenantIsolationOptions> tenantIsolationOptions,
        ICacheProvider cacheProvider,
        IMemoryCache memoryCache,
        TenantResolutionCacheInvalidator? cacheInvalidator = null)
    {
        _next = next;
        _logger = logger;
        _tenantIsolationOptions = tenantIsolationOptions.Value;
        _cacheProvider = cacheProvider;
        _memoryCache = memoryCache;
        _cacheInvalidator = cacheInvalidator;
    }

    /// <summary>
    /// Resolves the tenant for the current request and invokes the next middleware component.
    /// </summary>
    /// <param name="context">The HTTP context for the current request.</param>
    /// <param name="tenantResolutionService">The service used to resolve the current tenant.</param>
    /// <returns>A task that represents the asynchronous middleware operation.</returns>
    /// <remarks>
    /// Resolved tenants are cached for <see cref="TenantIsolationOptions.CacheExpirationMinutes"/> (default 60).
    /// Cache entries are not evicted when a tenant changes in <c>DynamicTenantStore</c> or <c>TenantService</c>.
    /// A cache hit for a tenant whose cached instance is no longer <see cref="TenantStatus.Active"/> is rejected
    /// with 403, but a stale instance that still reports <see cref="TenantStatus.Active"/> is served until the entry expires.
    /// </remarks>
    public async Task InvokeAsync(
        HttpContext context,
        ITenantResolutionService tenantResolutionService)
    {
        // Check if the current request path is in the excluded paths
        if (_tenantIsolationOptions.ExcludedPaths != null &&
            _tenantIsolationOptions.ExcludedPaths.Any(path => context.Request.Path.StartsWithSegments(path, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogDebug("Bypassing tenant resolution for excluded path: {RequestPath}", context.Request.Path);
            await _next(context);
            return;
        }

        // Try to get tenant from cache first (by header or, when the request carries no other tenant input, by host)
        var cacheKey = GetLookupCacheKey(context);
        if (!string.IsNullOrEmpty(cacheKey))
        {
            var cached = await _cacheProvider.GetAsync<CachedTenantResolution>(cacheKey);
            if (cached != null)
            {
                var cachedTenant = cached.Tenant;
                if (cachedTenant.Status != TenantStatus.Active)
                {
                    var notActive = new TenantNotActiveException(cachedTenant.Id, $"Tenant is {cachedTenant.Status}");
                    _logger.LogWarning(notActive, "Cached tenant {TenantId} is not active", notActive.TenantId);

                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    context.Response.ContentType = "application/json";

                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "Tenant not active",
                        message = notActive.Message,
                        code = notActive.ErrorCode
                    });
                    return;
                }

                _logger.LogDebug("Tenant {TenantId} resolved from cache for request {RequestPath}", cachedTenant.Id, context.Request.Path);
                context.Items[TenantConstants.CurrentTenantContextKey] = cachedTenant;
                context.Items[TenantConstants.ResolvedStrategyContextKey] = cached.Strategy;
                context.Items[TenantIdContextKey] = cachedTenant.Id;
                context.Response.Headers[TenantConstants.TenantIdHeader] = cachedTenant.Id.ToString();
                context.Response.Headers[TenantConstants.TenantSlugHeader] = cachedTenant.Slug;

                // TenantId scope spans downstream middleware, controllers and services for this request.
                using var cachedTenantScope = _logger.BeginScope(new Dictionary<string, object>
                {
                    [TenantIdContextKey] = cachedTenant.Id
                });
                await _next(context);
                return;
            }
        }

        try
        {
            // Attempt to resolve tenant
            var tenant = await tenantResolutionService.ResolveTenantAsync();

            // Null check for tenant before accessing its properties
            if (tenant == null)
            {
                _logger.LogWarning("Tenant not resolved for request {RequestPath} and path is not excluded. Proceeding without tenant context.",
                    context.Request.Path);
                // Optionally throw an exception if a tenant is mandatory for all non-excluded paths
                // throw new TenantNotResolvedException("Tenant could not be resolved for this request.");
                await _next(context);
                return;
            }

            // Cache the resolved tenant with short TTL, keyed only by the input that resolved it
            var resolvedStrategy = tenantResolutionService.GetResolvedStrategy();
            var storeKey = resolvedStrategy.HasValue
                ? GetStoreCacheKey(context, tenant, resolvedStrategy.Value)
                : null;
            if (!string.IsNullOrEmpty(storeKey))
            {
                var cacheDuration = TimeSpan.FromMinutes(_tenantIsolationOptions.CacheExpirationMinutes > 0
                    ? _tenantIsolationOptions.CacheExpirationMinutes
                    : 5);
                _cacheInvalidator?.Track(tenant.Id, storeKey);
                await _cacheProvider.SetAsync(storeKey, new CachedTenantResolution(tenant, resolvedStrategy!.Value), cacheDuration);
                _logger.LogDebug("Tenant {TenantId} cached by {Strategy} for {DurationMinutes} minutes",
                    tenant.Id, resolvedStrategy.Value, cacheDuration.TotalMinutes);
            }

            context.Items[TenantConstants.CurrentTenantContextKey] = tenant;
            context.Items[TenantIdContextKey] = tenant.Id;

            _logger.LogInformation("Tenant {TenantId} resolved for request {RequestPath}",
                tenant.Id, context.Request.Path);

            // Add tenant info to response headers
            context.Response.Headers[TenantConstants.TenantIdHeader] = tenant.Id.ToString();
            context.Response.Headers[TenantConstants.TenantSlugHeader] = tenant.Slug;

            // TenantId scope spans downstream middleware, controllers and services for this request.
            using var tenantScope = _logger.BeginScope(new Dictionary<string, object>
            {
                [TenantIdContextKey] = tenant.Id
            });
            await _next(context);
        }
        catch (TenantNotResolvedException ex)
        {
            _logger.LogWarning(ex, "Failed to resolve tenant for request {RequestPath}",
                context.Request.Path);

            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json";

            var response = new
            {
                error = "Tenant not found",
                message = ex.Message,
                code = ex.ErrorCode
            };

            await context.Response.WriteAsJsonAsync(response);
        }
        catch (TenantNotActiveException ex)
        {
            _logger.LogWarning(ex, "Tenant {TenantId} is not active", ex.TenantId);

            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/json";

            var response = new
            {
                error = "Tenant not active",
                message = ex.Message,
                code = ex.ErrorCode
            };

            await context.Response.WriteAsJsonAsync(response);
        }
        catch (TenantIsolationException ex)
        {
            _logger.LogError(ex, "Tenant isolation error for request {RequestPath}",
                context.Request.Path);

            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/json";

            var response = new
            {
                error = "Tenant isolation error",
                message = ex.Message,
                code = ex.ErrorCode
            };

            await context.Response.WriteAsJsonAsync(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error in tenant resolution middleware");
            throw;
        }
    }

    /// <summary>
    /// Returns the key used to look up a cached tenant before resolution runs.
    /// A header-derived key is used when a valid tenant ID header is present. The host-derived key is used
    /// only when the request carries no other tenant input, because the host alone does not determine the tenant.
    /// </summary>
    /// <param name="context">The HTTP context</param>
    /// <returns>A cache key string, or null if the cache must not be consulted</returns>
    private string? GetLookupCacheKey(HttpContext context)
    {
        // Skip caching if caching is disabled in options
        if (!_tenantIsolationOptions.EnableCaching)
        {
            _logger.LogDebug("Caching is disabled in options, skipping cache key generation");
            return null;
        }

        if (TryGetHeaderTenantId(context, out var tenantId))
        {
            return BuildTenantCacheKey(tenantId);
        }

        if (HasOtherTenantInput(context))
        {
            return null;
        }

        var host = context.Request.Host.Host;
        return string.IsNullOrEmpty(host) ? null : BuildHostCacheKey(host);
    }

    /// <summary>
    /// Returns the key a resolved tenant is cached under. Only the input that actually resolved the tenant is used,
    /// so a tenant resolved from a query string or claims is never stored under a host or header key.
    /// </summary>
    /// <param name="context">The HTTP context</param>
    /// <param name="tenant">The tenant that was resolved for the request</param>
    /// <param name="strategy">The strategy that resolved the tenant</param>
    /// <returns>A cache key string, or null if the tenant must not be cached</returns>
    private static string? GetStoreCacheKey(HttpContext context, Tenant tenant, TenantResolutionStrategy strategy)
    {
        switch (strategy)
        {
            case TenantResolutionStrategy.Header when TryGetHeaderTenantId(context, out var headerTenantId) && headerTenantId == tenant.Id:
                return BuildTenantCacheKey(headerTenantId);
            case TenantResolutionStrategy.Subdomain:
                var host = context.Request.Host.Host;
                return string.IsNullOrEmpty(host) ? null : BuildHostCacheKey(host);
            default:
                return null;
        }
    }

    private static bool TryGetHeaderTenantId(HttpContext context, out Guid tenantId)
    {
        tenantId = Guid.Empty;
        return context.Request.Headers.TryGetValue(TenantConstants.TenantIdHeader, out var tenantIdHeader)
            && Guid.TryParse(tenantIdHeader.ToString(), out tenantId);
    }

    /// <summary>
    /// Reports whether the request carries a tenant identifier that a resolution strategy could use.
    /// Such requests are excluded from host-based cache lookups.
    /// </summary>
    private static bool HasOtherTenantInput(HttpContext context)
    {
        var request = context.Request;
        if (request.Headers.ContainsKey(TenantConstants.TenantSlugHeader) ||
            request.Query.ContainsKey("tenantId") ||
            request.Query.ContainsKey("tenantSlug") ||
            context.User.Identity?.IsAuthenticated == true)
        {
            return true;
        }

        var routeValues = context.GetRouteData()?.Values;
        return routeValues != null &&
               (routeValues.ContainsKey(TenantConstants.TenantRouteParameter) ||
                routeValues.ContainsKey(TenantConstants.TenantSlugRouteParameter));
    }

    private static string BuildTenantCacheKey(Guid tenantId) =>
        new CacheKeyBuilder("tenant:resolution").WithTenant(tenantId.ToString()).Build();

    private static string BuildHostCacheKey(string host) =>
        new CacheKeyBuilder("tenant:resolution").WithTenant(host).Build();

    /// <summary>
    /// A cached tenant together with the strategy that resolved it, so cache hits report the same resolution metadata.
    /// </summary>
    private sealed record CachedTenantResolution(Tenant Tenant, TenantResolutionStrategy Strategy);
}
