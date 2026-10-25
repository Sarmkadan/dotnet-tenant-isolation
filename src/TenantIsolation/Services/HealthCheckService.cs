#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenantIsolation.Data;

namespace TenantIsolation.Services;

/// <summary>
/// Health check status
/// </summary>
public enum HealthStatus
{
    Healthy,
    Degraded,
    Unhealthy
}

/// <summary>
/// Component health information
/// </summary>
public class ComponentHealthInfo
{
    /// <summary>
    /// Name of the component being checked
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Current health status of the component
    /// </summary>
    public HealthStatus Status { get; set; } = HealthStatus.Healthy;

    /// <summary>
    /// Human-readable message describing the component health
    /// </summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>
    /// Response time of the health check in milliseconds
    /// </summary>
    public long ResponseTimeMs { get; set; }

    /// <summary>
    /// Timestamp when the component was checked
    /// </summary>
    public DateTime CheckedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Returns a string representation of the component health information
    /// </summary>
    public override string ToString()
    {
        return $"ComponentHealthInfo {{ Name = {Name}, Status = {Status}, Message = {Message}, ResponseTimeMs = {ResponseTimeMs}, CheckedAt = {CheckedAt} }}";
    }
}

/// <summary>
/// Overall system health report
/// </summary>
public class HealthReport
{
    private const string HealthyMessage = "All systems operational";
    private const string UnhealthyMessage = "System is unavailable";
    private const string UnknownStatusMessage = "Unknown status";

    /// <summary>
    /// Overall health status of the system
    /// </summary>
    public HealthStatus Status { get; set; } = HealthStatus.Healthy;

    /// <summary>
    /// Timestamp when the health check was performed
    /// </summary>
    public DateTime CheckedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Dictionary of component health information keyed by component name
    /// </summary>
    public Dictionary<string, ComponentHealthInfo> Components { get; set; } = new();

    /// <summary>
    /// Total duration of all health checks performed
    /// </summary>
    public TimeSpan TotalCheckDuration { get; set; }

    /// <summary>
    /// Get overall message describing system health
    /// </summary>
    public string GetMessage()
    {
        return Status switch
        {
            HealthStatus.Healthy => HealthyMessage,
            HealthStatus.Degraded => $"{Components.Values.Count(c => c.Status != HealthStatus.Healthy)} component(s) degraded",
            HealthStatus.Unhealthy => UnhealthyMessage,
            _ => UnknownStatusMessage
        };
    }
}

/// <summary>
/// Health check service interface
/// </summary>
public interface IHealthCheckService
{
    /// <summary>
    /// Perform comprehensive health check
    /// </summary>
    /// <returns>A task representing the asynchronous operation, containing the health report</returns>
    Task<HealthReport> PerformHealthCheckAsync();

    /// <summary>
    /// Check specific component health
    /// </summary>
    /// <param name="componentName">Name of the component to check</param>
    /// <returns>A task representing the asynchronous operation, containing the component health information</returns>
    Task<ComponentHealthInfo> CheckComponentAsync(string componentName);

    /// <summary>
    /// Get cached health report
    /// </summary>
    /// <returns>The cached health report, or null if no report has been generated</returns>
    HealthReport? GetCachedHealthReport();
}

/// <summary>
/// Health check service implementation
/// Monitors database, cache, and event bus health
/// </summary>
public class HealthCheckService : IHealthCheckService
{
    private const string DatabaseComponentName = "database";
    private const string CacheComponentName = "cache";
    private const string EventBusComponentName = "eventbus";

    private const string DatabaseUnreachableMessage = "Cannot connect to database";
    private const string CacheOperationalMessage = "In-memory cache operational";
    private const string EventBusOperationalMessage = "Event bus operational";
    private const string UnknownComponentMessage = "Unknown component";

    private const int SlowDatabaseThresholdMs = 1000;
    private const int CacheResponseTimeMs = 2;
    private const int EventBusResponseTimeMs = 1;
    private const int FailedCheckResponseTimeMs = 0;

    private static readonly TimeSpan ReportCacheExpiry = TimeSpan.FromSeconds(30);

    private readonly TenantDbContext _dbContext;
    private readonly ILogger<HealthCheckService> _logger;
    private readonly ConcurrentDictionary<string, ComponentHealthInfo> _componentCache;

    private HealthReport? _cachedReport;
    private DateTime _lastCheckTime = DateTime.MinValue;

    /// <summary>
    /// Initializes a new instance of the <see cref="HealthCheckService"/> class
    /// </summary>
    /// <param name="dbContext">The database context used for health checks</param>
    /// <param name="logger">The logger used for health check diagnostics</param>
    public HealthCheckService(TenantDbContext dbContext, ILogger<HealthCheckService> logger)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(logger);

