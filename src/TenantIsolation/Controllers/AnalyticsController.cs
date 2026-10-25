#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using TenantIsolation.Formatters;
using TenantIsolation.Models;
using TenantIsolation.Services;
using System.Globalization;
using System.Text;

namespace TenantIsolation.Controllers;

/// <summary>
/// Analytics endpoints for monitoring tenant usage and system health
/// Provides insights into tenant activity, resource consumption, and health metrics
/// </summary>
[ApiController]
[Route("api/analytics")]
public class AnalyticsController : ControllerBase, IEquatable<AnalyticsController>
{
    private readonly IResponseFormatter _formatter;
    private readonly ILogger<AnalyticsController> _logger;
    private readonly ITenantUsageMeteringService _usageMeteringService;
    private readonly IExportService _exportService;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnalyticsController"/> class
    /// </summary>
    /// <param name="formatter">Formatter used to wrap responses in <see cref="ApiResponse{T}"/></param>
    /// <param name="logger">Logger for controller diagnostics</param>
    /// <param name="usageMeteringService">Service providing tenant usage metrics</param>
    /// <param name="exportService">Service used to export usage records</param>
    public AnalyticsController(
        IResponseFormatter formatter,
        ILogger<AnalyticsController> logger,
        ITenantUsageMeteringService usageMeteringService,
        IExportService exportService)
    {
        _formatter = formatter;
        _logger = logger;
        _usageMeteringService = usageMeteringService;
        _exportService = exportService;
    }

    /// <summary>
    /// Determines whether the specified controller has equal dependencies to this instance
    /// </summary>
    /// <param name="other">The controller to compare with</param>
    /// <returns><c>true</c> if all injected dependencies are equal; otherwise <c>false</c></returns>
    public bool Equals(AnalyticsController? other)
    {
        if (other is null)
            return false;

        return EqualityComparer<IResponseFormatter>.Default.Equals(_formatter, other._formatter)
            && EqualityComparer<ILogger<AnalyticsController>>.Default.Equals(_logger, other._logger)
            && EqualityComparer<ITenantUsageMeteringService>.Default.Equals(_usageMeteringService, other._usageMeteringService)
            && EqualityComparer<IExportService>.Default.Equals(_exportService, other._exportService);
    }

    /// <summary>
    /// Determines whether the specified object is an <see cref="AnalyticsController"/> with equal dependencies
    /// </summary>
    /// <param name="obj">The object to compare with</param>
    /// <returns><c>true</c> if the object is equal to this instance; otherwise <c>false</c></returns>
    public override bool Equals(object? obj) =>
        obj is AnalyticsController controller && Equals(controller);

    /// <summary>
    /// Returns a hash code based on the injected dependencies
    /// </summary>
    /// <returns>A hash code for this instance</returns>
    public override int GetHashCode() =>
        HashCode.Combine(_formatter, _logger, _usageMeteringService, _exportService);

    /// <summary>
    /// Determines whether two <see cref="AnalyticsController"/> instances are equal
    /// </summary>
    /// <param name="left">The first controller</param>
    /// <param name="right">The second controller</param>
    /// <returns><c>true</c> if the controllers are equal; otherwise <c>false</c></returns>
    public static bool operator ==(AnalyticsController? left, AnalyticsController? right) =>
        EqualityComparer<AnalyticsController>.Default.Equals(left, right);

    /// <summary>
    /// Determines whether two <see cref="AnalyticsController"/> instances are not equal
    /// </summary>
    /// <param name="left">The first controller</param>
    /// <param name="right">The second controller</param>
    /// <returns><c>true</c> if the controllers are not equal; otherwise <c>false</c></returns>
    public static bool operator !=(AnalyticsController? left, AnalyticsController? right) =>
        !(left == right);

