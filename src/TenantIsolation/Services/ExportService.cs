#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace TenantIsolation.Services;

/// <summary>
/// Export format types
/// </summary>
public enum ExportFormat
{
    /// <summary>
    /// JSON format (indented)
    /// </summary>
    Json,

    /// <summary>
    /// Comma-separated values
    /// </summary>
    Csv,

    /// <summary>
    /// XML format
    /// </summary>
    Xml
}

/// <summary>
/// Export request
/// </summary>
public class ExportRequest
{
    /// <summary>
    /// Tenant that owns the exported data
    /// </summary>
    public Guid TenantId { get; set; }

    /// <summary>
    /// Resource type being exported; also used as the XML root element name and file name prefix
    /// </summary>
    public string ResourceType { get; set; } = string.Empty;

    /// <summary>
    /// Output format
    /// </summary>
    public ExportFormat Format { get; set; } = ExportFormat.Json;

    /// <summary>
    /// Optional filters for the export
    /// </summary>
    public Dictionary<string, object>? Filters { get; set; }

    /// <summary>
    /// Optional list of property names to include; when null, all properties are exported
    /// </summary>
    public List<string>? IncludeFields { get; set; }

    /// <summary>
    /// Optional maximum number of records allowed in the export
    /// </summary>
    public int? MaxRecords { get; set; }

    /// <summary>
    /// Whether to gzip-compress the exported content
    /// </summary>
    public bool Compress { get; set; }
}

/// <summary>
/// Export result
/// </summary>
public class ExportResult
{
    /// <summary>
    /// Unique identifier of the export (32-character hexadecimal GUID)
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Tenant that owns the exported data
    /// </summary>
    public Guid TenantId { get; set; }

    /// <summary>
    /// Resource type that was exported
    /// </summary>
    public string ResourceType { get; set; } = string.Empty;

    /// <summary>
    /// Format of the exported data (before compression)
    /// </summary>
    public ExportFormat Format { get; set; }

    /// <summary>
    /// Exported content bytes (gzip-compressed when the request asked for compression)
    /// </summary>
    public byte[] Content { get; set; } = Array.Empty<byte>();

    /// <summary>
    /// MIME content type of <see cref="Content"/>
    /// </summary>
    public string ContentType { get; set; } = "application/octet-stream";

    /// <summary>
    /// Suggested file name for the exported content
    /// </summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// UTC timestamp when the export was created
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Size of <see cref="Content"/> in bytes
    /// </summary>
    public long SizeBytes { get; set; }
}

/// <summary>
/// Export service interface
/// </summary>
public interface IExportService
{
    /// <summary>
    /// Export data to specified format
    /// </summary>
    Task<ExportResult> ExportAsync(ExportRequest request, List<object> data);

    /// <summary>
    /// Get supported formats for resource type
    /// </summary>
    IEnumerable<ExportFormat> GetSupportedFormats(string resourceType);
}

/// <summary>
/// Export service implementation
/// Handles conversion of data to various export formats
/// </summary>
public class ExportService : IExportService
{
    private static readonly Dictionary<ExportFormat, (string ContentType, string Extension)> FormatMetadata = new()
    {
        [ExportFormat.Json] = ("application/json", "json"),
        [ExportFormat.Csv] = ("text/csv", "csv"),
        [ExportFormat.Xml] = ("application/xml", "xml")
    };

    private readonly ILogger<ExportService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportService"/> class
    /// </summary>
    /// <param name="logger">Logger used to record export activity</param>
    public ExportService(ILogger<ExportService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Export data to the format specified in the request
    /// </summary>
    /// <param name="request">Export request describing format, fields and options</param>
    /// <param name="data">Records to export</param>
    /// <returns>The export result containing the content and metadata</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="request"/> is null</exception>
    /// <exception cref="ArgumentException">Thrown when the resource type is empty or whitespace</exception>
    /// <exception cref="InvalidOperationException">Thrown when the record count exceeds <see cref="ExportRequest.MaxRecords"/></exception>
    public Task<ExportResult> ExportAsync(ExportRequest request, List<object> data)
    {
        if (request == null)
            throw new ArgumentNullException(nameof(request));

        if (string.IsNullOrWhiteSpace(request.ResourceType))
            throw new ArgumentException("Resource type must be provided.", nameof(request));

        if (request.MaxRecords.HasValue && data.Count > request.MaxRecords.Value)
        {
            throw new InvalidOperationException(
                $"Export contains {data.Count} records, which exceeds the maximum of {request.MaxRecords.Value} records.");
        }

        var stopwatch = Stopwatch.StartNew();

        _logger.LogDebug("Exporting {Count} {ResourceType} records in {Format} format for tenant {TenantId}",
            data.Count, request.ResourceType, request.Format, request.TenantId);

        if (data.Count == 0)
        {
            _logger.LogWarning("Export data is empty for tenant {TenantId} and resource type {ResourceType}",
                request.TenantId, request.ResourceType);
        }

        byte[] content;
        try
        {
            content = request.Format switch
            {
                ExportFormat.Json => ExportToJson(data, request.IncludeFields),
                ExportFormat.Csv => ExportToCsv(data, request.IncludeFields),
                ExportFormat.Xml => ExportToXml(data, request.ResourceType, request.IncludeFields),
                _ => throw new NotSupportedException($"Format {request.Format} is not supported")
            };

            if (request.Compress)
                content = CompressContent(content);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Export conversion failed for tenant {TenantId}, resource type {ResourceType}, and format {Format}",
                request.TenantId, request.ResourceType, request.Format);
            throw;
        }

        var result = new ExportResult
        {
            TenantId = request.TenantId,
            ResourceType = request.ResourceType,
            Format = request.Format,
            Content = content,
            ContentType = request.Compress ? "application/gzip" : GetContentType(request.Format),
            FileName = GenerateFileName(request.ResourceType, request.Format) + (request.Compress ? ".gz" : string.Empty),
            SizeBytes = content.Length
        };

        stopwatch.Stop();
        _logger.LogInformation(
            "Export {ExportId} completed for tenant {TenantId} in {Format} format with {SizeBytes} bytes in {ElapsedMilliseconds} ms",
            result.Id, result.TenantId, result.Format, result.SizeBytes, stopwatch.ElapsedMilliseconds);
        return Task.FromResult(result);
    }

