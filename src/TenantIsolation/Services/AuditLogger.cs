#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TenantIsolation.Services;

/// <summary>
/// Audit log entry for tracking important system events and user actions
/// Used for compliance, security monitoring, and troubleshooting
/// </summary>
public class AuditLogEntry
{
    /// <summary>
    /// Unique identifier of the audit entry (N-format GUID)
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// UTC time at which the event occurred
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Identifier of the tenant the event belongs to
    /// </summary>
    public Guid TenantId { get; set; }

    /// <summary>
    /// Identifier of the user who performed the action, or null for system actions
    /// </summary>
    public string? UserId { get; set; }

    /// <summary>
    /// Human-readable description of the action (e.g. "Create Order")
    /// </summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>
    /// Name of the resource type the action was performed on
    /// </summary>
    public string Resource { get; set; } = string.Empty;

    /// <summary>
    /// Identifier of the affected resource instance, if any
    /// </summary>
    public string? ResourceId { get; set; }

    /// <summary>
    /// Categorized type of the action
    /// </summary>
    public AuditAction ActionType { get; set; }

    /// <summary>
    /// Optional free-form details about the event
    /// </summary>
    public string? Details { get; set; }

    /// <summary>
    /// Whether the action completed successfully
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// Error message for failed actions, if any
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// IP address the request originated from, if known
    /// </summary>
    public string? IpAddress { get; set; }

    /// <summary>
    /// Changed fields associated with the action, keyed by field name
    /// </summary>
    public Dictionary<string, object> ChangeSet { get; set; } = new();
}

/// <summary>
/// Audit action types
/// </summary>
public enum AuditAction
{
    /// <summary>
    /// Resource creation
    /// </summary>
    Create,

    /// <summary>
    /// Resource read or retrieval
    /// </summary>
    Read,

    /// <summary>
    /// Resource modification
    /// </summary>
    Update,

    /// <summary>
    /// Resource removal
    /// </summary>
    Delete,

    /// <summary>
    /// Resource activation
    /// </summary>
    Activate,

    /// <summary>
    /// Resource suspension
    /// </summary>
    Suspend,

    /// <summary>
    /// Data export
    /// </summary>
    Export,

    /// <summary>
    /// Data import
    /// </summary>
    Import,

    /// <summary>
    /// User sign-in
    /// </summary>
    Login,

    /// <summary>
    /// User sign-out
    /// </summary>
    Logout,

    /// <summary>
    /// Change of configuration settings
    /// </summary>
    ConfigChange,

    /// <summary>
    /// Change of permissions or roles
    /// </summary>
    PermissionChange
}

/// <summary>
/// Audit logger interface
/// </summary>
public interface IAuditLogger
{
    /// <summary>
    /// Log audit event
    /// </summary>
    Task LogAsync(AuditLogEntry entry);

    /// <summary>
    /// Get audit logs for tenant
    /// </summary>
    Task<IEnumerable<AuditLogEntry>> GetLogsAsync(Guid tenantId, int limit = 100);

    /// <summary>
    /// Get audit logs for specific user
    /// </summary>
    Task<IEnumerable<AuditLogEntry>> GetUserLogsAsync(string userId, int limit = 100);

    /// <summary>
    /// Get audit logs for resource
    /// </summary>
    Task<IEnumerable<AuditLogEntry>> GetResourceLogsAsync(Guid tenantId, string resource, string resourceId, int limit = 100);

    /// <summary>
    /// Clear old logs (retention policy)
    /// </summary>
    Task ClearOldLogsAsync(int retentionDays = 90);

    /// <summary>
    /// Query audit logs with filters
    /// </summary>
    /// <param name="tenantId">Tenant ID to filter by</param>
    /// <param name="from">Start date (inclusive)</param>
    /// <param name="to">End date (inclusive)</param>
    /// <param name="maxResults">Maximum number of results to return</param>
    /// <returns>Matching audit entries ordered by timestamp (newest first)</returns>
    Task<IEnumerable<AuditLogEntry>> Query(Guid tenantId, DateTime from, DateTime to, int maxResults = 100);
}

/// <summary>
/// Audit logger implementation
/// Stores logs in memory (should be replaced with persistent storage in production)
/// </summary>
public class AuditLogger : IAuditLogger
{
    private readonly ConcurrentDictionary<string, AuditLogEntry> _logs;
    private readonly ILogger<AuditLogger> _logger;
    private readonly LinkedList<AuditLogEntry> _ringBuffer;
    private readonly object _ringBufferLock = new object();
    private const int MaxRingBufferSize = 1000;