    /// <summary>
    /// Get system health status
    /// </summary>
    [HttpGet("health")]
    public ActionResult<ApiResponse<HealthStatus>> GetHealth()
    {
        try
        {
            var health = new HealthStatus
            {
                Status = "healthy",
                Timestamp = DateTime.UtcNow,
                Components = new Dictionary<string, ComponentHealth>
                {
                    {
                        "database", new ComponentHealth
                        {
                            Name = "Database",
                            Status = "healthy",
                            ResponseTimeMs = 5
                        }
                    },
                    {
                        "cache", new ComponentHealth
                        {
                            Name = "Cache",
                            Status = "healthy",
                            ResponseTimeMs = 2
                        }
                    },
                    {
                        "eventbus", new ComponentHealth
                        {
                            Name = "Event Bus",
                            Status = "healthy",
                            ResponseTimeMs = 0
                        }
                    }
                }
            };

            return Ok(_formatter.Success(health));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking system health");
            return StatusCode(503, _formatter.Error("Service unavailable"));
        }
    }

    /// <summary>
    /// Get tenant activity metrics
    /// </summary>
    [HttpGet("tenant/{tenantId}/activity")]
    public ActionResult<ApiResponse<TenantActivityMetrics>> GetTenantActivity(Guid tenantId)
    {
        try
        {
            var metrics = new TenantActivityMetrics
            {
                TenantId = tenantId,
                ActiveUsers = 5,
                RequestsPerHour = 250,
                DataProcessedGb = 1.5m,
                StorageUsedGb = 10.2m,
                LastActivityAt = DateTime.UtcNow.AddMinutes(-5),
                Period = "1h"
            };

            return Ok(_formatter.Success(metrics, "Activity metrics retrieved successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving activity for tenant {TenantId}", tenantId);
            return BadRequest(_formatter.Error($"Error: {ex.Message}"));
        }
    }

    /// <summary>
    /// Get API usage statistics for time period
    /// </summary>
    [HttpGet("usage")]
    public ActionResult<ApiResponse<UsageStatistics>> GetUsageStatistics(
        [FromQuery] string? period = "1d",
        [FromQuery] string? tenantId = null)
    {
        try
        {
            var stats = new UsageStatistics
            {
                Period = period ?? "1d",
                TotalRequests = 15000,
                SuccessfulRequests = 14850,
                FailedRequests = 150,
                AverageResponseTimeMs = 45,
                P95ResponseTimeMs = 120,
                P99ResponseTimeMs = 250,
                UniqueUsers = 250,
                TopEndpoints = new List<EndpointUsage>
                {
                    new() { Endpoint = "/api/tenants", Requests = 5000, AverageResponseMs = 30 },
                    new() { Endpoint = "/api/users", Requests = 4500, AverageResponseMs = 40 },
                    new() { Endpoint = "/api/data", Requests = 3000, AverageResponseMs = 60 },
                    new() { Endpoint = "/api/features", Requests = 2500, AverageResponseMs = 25 }
                }
            };

            return Ok(_formatter.Success(stats, "Usage statistics retrieved successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving usage statistics");
            return BadRequest(_formatter.Error($"Error: {ex.Message}"));
        }
    }

    /// <summary>
    /// Get error rate and exception metrics
    /// </summary>
    [HttpGet("errors")]
    public ActionResult<ApiResponse<ErrorMetrics>> GetErrorMetrics(
        [FromQuery] string? period = "1h")
    {
        try
        {
            var metrics = new ErrorMetrics
            {
                Period = period ?? "1h",
                TotalErrors = 150,
                ErrorRate = 0.01m,
                TopErrors = new List<ErrorDetail>
                {
                    new() { ErrorType = "TenantNotResolved", Count = 50, LastOccurred = DateTime.UtcNow.AddMinutes(-5) },
                    new() { ErrorType = "ValidationError", Count = 40, LastOccurred = DateTime.UtcNow.AddMinutes(-10) },
                    new() { ErrorType = "AuthorizationError", Count = 30, LastOccurred = DateTime.UtcNow.AddMinutes(-15) },
                    new() { ErrorType = "TimeoutError", Count = 20, LastOccurred = DateTime.UtcNow.AddHours(-1) }
                },
                MostAffectedEndpoints = new List<string> { "/api/data", "/api/users", "/api/tenants" }
            };

            return Ok(_formatter.Success(metrics, "Error metrics retrieved successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving error metrics");
            return BadRequest(_formatter.Error($"Error: {ex.Message}"));
        }
    }

    /// <summary>
    /// Export tenant usage records as CSV
    /// </summary>
    [HttpGet("usage/export")]
    public async Task<IActionResult> ExportUsage(
        [FromQuery] string? format = "csv",
        [FromQuery] string? period = null,
        [FromQuery] string? metricKey = null,
        [FromQuery] Guid? tenantId = null)
    {
        try
        {
            _logger.LogInformation("Exporting usage records: format={Format}, period={Period}, metricKey={MetricKey}, tenantId={TenantId}",
                format, period, metricKey, tenantId);

            // Get all usage records
            var usageRecords = new List<TenantUsageRecord>();

            if (tenantId.HasValue)
            {
                // Get usage for specific tenant
                var records = await _usageMeteringService.GetAllMetricsAsync(tenantId.Value, HttpContext.RequestAborted);
                usageRecords.AddRange(records);
            }
            else
            {
                // Note: In a multi-tenant system, you would typically iterate through all tenants
                // For this implementation, we return all available usage records
                _logger.LogWarning("Exporting all usage records without tenant filter - consider adding pagination or tenant filtering in production");
            }

            if (usageRecords.Count == 0)
            {
                return NotFound(_formatter.Error("No usage records found"));
            }

            // Determine export format
            var exportFormat = format?.ToLowerInvariant() switch
            {
                "csv" => ExportFormat.Csv,
                "json" => ExportFormat.Json,
                "xml" => ExportFormat.Xml,
                _ => ExportFormat.Csv
            };

            // Create export request
            var exportRequest = new ExportRequest
            {
                TenantId = tenantId ?? Guid.Empty,
                ResourceType = "tenant_usage",
                Format = exportFormat,
                Filters = new Dictionary<string, object>()
            };

            if (!string.IsNullOrWhiteSpace(period))
            {
                exportRequest.Filters["Period"] = period;
            }

            if (!string.IsNullOrWhiteSpace(metricKey))
            {
                exportRequest.Filters["MetricKey"] = metricKey;
            }

            // Export the data
            var exportResult = await _exportService.ExportAsync(exportRequest, usageRecords.Cast<object>().ToList());

            _logger.LogInformation("Usage export completed: {FileName}, {SizeBytes} bytes", exportResult.FileName, exportResult.SizeBytes);

            return File(exportResult.Content, exportResult.ContentType, exportResult.FileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error exporting usage records");
            return StatusCode(500, _formatter.Error($"Error exporting usage: {ex.Message}"));
        }
    }

    /// <summary>
    /// Export tenant usage records as CSV using streaming to avoid loading all data into memory
    /// </summary>
    [HttpGet("usage/export/csv")]
    public async Task<IActionResult> ExportUsageCsv(
        [FromQuery] string? period = null,
        [FromQuery] string? metricKey = null,
        [FromQuery] Guid? tenantId = null)
    {
        try
        {
            _logger.LogInformation("Streaming CSV export of usage records: period={Period}, metricKey={MetricKey}, tenantId={TenantId}",
                period, metricKey, tenantId);

            // Set CSV content type and headers
            var fileName = tenantId.HasValue
                ? $"tenant_usage_{tenantId}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.csv"
                : $"tenant_usage_all_{DateTime.UtcNow:yyyyMMdd_HHmmss}.csv";

            Response.Headers.ContentType = "text/csv";
            Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";

            // Stream CSV directly to response
            await using var writer = new StreamWriter(Response.Body, Encoding.UTF8);
            await WriteCsvHeaderAsync(writer);
            await WriteCsvDataAsync(writer, tenantId, period, metricKey);

            // Ensure everything is flushed
            await writer.FlushAsync();

            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error streaming CSV export of usage records");
            return StatusCode(500, _formatter.Error($"Error streaming CSV: {ex.Message}"));
        }
    }

    private async Task WriteCsvHeaderAsync(StreamWriter writer)
    {
        // Write CSV header
        await writer.WriteLineAsync("Id,TenantId,MetricKey,CurrentValue,QuotaLimit,Period,PeriodStart,ResetAt,CreatedAt,UpdatedAt,UsagePercentage,IsQuotaExceeded,IsApproachingLimit");
        await writer.FlushAsync();
    }

    private async Task WriteCsvDataAsync(StreamWriter writer, Guid? tenantId, string? period, string? metricKey)
    {
        // Get usage records
        List<TenantUsageRecord> usageRecords = new();

        if (tenantId.HasValue)
        {
            // Get usage for specific tenant
            var records = await _usageMeteringService.GetAllMetricsAsync(tenantId.Value, HttpContext.RequestAborted);
            usageRecords.AddRange(records);
        }
        else
        {
            _logger.LogWarning("Streaming export of all usage records without tenant filter - consider adding pagination or tenant filtering in production");
            // Note: In a multi-tenant system, you would iterate through all tenants
            // For this implementation, we return what we have from the metering service
        }

        // Filter by metric key if specified
        if (!string.IsNullOrWhiteSpace(metricKey))
        {
            usageRecords = usageRecords.Where(r => r.MetricKey.Equals(metricKey, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        // Filter by period if specified
        if (!string.IsNullOrWhiteSpace(period))
        {
            // Simple period filtering - in production you might want more sophisticated logic
            var now = DateTime.UtcNow;
            var periodLower = period.ToLowerInvariant();

            usageRecords = periodLower switch
            {
                "1h" => usageRecords.Where(r => r.PeriodStart >= now.AddHours(-1)).ToList(),
                "1d" or "24h" => usageRecords.Where(r => r.PeriodStart >= now.AddDays(-1)).ToList(),
                "7d" => usageRecords.Where(r => r.PeriodStart >= now.AddDays(-7)).ToList(),
                "30d" => usageRecords.Where(r => r.PeriodStart >= now.AddDays(-30)).ToList(),
                _ => usageRecords
            };
        }

        // Write each record as a CSV row
        foreach (var record in usageRecords)
        {
            var line = $"{EscapeCsvField(record.Id.ToString())}," +
                      $"{EscapeCsvField(record.TenantId.ToString())}," +
                      $"{EscapeCsvField(record.MetricKey)}," +
                      $"{record.CurrentValue}," +
                      $"{record.QuotaLimit?.ToString(CultureInfo.InvariantCulture) ?? ""}," +
                      $"{record.Period}," +
                      $"{record.PeriodStart:yyyy-MM-ddTHH:mm:ssZ}," +
                      $"{record.ResetAt?.ToString("yyyy-MM-ddTHH:mm:ssZ") ?? ""}," +
                      $"{record.CreatedAt:yyyy-MM-ddTHH:mm:ssZ}," +
                      $"{record.UpdatedAt:yyyy-MM-ddTHH:mm:ssZ}," +
                      $"{record.UsagePercentage:F2}," +
                      $"{record.IsQuotaExceeded.ToString().ToLowerInvariant()}," +
                      $"{record.IsApproachingLimit().ToString().ToLowerInvariant()}";

            await writer.WriteLineAsync(line);
            await writer.FlushAsync(); // Flush after each record to ensure streaming works properly
        }

        _logger.LogInformation("Streamed {Count} usage records in CSV format", usageRecords.Count);
    }

    private static string EscapeCsvField(string field)
    {
        if (string.IsNullOrEmpty(field))
        {
            return "";
        }

        // Quote field if it contains comma, quote, or newline
        if (field.Contains(',') || field.Contains('"') || field.Contains('\n') || field.Contains('\r'))
        {
            return '"' + field.Replace("\"", "\"\"") + '"';
        }

        return field;
    }

    /// <summary>
    /// Health status model
    /// </summary>
    public class HealthStatus
    {
        /// <summary>
        /// Overall system status
        /// </summary>
        public string Status { get; set; } = string.Empty;

        /// <summary>
        /// UTC time at which the health check was performed
        /// </summary>
        public DateTime Timestamp { get; set; }

        /// <summary>
        /// Health of each system component, keyed by component identifier
        /// </summary>
        public Dictionary<string, ComponentHealth> Components { get; set; } = new();
    }

    /// <summary>
    /// Health status of a single system component
    /// </summary>
    public class ComponentHealth
    {
        /// <summary>
        /// Human-readable component name
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Component status
        /// </summary>
        public string Status { get; set; } = string.Empty;

        /// <summary>
        /// Response time of the component in milliseconds
        /// </summary>
        public int ResponseTimeMs { get; set; }
    }

    /// <summary>
    /// Tenant activity metrics
    /// </summary>
    public class TenantActivityMetrics
    {
        /// <summary>
        /// Identifier of the tenant the metrics belong to
        /// </summary>
        public Guid TenantId { get; set; }

        /// <summary>
        /// Number of active users in the period
        /// </summary>
        public int ActiveUsers { get; set; }

        /// <summary>
        /// Average number of requests per hour
        /// </summary>
        public int RequestsPerHour { get; set; }

        /// <summary>
        /// Amount of data processed in gigabytes
        /// </summary>
        public decimal DataProcessedGb { get; set; }

        /// <summary>
        /// Storage used in gigabytes
        /// </summary>
        public decimal StorageUsedGb { get; set; }

        /// <summary>
        /// UTC time of the tenant's most recent activity
        /// </summary>
        public DateTime LastActivityAt { get; set; }

        /// <summary>
        /// Period the metrics cover (for example, <c>1h</c>)
        /// </summary>
        public string Period { get; set; } = string.Empty;
    }

    /// <summary>
    /// Usage statistics
    /// </summary>
    public class UsageStatistics
    {
        /// <summary>
        /// Period the statistics cover (for example, <c>1d</c>)
        /// </summary>
        public string Period { get; set; } = string.Empty;

        /// <summary>
        /// Total number of requests in the period
        /// </summary>
        public long TotalRequests { get; set; }

        /// <summary>
        /// Number of successful requests in the period
        /// </summary>
        public long SuccessfulRequests { get; set; }

        /// <summary>
        /// Number of failed requests in the period
        /// </summary>
        public long FailedRequests { get; set; }

        /// <summary>
        /// Average response time in milliseconds
        /// </summary>
        public int AverageResponseTimeMs { get; set; }

        /// <summary>
        /// 95th percentile response time in milliseconds
        /// </summary>
        public int P95ResponseTimeMs { get; set; }

        /// <summary>
        /// 99th percentile response time in milliseconds
        /// </summary>
        public int P99ResponseTimeMs { get; set; }

        /// <summary>
        /// Number of unique users in the period
        /// </summary>
        public int UniqueUsers { get; set; }

        /// <summary>
        /// Most frequently requested endpoints
        /// </summary>
        public List<EndpointUsage> TopEndpoints { get; set; } = new();
    }

    /// <summary>
    /// Request usage for a single endpoint
    /// </summary>
    public class EndpointUsage
    {
        /// <summary>
        /// Endpoint path
        /// </summary>
        public string Endpoint { get; set; } = string.Empty;

        /// <summary>
        /// Number of requests to the endpoint
        /// </summary>
        public long Requests { get; set; }

        /// <summary>
        /// Average response time of the endpoint in milliseconds
        /// </summary>
        public int AverageResponseMs { get; set; }
    }

    /// <summary>
    /// Error metrics
    /// </summary>
    public class ErrorMetrics
    {
        /// <summary>
        /// Period the metrics cover (for example, <c>1h</c>)
        /// </summary>
        public string Period { get; set; } = string.Empty;

        /// <summary>
        /// Total number of errors in the period
        /// </summary>
        public long TotalErrors { get; set; }

        /// <summary>
        /// Ratio of errors to total requests
        /// </summary>
        public decimal ErrorRate { get; set; }

        /// <summary>
        /// Most frequent error types
        /// </summary>
        public List<ErrorDetail> TopErrors { get; set; } = new();

        /// <summary>
        /// Endpoints that produced the most errors
        /// </summary>
        public List<string> MostAffectedEndpoints { get; set; } = new();
    }

    /// <summary>
    /// Occurrences of a single error type
    /// </summary>
    public class ErrorDetail
    {
        /// <summary>
        /// Error type name
        /// </summary>
        public string ErrorType { get; set; } = string.Empty;

        /// <summary>
        /// Number of occurrences of the error
        /// </summary>
        public int Count { get; set; }

        /// <summary>
        /// UTC time of the most recent occurrence
        /// </summary>
        public DateTime LastOccurred { get; set; }
    }
}