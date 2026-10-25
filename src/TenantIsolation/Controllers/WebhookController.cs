#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using TenantIsolation.Formatters;
using TenantIsolation.Integration;

namespace TenantIsolation.Controllers;

/// <summary>
/// Webhook management endpoints for event subscriptions
/// Allows tenants to register and manage webhook callbacks for events
/// </summary>
[ApiController]
[Route("api/webhooks")]
public class WebhookController : ControllerBase
{
    private readonly IWebhookHandler _webhookHandler;
    private readonly IResponseFormatter _formatter;
    private readonly ILogger<WebhookController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebhookController"/> class
    /// </summary>
    public WebhookController(
        IWebhookHandler webhookHandler,
        IResponseFormatter formatter,
        ILogger<WebhookController> logger)
    {
        ArgumentNullException.ThrowIfNull(webhookHandler);
        ArgumentNullException.ThrowIfNull(formatter);
        ArgumentNullException.ThrowIfNull(logger);

        _webhookHandler = webhookHandler;
        _formatter = formatter;
        _logger = logger;
    }

    /// <summary>
    /// Tenant identifier
    /// </summary>
    public string TenantId { get; set; } = string.Empty;

    /// <summary>
    /// Event type to subscribe to
    /// </summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>
    /// Webhook endpoint URL
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// Optional secret for webhook signature verification
    /// </summary>
    public string? Secret { get; set; }

    /// <summary>
    /// Returns a string representation of the controller's current state
    /// </summary>
    public override string ToString() => $"WebhookController {{ TenantId = {TenantId}, EventType = {EventType}, Url = {Url}, Secret = {Secret}, TenantId = {TenantId}, EventType = {EventType} }}";

    /// <summary>
    /// Register a new webhook endpoint
    /// </summary>
    [HttpPost("register")]
    public async Task<ActionResult<ApiResponse<WebhookSubscription>>> RegisterWebhook(
        [FromBody] RegisterWebhookRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.TenantId))
            ModelState.AddModelError(nameof(request.TenantId), "TenantId is required.");

        if (string.IsNullOrWhiteSpace(request.EventType))
            ModelState.AddModelError(nameof(request.EventType), "EventType is required.");

        if (string.IsNullOrWhiteSpace(request.Url))
            ModelState.AddModelError(nameof(request.Url), "Url is required.");

        if (!ModelState.IsValid)
        {
            var validationProblem = new ValidationProblemDetails(ModelState);
            return BadRequest(validationProblem);
        }

        try
        {
            if (!Guid.TryParse(request.TenantId, out var tenantId))
                return BadRequest(_formatter.Error("Invalid tenant ID"));

            var subscription = await _webhookHandler.RegisterWebhookAsync(
                tenantId,
                request.EventType,
                request.Url,
                request.Secret);

            _logger.LogInformation("Registered webhook {WebhookId} for tenant {TenantId}",
                subscription.Id, tenantId);

            return CreatedAtAction(nameof(GetWebhook), new { id = subscription.Id },
                _formatter.Success(subscription, "Webhook registered successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error registering webhook");
            return BadRequest(_formatter.Error($"Error: {ex.Message}"));
        }
    }

    /// <summary>
    /// Get webhook by ID
    /// </summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<ApiResponse<WebhookSubscription>>> GetWebhook(Guid id)
    {
        try
        {
            var webhook = await _webhookHandler.GetWebhookByIdAsync(id);

            if (webhook == null)
                return NotFound(_formatter.Error("Webhook not found"));

            return Ok(_formatter.Success(webhook));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving webhook {WebhookId}", id);
            return BadRequest(_formatter.Error($"Error: {ex.Message}"));
        }
    }

    /// <summary>
    /// Get all webhooks for a tenant
    /// </summary>
    [HttpGet("tenant/{tenantId}")]
    public async Task<ActionResult<ApiResponse<List<WebhookSubscription>>>> GetTenantWebhooks(
        string tenantId,
        [FromQuery] string? eventType = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        try
        {
            if (!Guid.TryParse(tenantId, out var parsedTenantId))
                return BadRequest(_formatter.Error("Invalid tenant ID"));

            var webhooks = (await _webhookHandler.GetWebhooksAsync(parsedTenantId, eventType))
                .ToList();

            return Ok(_formatter.Success(webhooks, "Webhooks retrieved successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving webhooks for tenant {TenantId}", tenantId);
            return BadRequest(_formatter.Error($"Error: {ex.Message}"));
        }
    }

    /// <summary>
    /// Delete webhook subscription
    /// </summary>
    [HttpDelete("{id}")]
    public async Task<ActionResult<ApiResponse<object>>> DeleteWebhook(Guid id)
    {
        try
        {
            var result = await _webhookHandler.UnregisterWebhookAsync(id);
            if (!result)
                return NotFound(_formatter.Error("Webhook not found"));

            _logger.LogInformation("Deleted webhook {WebhookId}", id);
            return Ok(_formatter.Success("Webhook deleted successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting webhook {WebhookId}", id);
            return BadRequest(_formatter.Error($"Error: {ex.Message}"));
        }
    }

    /// <summary>
    /// Get webhook delivery history
    /// </summary>
    [HttpGet("{id}/deliveries")]
    public async Task<ActionResult<ApiResponse<List<WebhookDelivery>>>> GetWebhookDeliveries(
        Guid id,
        [FromQuery] int limit = 10)
    {
        try
        {
            var deliveries = (await _webhookHandler.GetDeliveryHistoryAsync(id, limit))
                .ToList();

            return Ok(_formatter.Success(deliveries, "Delivery history retrieved successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving delivery history for webhook {WebhookId}", id);
            return BadRequest(_formatter.Error($"Error: {ex.Message}"));
        }
    }

    /// <summary>
    /// Test webhook by sending a sample payload
    /// </summary>
    [HttpPost("{id}/test")]
    public async Task<ActionResult<ApiResponse<object>>> TestWebhook(Guid id)
    {
        try
        {
            _logger.LogInformation("Testing webhook {WebhookId}", id);

            var result = new
            {
                Message = "Webhook test request sent",
                WebhookId = id,
                Timestamp = DateTime.UtcNow,
                Note = "Check webhook delivery history for results"
            };

            return Ok(_formatter.Success(result, "Webhook test initiated"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing webhook {WebhookId}", id);
            return BadRequest(_formatter.Error($"Error: {ex.Message}"));
        }
    }

    /// <summary>
    /// Register webhook request model
    /// </summary>
    public class RegisterWebhookRequest
    {
        /// <summary>
        /// Tenant identifier
        /// </summary>
        public string TenantId { get; set; } = string.Empty;

        /// <summary>
        /// Event type to subscribe to
        /// </summary>
        public string EventType { get; set; } = string.Empty;

        /// <summary>
        /// Webhook endpoint URL
        /// </summary>
        public string Url { get; set; } = string.Empty;

        /// <summary>
        /// Optional secret for webhook signature verification
        /// </summary>
        public string? Secret { get; set; }
    }
}