    /// <summary>
    /// Initializes a new instance of the <see cref="AuditLogger"/> class
    /// </summary>
    /// <param name="logger">Logger used to write audit events to the application log</param>
    public AuditLogger(ILogger<AuditLogger> logger)
    {
        _logs = new ConcurrentDictionary<string, AuditLogEntry>();
        _logger = logger;
        _ringBuffer = new LinkedList<AuditLogEntry>();
    }

    /// <summary>
    /// Stores an audit entry in memory and writes it to the application log
    /// </summary>
    /// <param name="entry">Audit entry to store</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="entry"/> is null</exception>
    /// <exception cref="InvalidOperationException">Thrown when an entry with the same Id is already stored</exception>
    public async Task LogAsync(AuditLogEntry entry)
    {
        if (entry == null)
            throw new ArgumentNullException(nameof(entry));

        if (!_logs.TryAdd(entry.Id, entry))
            throw new InvalidOperationException("Failed to log audit entry");

        _logger.LogInformation(
            "[AUDIT] {Action} {Resource} {ResourceId} by {UserId} for tenant {TenantId}. Success: {Success}",
            entry.Action, entry.Resource, entry.ResourceId, entry.UserId, entry.TenantId, entry.Success);

        // Add to ring buffer for Query method
        lock (_ringBufferLock)
        {
            _ringBuffer.AddFirst(entry);
            if (_ringBuffer.Count > MaxRingBufferSize)
            {
                _ringBuffer.RemoveLast();
            }
        }

        await Task.CompletedTask;
    }

    /// <summary>
    /// Gets the most recent audit logs for a tenant
    /// </summary>
    /// <param name="tenantId">Tenant ID to filter by</param>
    /// <param name="limit">Maximum number of entries to return</param>
    /// <returns>Audit entries for the tenant, newest first</returns>
    public async Task<IEnumerable<AuditLogEntry>> GetLogsAsync(Guid tenantId, int limit = 100)
    {
        _logger.LogInformation("Getting audit logs for tenant {TenantId} with limit {Limit}", tenantId, limit);

        var logs = _logs.Values
            .Where(l => l.TenantId == tenantId)
            .OrderByDescending(l => l.Timestamp)
            .Take(limit)
            .ToList();

        _logger.LogInformation("Retrieved {Count} audit logs for tenant {TenantId}", logs.Count, tenantId);

        return await Task.FromResult(logs);
    }

    /// <summary>
    /// Gets the most recent audit logs for a specific user
    /// </summary>
    /// <param name="userId">User ID to filter by</param>
    /// <param name="limit">Maximum number of entries to return</param>
    /// <returns>Audit entries for the user, newest first</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="userId"/> is null</exception>
    public async Task<IEnumerable<AuditLogEntry>> GetUserLogsAsync(string userId, int limit = 100)
    {
        ArgumentNullException.ThrowIfNull(userId);

        var logs = _logs.Values
            .Where(l => l.UserId == userId)
            .OrderByDescending(l => l.Timestamp)
            .Take(limit)
            .ToList();

        return await Task.FromResult(logs);
    }

    /// <summary>
    /// Gets the most recent audit logs for a specific resource within a tenant
    /// </summary>
    /// <param name="tenantId">Tenant ID to filter by</param>
    /// <param name="resource">Resource type name to filter by</param>
    /// <param name="resourceId">Resource instance ID to filter by</param>
    /// <param name="limit">Maximum number of entries to return</param>
    /// <returns>Audit entries for the resource, newest first</returns>
    public async Task<IEnumerable<AuditLogEntry>> GetResourceLogsAsync(
        Guid tenantId,
        string resource,
        string resourceId,
        int limit = 100)
    {
        var logs = _logs.Values
            .Where(l => l.TenantId == tenantId &&
                       l.Resource == resource &&
                       l.ResourceId == resourceId)
            .OrderByDescending(l => l.Timestamp)
            .Take(limit)
            .ToList();

        return await Task.FromResult(logs);
    }

    /// <summary>
    /// Removes audit logs older than the retention period
    /// </summary>
    /// <param name="retentionDays">Number of days to keep logs; entries older than this are removed</param>
    public async Task ClearOldLogsAsync(int retentionDays = 90)
    {
        var cutoffDate = DateTime.UtcNow.AddDays(-retentionDays);
        var oldLogs = _logs.Values
            .Where(l => l.Timestamp < cutoffDate)
            .Select(l => l.Id)
            .ToList();

        var removedCount = 0;
        foreach (var logId in oldLogs)
        {
            if (_logs.TryRemove(logId, out _))
                removedCount++;
        }

        _logger.LogInformation("Cleared {Count} old audit logs", removedCount);
        await Task.CompletedTask;
    }

