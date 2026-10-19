#nullable enable

using Microsoft.AspNetCore.Mvc;
using TenantIsolation.Services;

namespace TenantIsolation.Controllers;

/// <summary>
/// Test endpoints for tenant context integration tests.
/// </summary>
[ApiController]
[Route("api/tenant")]
public class TestTenantController : ControllerBase
{
    private readonly ITenantResolutionService _resolutionService;
    private readonly ILogger<TestTenantController> _logger;

    public TestTenantController(
        ITenantResolutionService resolutionService,
        ILogger<TestTenantController> logger)
    {
        _resolutionService = resolutionService;
        _logger = logger;
    }

    /// <summary>
    /// Get the current tenant from context.
    /// </summary>
    [HttpGet("current")]
    public IActionResult GetCurrentTenant()
    {
        try
        {
            var tenant = _resolutionService.GetCurrentTenant();
            if (tenant == null)
                return NotFound(new { error = "No tenant in context" });

            return Ok(tenant);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting current tenant");
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Get the current tenant after a short delay to test async flow.
    /// </summary>
    [HttpGet("current-after-delay")]
    public async Task<IActionResult> GetCurrentTenantAfterDelay()
    {
        try
        {
            // Simulate some async work
            await Task.Delay(10);
            var tenant = _resolutionService.GetCurrentTenant();
            if (tenant == null)
                return NotFound(new { error = "No tenant in context" });

            return Ok(tenant);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting current tenant after delay");
            return BadRequest(new { error = ex.Message });
        }
    }
}