#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

using System.Collections.Frozen;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TenantIsolation.Constants;
using TenantIsolation.Configuration;
using TenantIsolation.Exceptions;
using TenantIsolation.Models;

namespace TenantIsolation.Services;

/// <summary>
/// Resolves current tenant from HTTP request context using configurable strategy chain.
/// </summary>
public class TenantResolutionService : ITenantResolutionService
{
    // FrozenSet gives O(1) lookups with no per-call allocation; far faster than
    // repeated string equality chains when the reserved list grows.
    private static readonly FrozenSet<string> ReservedSubdomains = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "www", "api", "mail", "smtp", "ftp", "admin", "app",
        "static", "cdn", "assets", "dev", "staging", "prod", "auth", "login");

    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IDynamicTenantStore _dynamicTenantStore;
    private readonly ILogger<TenantResolutionService> _logger;
    private readonly TenantResolutionOptions _options;

    // Track the strategy used for the current resolution
    private TenantResolutionStrategy? _resolvedStrategy;

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantResolutionService"/> class.
    /// </summary>
    /// <param name="httpContextAccessor">The accessor used to retrieve the current HTTP context.</param>
    /// <param name="dynamicTenantStore">The store used to retrieve tenant information.</param>
    /// <param name="logger">The logger used to record tenant resolution activity.</param>
    /// <param name="options">The configured tenant resolution options.</param>
    public TenantResolutionService(
        IHttpContextAccessor httpContextAccessor,
        IDynamicTenantStore dynamicTenantStore,
        ILogger<TenantResolutionService> logger,
        IOptions<TenantResolutionOptions> options)
    {
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _dynamicTenantStore = dynamicTenantStore ?? throw new ArgumentNullException(nameof(dynamicTenantStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();

        _logger.LogDebug("TenantResolutionService initialized with {Count} strategies: {Strategies}",
            _options.ResolutionStrategies.Count,
            string.Join(", ", _options.ResolutionStrategies));
    }

    /// <summary>
    /// Resolve tenant from current HTTP request using configured strategy chain.
    /// </summary>
    public async Task<Tenant> ResolveTenantAsync()
    {
        var result = await ResolveTenantWithStrategyAsync();
        if (!result.Success)
        {
            throw new TenantNotResolvedException("Unable to resolve tenant from request");
        }

        return result.Tenant!;
    }

    /// <summary>
    /// Resolve tenant from current HTTP request with strategy information.
    /// </summary>
    public async Task<TenantResolutionResult> ResolveTenantWithStrategyAsync()
    {
        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext == null)
        {
            if (_options.DefaultTenantId.HasValue && _options.DefaultTenantId != Guid.Empty)
            {
                var dt = await _dynamicTenantStore.GetTenantByIdAsync(_options.DefaultTenantId.Value);
                if (dt != null) return new TenantResolutionResult(dt, TenantResolutionStrategy.Default);
            }
            _logger.LogError("HTTP context not available");
            throw new TenantNotResolvedException("HTTP context not available");
        }

        // Try to get from HTTP context items (cached)
        if (httpContext.Items.TryGetValue(TenantConstants.CurrentTenantContextKey, out var cachedTenant))
        {
            var tenant = (Tenant)cachedTenant;
            TenantResolutionStrategy? cachedStrategy = null;
            if (httpContext.Items.TryGetValue(TenantConstants.ResolvedStrategyContextKey, out var cachedStrategyValue))
            {
                cachedStrategy = (TenantResolutionStrategy)cachedStrategyValue!;
            }

            TenantResolutionServiceLog.ResolvedFromCache(_logger, tenant.Id, cachedStrategy);
            if (cachedStrategy.HasValue)
            {
                return new TenantResolutionResult(tenant, cachedStrategy.Value);
            }
            return new TenantResolutionResult(tenant, TenantResolutionStrategy.Default);
        }

        // Try strategies in configured order
        foreach (var strategy in _options.ResolutionStrategies)
        {
            Tenant? tenant = null;

            try
            {
                switch (strategy)
                {
                    case TenantResolutionStrategy.Header:
                        tenant = await ResolveTenantFromHeaderAsync(httpContext);
                        break;
                    case TenantResolutionStrategy.Subdomain:
                        tenant = await ResolveTenantFromSubdomainAsync(httpContext);
                        break;
                    case TenantResolutionStrategy.QueryString:
                        tenant = await ResolveTenantFromQueryStringAsync(httpContext);
                        break;
                    case TenantResolutionStrategy.Route:
                        tenant = await ResolveTenantFromRouteAsync(httpContext);
                        break;
                    case TenantResolutionStrategy.Claims:
                        tenant = await ResolveTenantFromClaimsAsync(httpContext);
                        break;
                    case TenantResolutionStrategy.Default:
                        tenant = await ResolveTenantFromDefaultAsync(httpContext);
                        break;
                    default:
                        _logger.LogWarning("Unknown tenant resolution strategy: {Strategy}", strategy);
                        continue;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error resolving tenant using strategy {Strategy}", strategy);
                continue;
            }

            if (tenant != null)
            {
                // Validate tenant is active
                if (tenant.Status != TenantStatus.Active)
                {
                    _logger.LogWarning("Tenant {TenantId} is not active (status: {Status})", tenant.Id, tenant.Status);
                    throw new TenantNotActiveException(tenant.Id, $"Tenant is {tenant.Status}");
                }

                // Cache in context for subsequent access within the same request
                httpContext.Items[TenantConstants.CurrentTenantContextKey] = tenant;
                httpContext.Items[TenantConstants.ResolvedStrategyContextKey] = strategy;
                _resolvedStrategy = strategy;

                TenantResolutionServiceLog.ResolvedByStrategy(_logger, tenant.Id, strategy);
                return new TenantResolutionResult(tenant, strategy);
            }
        }

        TenantResolutionServiceLog.ResolutionExhausted(
            _logger,
            httpContext.Request.Method,
            httpContext.Request.Path,
            httpContext.Connection.RemoteIpAddress?.ToString(),
            httpContext.Request.Host.ToUriComponent(),
            _options.HeaderName,
            httpContext.Request.Headers[_options.HeaderName].ToString());

        throw new TenantNotResolvedException("HTTP context not available");
    }

    /// <summary>
    /// Get the strategy that was used to resolve the current tenant.
    /// Returns null if no tenant has been resolved yet.
    /// </summary>
    public TenantResolutionStrategy? GetResolvedStrategy()
    {
        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext == null)
        {
            return null;
        }

        // Check if already resolved
        if (httpContext.Items.TryGetValue(TenantConstants.ResolvedStrategyContextKey, out var strategyValue))
        {
            return (TenantResolutionStrategy)strategyValue!;
        }

        return null;
    }

    /// <summary>
    /// Get current tenant from context. This method reads from HttpContext.Items directly.
    /// </summary>
    public Tenant? GetCurrentTenant()
    {
        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext == null)
        {
            return null;
        }

        if (httpContext.Items.TryGetValue(TenantConstants.CurrentTenantContextKey, out var tenant))
        {
            return (Tenant)tenant;
        }

        return null;
    }

    /// <summary>
    /// Gets the identifier of the current tenant, if one is available.
    /// </summary>
    /// <returns>The current tenant identifier, or <see langword="null"/> when no tenant is available.</returns>
    public Guid? GetCurrentTenantId() => GetCurrentTenant()?.Id;

    /// <summary>
    /// Determines whether a current tenant is available.
    /// </summary>
    /// <returns><see langword="true"/> when a current tenant is available; otherwise, <see langword="false"/>.</returns>
    public bool HasTenant() => GetCurrentTenant() != null;

    /// <summary>
    /// Resolve tenant from HTTP header.
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromHeaderAsync(HttpContext httpContext)
    {
        _logger.LogDebug("Attempting to resolve tenant from header using strategies: {HeaderName}, X-Tenant-Slug", _options.HeaderName);

        if (httpContext.Request.Headers.TryGetValue(_options.HeaderName, out var tenantIdValue))
        {
            if (Guid.TryParse(tenantIdValue.ToString(), out var tenantId))
            {
                var tenant = await _dynamicTenantStore.GetTenantByIdAsync(tenantId);
                if (tenant != null)
                {
                    _logger.LogDebug("Tenant found from header ID: {TenantId}", tenantId);
                    return tenant;
                }
                TenantResolutionServiceLog.HeaderTenantNotFound(_logger, _options.HeaderName, tenantIdValue.ToString());
            }
        }

        if (httpContext.Request.Headers.TryGetValue(TenantConstants.TenantSlugHeader, out var slugValue))
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(slugValue.ToString(), StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                _logger.LogDebug("Tenant found from header slug: {Slug}", slugValue.ToString());
                return tenant;
            }
            TenantResolutionServiceLog.HeaderTenantNotFound(_logger, TenantConstants.TenantSlugHeader, slugValue.ToString());
        }

        return null;
    }

    /// <summary>
    /// Resolve tenant from query string (?tenantId=... or ?tenantSlug=...)
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromQueryStringAsync(HttpContext httpContext)
    {
        _logger.LogDebug("Attempting to resolve tenant from query string using parameters: tenantId, tenantSlug");

        if (httpContext.Request.Query.TryGetValue("tenantId", out var tenantIdValue))
        {
            if (Guid.TryParse(tenantIdValue.ToString(), out var tenantId))
            {
                var tenant = await _dynamicTenantStore.GetTenantByIdAsync(tenantId);
                if (tenant != null)
                {
                    _logger.LogDebug("Tenant found from query string ID: {TenantId}", tenantId);
                    return tenant;
                }
                _logger.LogWarning("Tenant not found from query string ID: {TenantId}", tenantId);
            }
        }

        if (httpContext.Request.Query.TryGetValue("tenantSlug", out var slugValue))
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(slugValue.ToString(), StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                _logger.LogDebug("Tenant found from query string slug: {Slug}", slugValue.ToString());
                return tenant;
            }
            _logger.LogWarning("Tenant not found from query string slug: {Slug}", slugValue.ToString());
        }

        return null;
    }

    /// <summary>
    /// Resolve tenant from route parameter.
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromRouteAsync(HttpContext httpContext)
    {
        _logger.LogDebug("Attempting to resolve tenant from route parameters: {TenantRouteParameter}, {TenantSlugRouteParameter}",
            TenantConstants.TenantRouteParameter, TenantConstants.TenantSlugRouteParameter);

        var routeData = httpContext.GetRouteData();
        if (routeData == null)
        {
            return null;
        }

        if (routeData.Values.TryGetValue(TenantConstants.TenantRouteParameter, out var tenantIdValue))
        {
            if (Guid.TryParse(tenantIdValue?.ToString(), out var tenantId))
            {
                var tenant = await _dynamicTenantStore.GetTenantByIdAsync(tenantId);
                if (tenant != null)
                {
                    _logger.LogDebug("Tenant found from route ID: {TenantId}", tenantId);
                    return tenant;
                }
                _logger.LogWarning("Tenant not found from route ID: {TenantId}", tenantId);
            }
        }

        if (routeData.Values.TryGetValue(TenantConstants.TenantSlugRouteParameter, out var slugValue))
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(slugValue?.ToString() ?? "", StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                _logger.LogDebug("Tenant found from route slug: {Slug}", slugValue);
                return tenant;
            }
            _logger.LogWarning("Tenant not found from route slug: {Slug}", slugValue);
        }

        return null;
    }

    /// <summary>
    /// Resolve tenant from user claims.
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromClaimsAsync(HttpContext httpContext)
    {
        _logger.LogDebug("Attempting to resolve tenant from claims using claim types: {TenantIdClaimType}, {TenantSlugClaimType}",
            TenantConstants.TenantIdClaimType, TenantConstants.TenantSlugClaimType);

        var user = httpContext.User;
        if (user == null || !user.Identity?.IsAuthenticated == true)
        {
            _logger.LogDebug("User not authenticated, cannot resolve tenant from claims");
            return null;
        }

        var tenantIdClaim = user.FindFirst(TenantConstants.TenantIdClaimType);
        if (tenantIdClaim != null && Guid.TryParse(tenantIdClaim.Value, out var tenantId))
        {
            var tenant = await _dynamicTenantStore.GetTenantByIdAsync(tenantId);
            if (tenant != null)
            {
                _logger.LogDebug("Tenant found from claim ID (value omitted)");
                return tenant;
            }
            TenantResolutionServiceLog.ClaimTenantNotFound(_logger);
        }

        var slugClaim = user.FindFirst(TenantConstants.TenantSlugClaimType);
        if (slugClaim != null)
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(slugClaim.Value, StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                _logger.LogDebug("Tenant found from claim slug (value omitted)");
                return tenant;
            }
            TenantResolutionServiceLog.ClaimTenantNotFound(_logger);
        }

        return null;
    }

    /// <summary>
    /// Resolve tenant from subdomain.
    /// Uses IndexOf instead of Split to avoid allocating a string array per request.
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromSubdomainAsync(HttpContext httpContext)
    {
        _logger.LogDebug("Attempting to resolve tenant from subdomain");

        var host = httpContext.Request.Host.Host;
        if (string.IsNullOrEmpty(host))
        {
            _logger.LogDebug("No host available in request");
            return null;
        }

        // Extract subdomain without allocating a string[] via Split.
        var dotIndex = host.IndexOf('.');
        if (dotIndex <= 0 || dotIndex == host.Length - 1)
        {
            _logger.LogDebug("No valid subdomain found in host: {Host}", host);
            return null;
        }

        var subdomain = host[..dotIndex];
        if (ReservedSubdomains.Contains(subdomain))
        {
            _logger.LogDebug("Subdomain is reserved: {Subdomain}", subdomain);
            return null;
        }

        var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
        var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(subdomain, StringComparison.OrdinalIgnoreCase));
        if (tenant != null)
        {
            _logger.LogDebug("Tenant found from subdomain: {Subdomain}", subdomain);
            return tenant;
        }

        TenantResolutionServiceLog.SubdomainTenantNotFound(_logger, subdomain, host);
        return null;
    }

    /// <summary>
    /// Resolve tenant from default configuration.
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromDefaultAsync(HttpContext httpContext)
    {
        _logger.LogDebug("Attempting to resolve tenant from default configuration");

        if (_options.DefaultTenantId.HasValue)
        {
            var tenant = await _dynamicTenantStore.GetTenantByIdAsync(_options.DefaultTenantId.Value);
            if (tenant != null)
            {
                _logger.LogDebug("Tenant found from default ID: {TenantId}", _options.DefaultTenantId.Value);
                return tenant;
            }
            _logger.LogWarning("Default tenant not found with ID: {TenantId}", _options.DefaultTenantId.Value);
        }

        if (!string.IsNullOrEmpty(_options.DefaultTenantSlug))
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(_options.DefaultTenantSlug, StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                _logger.LogDebug("Tenant found from default slug: {Slug}", _options.DefaultTenantSlug);
                return tenant;
            }
            _logger.LogWarning("Default tenant not found with slug: {Slug}", _options.DefaultTenantSlug);
        }

        _logger.LogWarning("No default tenant configured");
        return null;
    }
}