    /// <summary>
    /// Queries audit logs for a tenant within a time range, checking the in-memory ring buffer
    /// first and then the main store
    /// </summary>
    /// <param name="tenantId">Tenant ID to filter by</param>
    /// <param name="from">Start date (inclusive)</param>
    /// <param name="to">End date (inclusive)</param>
    /// <param name="maxResults">Maximum number of results to return; non-positive values default to 100</param>
    /// <returns>Matching audit entries ordered by timestamp (newest first)</returns>
    public async Task<IEnumerable<AuditLogEntry>> Query(Guid tenantId, DateTime from, DateTime to, int maxResults = 100)
    {
        if (maxResults <= 0)
            maxResults = 100;

        // Query from ring buffer first (most recent entries)
        List<AuditLogEntry> results = new List<AuditLogEntry>();

        lock (_ringBufferLock)
        {
            foreach (var entry in _ringBuffer)
            {
                if (entry.TenantId == tenantId &&
                    entry.Timestamp >= from &&
                    entry.Timestamp <= to)
                {
                    results.Add(entry);
                    if (results.Count >= maxResults)
                        break;
                }
            }
        }

        // If we need more results or ring buffer is empty, query from main storage
        if (results.Count < maxResults)
        {
            var additionalResults = _logs.Values
                .Where(l => l.TenantId == tenantId &&
                           l.Timestamp >= from &&
                           l.Timestamp <= to)
                .OrderByDescending(l => l.Timestamp)
                .Take(maxResults - results.Count)
                .ToList();

            results.AddRange(additionalResults);
        }

        return await Task.FromResult(results.OrderByDescending(e => e.Timestamp));
    }
}

/// <summary>
/// Helper extensions for audit logging
/// </summary>
public static class AuditLoggerExtensions
{
    /// <summary>
    /// Log create action
    /// </summary>
    public static async Task LogCreateAsync(
        this IAuditLogger logger,
        Guid tenantId,
        string? userId,
        string resource,
        string resourceId,
        Dictionary<string, object>? changeSet = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(resourceId);

        var entry = new AuditLogEntry
        {
            TenantId = tenantId,
            UserId = userId,
            Action = $"Create {resource}",
            Resource = resource,
            ResourceId = resourceId,
            ActionType = AuditAction.Create,
            Success = true,
            ChangeSet = changeSet ?? new Dictionary<string, object>()
        };

        await logger.LogAsync(entry);
    }

    /// <summary>
    /// Log update action
    /// </summary>
    public static async Task LogUpdateAsync(
        this IAuditLogger logger,
        Guid tenantId,
        string? userId,
        string resource,
        string resourceId,
        Dictionary<string, object>? changeSet = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(resourceId);

        var entry = new AuditLogEntry
        {
            TenantId = tenantId,
            UserId = userId,
            Action = $"Update {resource}",
            Resource = resource,
            ResourceId = resourceId,
            ActionType = AuditAction.Update,
            Success = true,
            ChangeSet = changeSet ?? new Dictionary<string, object>()
        };

        await logger.LogAsync(entry);
    }

    /// <summary>
    /// Log delete action
    /// </summary>
    public static async Task LogDeleteAsync(
        this IAuditLogger logger,
        Guid tenantId,
        string? userId,
        string resource,
        string resourceId)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(resourceId);

        var entry = new AuditLogEntry
        {
            TenantId = tenantId,
            UserId = userId,
            Action = $"Delete {resource}",
            Resource = resource,
            ResourceId = resourceId,
            ActionType = AuditAction.Delete,
            Success = true
        };

        await logger.LogAsync(entry);
    }

    /// <summary>
    /// Log failed action
    /// </summary>
    public static async Task LogFailureAsync(
        this IAuditLogger logger,
        Guid tenantId,
        string? userId,
        string action,
        string resource,
        string? errorMessage = null)
    {
        var entry = new AuditLogEntry
        {
            TenantId = tenantId,
            UserId = userId,
            Action = action,
            Resource = resource,
            Success = false,
            ErrorMessage = errorMessage
        };

        await logger.LogAsync(entry);
    }
}

/// <summary>
/// Extension method to register audit logger
/// </summary>
public static class AuditLoggerServiceExtensions
{
    /// <summary>
    /// Registers <see cref="IAuditLogger"/> as a singleton implemented by <see cref="AuditLogger"/>
    /// </summary>
    /// <param name="services">Service collection to register the audit logger in</param>
    /// <returns>The same service collection, for chaining</returns>
    public static IServiceCollection AddAuditLogger(this IServiceCollection services)
    {
        services.AddSingleton<IAuditLogger, AuditLogger>();
        return services;
    }
}
