#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Logging;
using TenantIsolation.Constants;

namespace TenantIsolation.Services;

/// <summary>
/// Source-generated log messages for <see cref="TenantResolutionService"/>.
/// Claim values are never written to logs; only the claim type names and the outcome are recorded.
/// </summary>
internal static partial class TenantResolutionServiceLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Debug,
        Message = "Tenant {TenantId} resolved from HttpContext cache using strategy {Strategy}")]
    public static partial void ResolvedFromCache(ILogger logger, Guid tenantId, TenantResolutionStrategy? strategy);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Debug,
        Message = "Tenant {TenantId} resolved from request using strategy {Strategy}")]
    public static partial void ResolvedByStrategy(ILogger logger, Guid tenantId, TenantResolutionStrategy strategy);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Warning,
        Message = "Tenant not found from header {HeaderName} with value {HeaderValue}")]
    public static partial void HeaderTenantNotFound(ILogger logger, string headerName, string? headerValue);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Warning,
        Message = "Tenant not found from subdomain {Subdomain} of host {Host}")]
    public static partial void SubdomainTenantNotFound(ILogger logger, string subdomain, string host);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Warning,
        Message = "Tenant not found from claims (claim values omitted)")]
    public static partial void ClaimTenantNotFound(ILogger logger);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Warning,
        Message = "All tenant resolution strategies exhausted for {Method} {Path} from {RemoteIp}; host {Host}, header {HeaderName} with value {HeaderValue}")]
    public static partial void ResolutionExhausted(
        ILogger logger,
        string method,
        string path,
        string? remoteIp,
        string host,
        string headerName,
        string? headerValue);
}