    /// <summary>
    /// Get supported formats for resource type
    /// </summary>
    /// <param name="resourceType">Resource type to check (currently ignored; all resource types support the same formats)</param>
    /// <returns>The export formats available for the resource type</returns>
    public IEnumerable<ExportFormat> GetSupportedFormats(string resourceType)
    {
        return new[] { ExportFormat.Json, ExportFormat.Csv, ExportFormat.Xml };
    }

    /// <summary>
    /// Export data to JSON format
    /// </summary>
    private static byte[] ExportToJson(List<object> data, List<string>? includeFields)
    {
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        return Encoding.UTF8.GetBytes(json);
    }

    /// <summary>
    /// Export data to CSV format
    /// </summary>
    private static byte[] ExportToCsv(List<object> data, List<string>? includeFields)
    {
        if (data.Count == 0)
            return Array.Empty<byte>();

        var csv = new StringBuilder();
        var firstItem = data[0];

        // Get properties
        var properties = firstItem.GetType().GetProperties();
        var fieldsToExport = includeFields != null
            ? properties.Where(p => includeFields.Contains(p.Name)).ToList()
            : properties.ToList();

        // Write header
        var header = string.Join(",", fieldsToExport.Select(p => EscapeCsvField(p.Name)));
        csv.AppendLine(header);

        // Write rows
        foreach (var item in data)
        {
            var values = fieldsToExport.Select(p => EscapeCsvField(p.GetValue(item)?.ToString() ?? ""));
            csv.AppendLine(string.Join(",", values));
        }

        return Encoding.UTF8.GetBytes(csv.ToString());
    }

    /// <summary>
    /// Export data to XML format
    /// </summary>
    private static byte[] ExportToXml(List<object> data, string rootElementName, List<string>? includeFields)
    {
        var root = new XElement(rootElementName);

        foreach (var item in data)
        {
            var itemElement = new XElement("item");
            var properties = item.GetType().GetProperties();

            var fieldsToExport = includeFields != null
                ? properties.Where(p => includeFields.Contains(p.Name))
                : properties;

            foreach (var prop in fieldsToExport)
            {
                var value = prop.GetValue(item);
                itemElement.Add(new XElement(prop.Name, value?.ToString() ?? ""));
            }

            root.Add(itemElement);
        }

        var doc = new XDocument(root);
        var ms = new MemoryStream();
        doc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Escape CSV field (quote if contains comma or quote)
    /// </summary>
    private static string EscapeCsvField(string field)
    {
        if (string.IsNullOrEmpty(field))
            return string.Empty;

        if (field.Contains(",") || field.Contains("\"") || field.Contains("\n"))
        {
            return "\"" + field.Replace("\"", "\"\"") + "\"";
        }

        return field;
    }

    private static byte[] CompressContent(byte[] content)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(content, 0, content.Length);
        }

        return output.ToArray();
    }

    /// <summary>
    /// Get content type for format
    /// </summary>
    private static string GetContentType(ExportFormat format)
    {
        return FormatMetadata.TryGetValue(format, out var metadata)
            ? metadata.ContentType
            : "application/octet-stream";
    }

    /// <summary>
    /// Generate filename for export
    /// </summary>
    private static string GenerateFileName(string resourceType, ExportFormat format)
    {
        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        var extension = FormatMetadata.TryGetValue(format, out var metadata)
            ? metadata.Extension
            : "txt";

        return $"{resourceType}_{timestamp}.{extension}";
    }
}

/// <summary>
/// Extension method to register export service
/// </summary>
public static class ExportServiceExtensions
{
    /// <summary>
    /// Registers <see cref="IExportService"/> as a scoped service backed by <see cref="ExportService"/>
    /// </summary>
    /// <param name="services">Service collection to register into</param>
    /// <returns>The same service collection, for chaining</returns>
    public static IServiceCollection AddExportService(this IServiceCollection services)
    {
        services.AddScoped<IExportService, ExportService>();
        return services;
    }
}
