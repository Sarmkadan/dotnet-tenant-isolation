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

        TenantResolutionServiceLog.Initialized(_logger, _options.ResolutionStrategies.Count, string.Join(", ", _options.ResolutionStrategies));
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
            TenantResolutionServiceLog.HttpContextUnavailable(_logger);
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
                        TenantResolutionServiceLog.UnknownStrategy(_logger, strategy);
                        continue;
                }
            }
            catch (Exception ex)
            {
                TenantResolutionServiceLog.StrategyFailed(_logger, ex, strategy);
                continue;
            }

            if (tenant != null)
            {
                // Validate tenant is active
                if (tenant.Status != TenantStatus.Active)
                {
                    TenantResolutionServiceLog.TenantNotActive(_logger, tenant.Id, tenant.Status);
                    throw new TenantNotActiveException(tenant.Id, $"Tenant is {tenant.Status}");
                }

                // Cache in context for subsequent access within the same request
                httpContext.Items[TenantConstants.CurrentTenantContextKey] = tenant;
                httpContext.Items[TenantConstants.ResolvedStrategyContextKey] = strategy;

                TenantResolutionServiceLog.ResolvedByStrategy(_logger, tenant.Id, strategy);
                return new TenantResolutionResult(tenant, strategy);
            }
        }

        TenantResolutionServiceLog.ResolutionExhausted(_logger);

        // Strategy names are enum values from configuration, never client-supplied data.
        var configured = _options.ResolutionStrategies.Count == 0
            ? "none"
            : string.Join(", ", _options.ResolutionStrategies);
        throw new TenantNotResolvedException(
            $"No configured resolution strategy resolved a tenant. Configured strategies: {configured}");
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
        TenantResolutionServiceLog.AttemptingStrategy(_logger, TenantResolutionStrategy.Header);

        if (httpContext.Request.Headers.TryGetValue(_options.HeaderName, out var tenantIdValue))
        {
            if (Guid.TryParse(tenantIdValue.ToString(), out var tenantId))
            {
                var tenant = await _dynamicTenantStore.GetTenantByIdAsync(tenantId);
                if (tenant != null)
                {
                    TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.Header);
                    return tenant;
                }
                TenantResolutionServiceLog.StrategyTenantNotFound(_logger, TenantResolutionStrategy.Header);
            }
        }

        if (httpContext.Request.Headers.TryGetValue(TenantConstants.TenantSlugHeader, out var slugValue))
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(slugValue.ToString(), StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.Header);
                return tenant;
            }
            TenantResolutionServiceLog.StrategyTenantNotFound(_logger, TenantResolutionStrategy.Header);
        }

        return null;
    }

    /// <summary>
    /// Resolve tenant from query string (?tenantId=... or ?tenantSlug=...)
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromQueryStringAsync(HttpContext httpContext)
    {
        TenantResolutionServiceLog.AttemptingStrategy(_logger, TenantResolutionStrategy.QueryString);

        if (httpContext.Request.Query.TryGetValue("tenantId", out var tenantIdValue))
        {
            if (Guid.TryParse(tenantIdValue.ToString(), out var tenantId))
            {
                var tenant = await _dynamicTenantStore.GetTenantByIdAsync(tenantId);
                if (tenant != null)
                {
                    TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.QueryString);
                    return tenant;
                }
                TenantResolutionServiceLog.StrategyTenantNotFound(_logger, TenantResolutionStrategy.QueryString);
            }
        }

        if (httpContext.Request.Query.TryGetValue("tenantSlug", out var slugValue))
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(slugValue.ToString(), StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.QueryString);
                return tenant;
            }
            TenantResolutionServiceLog.StrategyTenantNotFound(_logger, TenantResolutionStrategy.QueryString);
        }

        return null;
    }

    /// <summary>
    /// Resolve tenant from route parameter.
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromRouteAsync(HttpContext httpContext)
    {
        TenantResolutionServiceLog.AttemptingStrategy(_logger, TenantResolutionStrategy.Route);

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
                    TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.Route);
                    return tenant;
                }
                TenantResolutionServiceLog.StrategyTenantNotFound(_logger, TenantResolutionStrategy.Route);
            }
        }

        if (routeData.Values.TryGetValue(TenantConstants.TenantSlugRouteParameter, out var slugValue))
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(slugValue?.ToString() ?? "", StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.Route);
                return tenant;
            }
            TenantResolutionServiceLog.StrategyTenantNotFound(_logger, TenantResolutionStrategy.Route);
        }

        return null;
    }

    /// <summary>
    /// Resolve tenant from user claims.
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromClaimsAsync(HttpContext httpContext)
    {
        TenantResolutionServiceLog.AttemptingStrategy(_logger, TenantResolutionStrategy.Claims);

        var user = httpContext.User;
        if (user == null || !user.Identity?.IsAuthenticated == true)
        {
            TenantResolutionServiceLog.StrategyNotApplicable(_logger, TenantResolutionStrategy.Claims, "user not authenticated");
            return null;
        }

        var tenantIdClaim = user.FindFirst(TenantConstants.TenantIdClaimType);
        if (tenantIdClaim != null && Guid.TryParse(tenantIdClaim.Value, out var tenantId))
        {
            var tenant = await _dynamicTenantStore.GetTenantByIdAsync(tenantId);
            if (tenant != null)
            {
                TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.Claims);
                return tenant;
            }
            TenantResolutionServiceLog.StrategyTenantNotFound(_logger, TenantResolutionStrategy.Claims);
        }

        var slugClaim = user.FindFirst(TenantConstants.TenantSlugClaimType);
        if (slugClaim != null)
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(slugClaim.Value, StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.Claims);
                return tenant;
            }
            TenantResolutionServiceLog.StrategyTenantNotFound(_logger, TenantResolutionStrategy.Claims);
        }

        return null;
    }

    /// <summary>
    /// Resolve tenant from subdomain.
    /// Uses IndexOf instead of Split to avoid allocating a string array per request.
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromSubdomainAsync(HttpContext httpContext)
    {
        TenantResolutionServiceLog.AttemptingStrategy(_logger, TenantResolutionStrategy.Subdomain);

        var host = httpContext.Request.Host.Host;
        if (string.IsNullOrEmpty(host))
        {
            TenantResolutionServiceLog.StrategyNotApplicable(_logger, TenantResolutionStrategy.Subdomain, "no host");
            return null;
        }

        // Extract subdomain without allocating a string[] via Split.
        var dotIndex = host.IndexOf('.');
        if (dotIndex <= 0 || dotIndex == host.Length - 1)
        {
            TenantResolutionServiceLog.StrategyNotApplicable(_logger, TenantResolutionStrategy.Subdomain, "no valid subdomain");
            return null;
        }

        var subdomain = host[..dotIndex];
        if (ReservedSubdomains.Contains(subdomain))
        {
            TenantResolutionServiceLog.StrategyNotApplicable(_logger, TenantResolutionStrategy.Subdomain, "reserved subdomain");
            return null;
        }

        var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
        var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(subdomain, StringComparison.OrdinalIgnoreCase));
        if (tenant != null)
        {
            TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.Subdomain);
            return tenant;
        }

        TenantResolutionServiceLog.StrategyTenantNotFound(_logger, TenantResolutionStrategy.Subdomain);
        return null;
    }

    /// <summary>
    /// Resolve tenant from default configuration.
    /// </summary>
    private async Task<Tenant?> ResolveTenantFromDefaultAsync(HttpContext httpContext)
    {
        TenantResolutionServiceLog.AttemptingStrategy(_logger, TenantResolutionStrategy.Default);

        if (_options.DefaultTenantId.HasValue)
        {
            var tenant = await _dynamicTenantStore.GetTenantByIdAsync(_options.DefaultTenantId.Value);
            if (tenant != null)
            {
                TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.Default);
                return tenant;
            }
            TenantResolutionServiceLog.DefaultTenantIdNotFound(_logger, _options.DefaultTenantId.Value);
        }

        if (!string.IsNullOrEmpty(_options.DefaultTenantSlug))
        {
            var tenants = await _dynamicTenantStore.GetAllActiveTenantsAsync();
            var tenant = tenants.FirstOrDefault(t => t.Slug.Equals(_options.DefaultTenantSlug, StringComparison.OrdinalIgnoreCase));
            if (tenant != null)
            {
                TenantResolutionServiceLog.StrategyTenantFound(_logger, TenantResolutionStrategy.Default);
                return tenant;
            }
            TenantResolutionServiceLog.DefaultTenantSlugNotFound(_logger);
        }

        TenantResolutionServiceLog.NoDefaultTenantConfigured(_logger);
        return null;
    }
}
