#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using TenantIsolation.Exceptions;

namespace TenantIsolation.Middleware;

/// <summary>
/// Middleware for centralized error handling and exception conversion to HTTP responses
/// Ensures consistent error formatting across all endpoints
/// Logs exceptions for diagnostics while returning safe error messages to clients
/// </summary>
public class ErrorHandlingMiddleware
{
    private const string JsonContentType = "application/json";

    private const string TenantNotActiveCode = "TENANT_NOT_ACTIVE";
    private const string TenantNotFoundCode = "TENANT_NOT_FOUND";
    private const string TenantIsolationErrorCode = "TENANT_ISOLATION_ERROR";
    private const string UnauthorizedCode = "UNAUTHORIZED";
    private const string InvalidArgumentCode = "INVALID_ARGUMENT";
    private const string InvalidOperationCode = "INVALID_OPERATION";
    private const string RequestTimeoutCode = "REQUEST_TIMEOUT";
    private const string InternalServerErrorCode = "INTERNAL_SERVER_ERROR";

    private const string UnauthorizedMessage = "Authentication required to access this resource";
    private const string RequiredArgumentMessageFormat = "Required argument '{0}' was not provided";
    private const string RequestTimeoutMessage = "The request took too long to complete. Please try again.";
    private const string InternalServerErrorMessage = "An unexpected error occurred. Please contact support.";

    private const string UnhandledExceptionLogMessage = "Unhandled exception in request pipeline: {ExceptionType}";

    private const int StatusForbidden = (int)HttpStatusCode.Forbidden;
    private const int StatusBadRequest = (int)HttpStatusCode.BadRequest;
    private const int StatusUnauthorized = (int)HttpStatusCode.Unauthorized;
    private const int StatusRequestTimeout = (int)HttpStatusCode.RequestTimeout;
    private const int StatusInternalServerError = (int)HttpStatusCode.InternalServerError;

    private readonly RequestDelegate _next;
    private readonly ILogger<ErrorHandlingMiddleware> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ErrorHandlingMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next middleware delegate in the request pipeline.</param>
    /// <param name="logger">The logger used to record unhandled exceptions.</param>
    public ErrorHandlingMiddleware(RequestDelegate next, ILogger<ErrorHandlingMiddleware> logger)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(logger);

        _next = next;
        _logger = logger;
    }

    /// <summary>
    /// Invoke middleware to handle exceptions in request pipeline
    /// </summary>
    /// <param name="context">The HTTP context for the current request.</param>
    /// <returns>A task that represents the asynchronous middleware operation.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, UnhandledExceptionLogMessage, ex.GetType().Name);
            await HandleExceptionAsync(context, ex);
        }
    }

    /// <summary>
    /// Convert exception to appropriate HTTP response
    /// Maps domain exceptions to specific HTTP status codes with descriptive error details
    /// </summary>
    private static Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        context.Response.ContentType = JsonContentType;

        var response = new ErrorResponse();

        switch (exception)
        {
            case TenantNotActiveException activeEx:
                context.Response.StatusCode = StatusForbidden;
                response = new ErrorResponse
                {
                    Code = TenantNotActiveCode,
                    Message = activeEx.Message,
                    StatusCode = StatusForbidden,
                    TraceId = context.TraceIdentifier
                };
                break;

            case TenantNotResolvedException tenantEx:
                context.Response.StatusCode = StatusBadRequest;
                response = new ErrorResponse
                {
                    Code = TenantNotFoundCode,
                    Message = tenantEx.Message,
                    StatusCode = StatusBadRequest,
                    TraceId = context.TraceIdentifier
                };
                break;

            case TenantIsolationException isolationEx:
                context.Response.StatusCode = StatusBadRequest;
                response = new ErrorResponse
                {
                    Code = TenantIsolationErrorCode,
                    Message = isolationEx.Message,
                    StatusCode = StatusBadRequest,
                    TraceId = context.TraceIdentifier
                };
                break;

            case UnauthorizedAccessException:
                context.Response.StatusCode = StatusUnauthorized;
                response = new ErrorResponse
                {
                    Code = UnauthorizedCode,
                    Message = UnauthorizedMessage,
                    StatusCode = StatusUnauthorized,
                    TraceId = context.TraceIdentifier
                };
                break;

            case ArgumentNullException argNullEx:
                context.Response.StatusCode = StatusBadRequest;
                response = new ErrorResponse
                {
                    Code = InvalidArgumentCode,
                    Message = string.Format(RequiredArgumentMessageFormat, argNullEx.ParamName),
                    StatusCode = StatusBadRequest,
                    TraceId = context.TraceIdentifier
                };
                break;

            case ArgumentException argEx:
                context.Response.StatusCode = StatusBadRequest;
                response = new ErrorResponse
                {
                    Code = InvalidArgumentCode,
                    Message = argEx.Message,
                    StatusCode = StatusBadRequest,
                    TraceId = context.TraceIdentifier
                };
                break;

            case InvalidOperationException:
                context.Response.StatusCode = StatusBadRequest;
                response = new ErrorResponse
                {
                    Code = InvalidOperationCode,
                    Message = exception.Message,
                    StatusCode = StatusBadRequest,
                    TraceId = context.TraceIdentifier
                };
                break;

            case TimeoutException:
                context.Response.StatusCode = StatusRequestTimeout;
                response = new ErrorResponse
                {
                    Code = RequestTimeoutCode,
                    Message = RequestTimeoutMessage,
                    StatusCode = StatusRequestTimeout,
                    TraceId = context.TraceIdentifier
                };
                break;

            default:
                context.Response.StatusCode = StatusInternalServerError;
                response = new ErrorResponse
                {
                    Code = InternalServerErrorCode,
                    Message = InternalServerErrorMessage,
                    StatusCode = StatusInternalServerError,
                    TraceId = context.TraceIdentifier,
                    Details = exception.GetType().Name
                };
                break;
        }

        var json = JsonSerializer.Serialize(response);
        return context.Response.WriteAsync(json);
    }

    /// <summary>
    /// Standard error response format for all API errors
    /// </summary>
    private class ErrorResponse
    {
        /// <summary>
        /// Gets or sets the machine-readable error code.
        /// </summary>
        [JsonPropertyName("code")]
        public string Code { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the human-readable error message.
        /// </summary>
        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the HTTP status code associated with the error.
        /// </summary>
        [JsonPropertyName("statusCode")]
        public int StatusCode { get; set; }

        /// <summary>
        /// Gets or sets the trace identifier for the request.
        /// </summary>
        [JsonPropertyName("traceId")]
        public string? TraceId { get; set; }

        /// <summary>
        /// Gets or sets additional details about the error.
        /// </summary>
        [JsonPropertyName("details")]
        public string? Details { get; set; }

        /// <summary>
        /// Gets or sets the UTC timestamp at which the error response was created.
        /// </summary>
        [JsonPropertyName("timestamp")]
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Returns a string representation of the error response.
        /// </summary>
        /// <returns>A string containing the error response values.</returns>
        public override string ToString() => $"ErrorHandlingMiddleware {{ Code = {Code}, Message = {Message}, StatusCode = {StatusCode}, TraceId = {TraceId}, Details = {Details}, Timestamp = {Timestamp} }}";
    }
}
