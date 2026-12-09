#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Logging;
using TenantIsolation.Constants;
using TenantIsolation.Models;

namespace TenantIsolation.Services;

/// <summary>
/// Source-generated log messages for <see cref="TenantResolutionService"/>.
/// Client-controlled values (header values, host, slugs, claim values) are never written to logs;
/// only the resolution strategy and the outcome are recorded.
/// </summary>
internal static partial class TenantResolutionServiceLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Debug,
        Message = "Tenant {TenantId} resolved from HttpContext cache using strategy {Strategy}")]
    public static partial void ResolvedFromCache(ILogger logger, Guid tenantId, TenantResolutionStrategy? strategy);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Debug,
        Message = "Tenant {TenantId} resolved from request using strategy {Strategy}")]
    public static partial void ResolvedByStrategy(ILogger logger, Guid tenantId, TenantResolutionStrategy strategy);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Debug,
        Message = "Tenant not found using strategy {Strategy}")]
    public static partial void StrategyTenantNotFound(ILogger logger, TenantResolutionStrategy strategy);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Debug,
        Message = "All tenant resolution strategies exhausted without resolving a tenant")]
    public static partial void ResolutionExhausted(ILogger logger);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Debug,
        Message = "TenantResolutionService initialized with {Count} strategies: {Strategies}")]
    public static partial void Initialized(ILogger logger, int count, string strategies);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Error,
        Message = "HTTP context not available")]
    public static partial void HttpContextUnavailable(ILogger logger);

    [LoggerMessage(EventId = 1007, Level = LogLevel.Warning,
        Message = "Unknown tenant resolution strategy: {Strategy}")]
    public static partial void UnknownStrategy(ILogger logger, TenantResolutionStrategy strategy);

    [LoggerMessage(EventId = 1008, Level = LogLevel.Error,
        Message = "Error resolving tenant using strategy {Strategy}")]
    public static partial void StrategyFailed(ILogger logger, Exception exception, TenantResolutionStrategy strategy);

    [LoggerMessage(EventId = 1009, Level = LogLevel.Warning,
        Message = "Tenant {TenantId} is not active (status: {Status})")]
    public static partial void TenantNotActive(ILogger logger, Guid tenantId, TenantStatus status);

    [LoggerMessage(EventId = 1010, Level = LogLevel.Debug,
        Message = "Attempting to resolve tenant using strategy {Strategy}")]
    public static partial void AttemptingStrategy(ILogger logger, TenantResolutionStrategy strategy);

    [LoggerMessage(EventId = 1011, Level = LogLevel.Debug,
        Message = "Tenant found using strategy {Strategy} (lookup value omitted)")]
    public static partial void StrategyTenantFound(ILogger logger, TenantResolutionStrategy strategy);

    [LoggerMessage(EventId = 1012, Level = LogLevel.Debug,
        Message = "Cannot resolve tenant using strategy {Strategy}: {Reason}")]
    public static partial void StrategyNotApplicable(ILogger logger, TenantResolutionStrategy strategy, string reason);

    [LoggerMessage(EventId = 1013, Level = LogLevel.Warning,
        Message = "Default tenant not found with ID: {TenantId}")]
    public static partial void DefaultTenantIdNotFound(ILogger logger, Guid tenantId);

    [LoggerMessage(EventId = 1014, Level = LogLevel.Warning,
        Message = "Default tenant not found with configured slug")]
    public static partial void DefaultTenantSlugNotFound(ILogger logger);

    [LoggerMessage(EventId = 1015, Level = LogLevel.Warning,
        Message = "No default tenant configured")]
    public static partial void NoDefaultTenantConfigured(ILogger logger);
}