        _dbContext = dbContext;
        _logger = logger;
        _componentCache = new ConcurrentDictionary<string, ComponentHealthInfo>();
    }

    /// <summary>
    /// Perform comprehensive health check
    /// </summary>
    /// <returns>A task representing the asynchronous operation, containing the health report</returns>
    public async Task<HealthReport> PerformHealthCheckAsync()
    {
        // Return cached report if still valid
        if (_cachedReport != null && DateTime.UtcNow - _lastCheckTime < ReportCacheExpiry)
        {
            _logger.LogDebug("Returning cached health report");
            return _cachedReport;
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var components = new Dictionary<string, ComponentHealthInfo>();

        // Check database
        var dbHealth = await CheckComponentAsync(DatabaseComponentName);
        components[DatabaseComponentName] = dbHealth;

        // Check cache (simulated)
        var cacheHealth = new ComponentHealthInfo
        {
            Name = CacheComponentName,
            Status = HealthStatus.Healthy,
            Message = CacheOperationalMessage,
            ResponseTimeMs = CacheResponseTimeMs,
            CheckedAt = DateTime.UtcNow
        };
        components[CacheComponentName] = cacheHealth;

        // Check event bus (simulated)
        var eventBusHealth = new ComponentHealthInfo
        {
            Name = EventBusComponentName,
            Status = HealthStatus.Healthy,
            Message = EventBusOperationalMessage,
            ResponseTimeMs = EventBusResponseTimeMs,
            CheckedAt = DateTime.UtcNow
        };
        components[EventBusComponentName] = eventBusHealth;

        stopwatch.Stop();

        // Determine overall health
        var unhealthyCount = components.Values.Count(c => c.Status == HealthStatus.Unhealthy);
        var degradedCount = components.Values.Count(c => c.Status == HealthStatus.Degraded);

        var overallStatus = unhealthyCount > 0
            ? HealthStatus.Unhealthy
            : degradedCount > 0
            ? HealthStatus.Degraded
            : HealthStatus.Healthy;

        _cachedReport = new HealthReport
        {
            Status = overallStatus,
            Components = components,
            TotalCheckDuration = stopwatch.Elapsed,
            CheckedAt = DateTime.UtcNow
        };

        _lastCheckTime = DateTime.UtcNow;

        _logger.LogInformation("Health check completed. Status: {Status}. Duration: {Duration}ms",
            overallStatus, stopwatch.ElapsedMilliseconds);

        return _cachedReport;
    }

    /// <summary>
    /// Check specific component health
    /// </summary>
    /// <param name="componentName">Name of the component to check</param>
    /// <returns>A task representing the asynchronous operation, containing the component health information</returns>
    public async Task<ComponentHealthInfo> CheckComponentAsync(string componentName)
    {
        ArgumentNullException.ThrowIfNull(componentName);

        return componentName.ToLowerInvariant() switch
        {
            DatabaseComponentName => await CheckDatabaseAsync(),
            CacheComponentName => CheckCache(),
            EventBusComponentName => CheckEventBus(),
            _ => new ComponentHealthInfo
            {
                Name = componentName,
                Status = HealthStatus.Unhealthy,
                Message = UnknownComponentMessage
            }
        };
    }

    /// <summary>
    /// Get cached health report
    /// </summary>
    /// <returns>The cached health report, or null if no report has been generated</returns>
    public HealthReport? GetCachedHealthReport()
    {
        return _cachedReport;
    }

    /// <summary>
    /// Check database connectivity
    /// </summary>
    private async Task<ComponentHealthInfo> CheckDatabaseAsync()
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            // Try to execute a simple query
            var canConnect = await _dbContext.Database.CanConnectAsync();
            stopwatch.Stop();

            if (!canConnect)
            {
                _logger.LogWarning("Database connection check failed");
                return new ComponentHealthInfo
                {
                    Name = DatabaseComponentName,
                    Status = HealthStatus.Unhealthy,
                    Message = DatabaseUnreachableMessage,
                    ResponseTimeMs = stopwatch.ElapsedMilliseconds
                };
            }

            // Check if we can query
            var tenantCount = await _dbContext.Tenants.CountAsync();

            return new ComponentHealthInfo
            {
                Name = DatabaseComponentName,
                Status = stopwatch.ElapsedMilliseconds > SlowDatabaseThresholdMs ? HealthStatus.Degraded : HealthStatus.Healthy,
                Message = $"Database operational. {tenantCount} tenants found.",
                ResponseTimeMs = stopwatch.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Database health check failed");

            return new ComponentHealthInfo
            {
                Name = DatabaseComponentName,
                Status = HealthStatus.Unhealthy,
                Message = $"Database check failed: {ex.Message}",
                ResponseTimeMs = stopwatch.ElapsedMilliseconds
            };
        }
    }

    /// <summary>
    /// Check in-memory cache
    /// </summary>
    private ComponentHealthInfo CheckCache()
    {
        try
        {
            // In a real scenario, you'd test cache operations
            return new ComponentHealthInfo
            {
                Name = CacheComponentName,
                Status = HealthStatus.Healthy,
                Message = CacheOperationalMessage,
                ResponseTimeMs = CacheResponseTimeMs
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cache health check failed");
            return new ComponentHealthInfo
            {
                Name = CacheComponentName,
                Status = HealthStatus.Unhealthy,
                Message = $"Cache check failed: {ex.Message}",
                ResponseTimeMs = FailedCheckResponseTimeMs
            };
        }
    }

    /// <summary>
    /// Check event bus
    /// </summary>
    private ComponentHealthInfo CheckEventBus()
    {
        try
        {
            // In a real scenario, you'd test event publishing/subscribing
            return new ComponentHealthInfo
            {
                Name = EventBusComponentName,
                Status = HealthStatus.Healthy,
                Message = EventBusOperationalMessage,
                ResponseTimeMs = EventBusResponseTimeMs
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event bus health check failed");
            return new ComponentHealthInfo
            {
                Name = EventBusComponentName,
                Status = HealthStatus.Unhealthy,
                Message = $"Event bus check failed: {ex.Message}",
                ResponseTimeMs = FailedCheckResponseTimeMs
            };
        }
    }
}

/// <summary>
/// Extension method to register health check service
/// </summary>
public static class HealthCheckServiceExtensions
{
    /// <summary>
    /// Register the health check service with the dependency injection container
    /// </summary>
    /// <param name="services">The service collection to add the health check service to</param>
    /// <returns>The service collection for chaining</returns>
    public static IServiceCollection AddHealthCheckService(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped<IHealthCheckService, HealthCheckService>();
        return services;
    }
}
