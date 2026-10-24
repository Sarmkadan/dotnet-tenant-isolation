#nullable enable

using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using TenantIsolation.Constants;
using TenantIsolation.Controllers;
using TenantIsolation.Data;
using TenantIsolation.Models;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="TenantApiControllerExtensions"/>.
/// The controller wraps a real <see cref="TenantService"/> whose store and repository are mocked.
/// </summary>
public class TenantApiControllerExtensionsTests
{
    private readonly Mock<IDynamicTenantStore> _mockStore = new(MockBehavior.Loose);
    private readonly Mock<TenantRepository> _mockRepository;
    private readonly TenantApiController _sut;

    public TenantApiControllerExtensionsTests()
    {
        var options = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"TenantApiControllerExtensionsTests_{Guid.NewGuid()}")
            .Options;
        var contextFactory = new InMemoryTenantDbContextFactory(new TenantDbContext(options));

        _mockRepository = new Mock<TenantRepository>(MockBehavior.Loose, contextFactory);
        var tenantService = new TenantService(
            _mockRepository.Object,
            _mockStore.Object,
            Mock.Of<ILogger<TenantService>>());

        _sut = new TenantApiController(
            tenantService,
            Mock.Of<ITenantResolutionService>(),
            Mock.Of<ITenantUsageMeteringService>(),
            Mock.Of<ILogger<TenantApiController>>());
    }

    [Fact]
    public async Task GetTenantsByIds_ReturnsOnlyTenantsThatExist()
    {
        var known = CreateTenant("acme");
        var missingId = Guid.NewGuid();
        _mockStore.Setup(s => s.GetTenantByIdAsync(known.Id)).ReturnsAsync(known);
        _mockStore.Setup(s => s.GetTenantByIdAsync(missingId)).ReturnsAsync((Tenant?)null);

        var result = await _sut.GetTenantsByIds(new[] { known.Id, missingId });

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().BeOfType<List<Tenant>>().Which.Should().ContainSingle().Which.Id.Should().Be(known.Id);
    }

    [Fact]
    public async Task GetTenantsByIds_EmptyOrNullInput_ReturnsBadRequestOrThrows()
    {
        var empty = await _sut.GetTenantsByIds(Array.Empty<Guid>());
        empty.Should().BeOfType<BadRequestObjectResult>();

        Func<Task> act = () => _sut.GetTenantsByIds(null!);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetTenantsByStatus_ReturnsActiveTenants(bool includeInactive)
    {
        var tenants = new List<Tenant> { CreateTenant("acme"), CreateTenant("globex") };
        _mockStore.Setup(s => s.GetAllActiveTenantsAsync()).ReturnsAsync(tenants);

        var result = await _sut.GetTenantsByStatus(includeInactive);

        result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeEquivalentTo(tenants);
    }

    [Fact]
    public async Task BulkActivateTenants_ReportsPerTenantOutcome()
    {
        var suspended = CreateTenant("acme", TenantStatus.Suspended);
        var unknownId = Guid.NewGuid();
        _mockStore.Setup(s => s.GetTenantByIdAsync(suspended.Id)).ReturnsAsync(suspended);
        _mockStore.Setup(s => s.GetTenantByIdAsync(unknownId)).ReturnsAsync((Tenant?)null);
        _mockRepository.Setup(r => r.ActivateTenantAsync(suspended.Id)).ReturnsAsync(true);

        var result = await _sut.BulkActivateTenants(new[] { suspended.Id, unknownId });

        var summary = result.Should().BeOfType<OkObjectResult>().Subject.Value!;
        ReadProperty(summary, "Total").Should().Be(2);
        ReadProperty(summary, "SuccessCount").Should().Be(1);
        ReadProperty(summary, "FailedCount").Should().Be(1);

        var entries = (List<object>)ReadProperty(summary, "Results")!;
        ReadProperty(entries[0], "Success").Should().Be(true);
        ReadProperty(entries[1], "Error").Should().Be("Activation failed");
    }

    [Fact]
    public async Task BulkSuspendTenants_PassesReasonAndCountsFailures()
    {
        var active = CreateTenant("acme");
        var unknownId = Guid.NewGuid();
        _mockStore.Setup(s => s.GetTenantByIdAsync(active.Id)).ReturnsAsync(active);
        _mockStore.Setup(s => s.GetTenantByIdAsync(unknownId)).ReturnsAsync((Tenant?)null);
        _mockRepository.Setup(r => r.SuspendTenantAsync(active.Id, "maintenance")).ReturnsAsync(true);

        var request = new BulkTenantOperationRequest
        {
            TenantIds = new List<Guid> { active.Id, unknownId },
            Reason = "maintenance"
        };

        var result = await _sut.BulkSuspendTenants(request);

        var summary = result.Should().BeOfType<OkObjectResult>().Subject.Value!;
        ReadProperty(summary, "Total").Should().Be(2);
        ReadProperty(summary, "SuccessCount").Should().Be(1);
        ReadProperty(summary, "FailedCount").Should().Be(1);
        ReadProperty(summary, "Reason").Should().Be("maintenance");
        _mockRepository.Verify(r => r.SuspendTenantAsync(active.Id, "maintenance"), Times.Once);
    }

    [Fact]
    public async Task BulkSuspendTenants_EmptyOrNullRequest()
    {
        var request = new BulkTenantOperationRequest();
        request.TenantIds.Should().BeEmpty();
        request.Reason.Should().BeNull();

        var result = await _sut.BulkSuspendTenants(request);
        result.Should().BeOfType<BadRequestObjectResult>();

        Func<Task> act = () => _sut.BulkSuspendTenants(null!);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task GetTenantByName_ReturnsExactMatchOrNotFound()
    {
        var acme = CreateTenant("Acme");
        _mockStore.Setup(s => s.GetAllActiveTenantsAsync()).ReturnsAsync(new List<Tenant> { acme });

        var match = await _sut.GetTenantByName("acme");
        match.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeSameAs(acme);

        // "ac" matches "Acme" as a substring in search, but not as an exact name.
        var partial = await _sut.GetTenantByName("ac");
        partial.Should().BeOfType<NotFoundObjectResult>();

        var blank = await _sut.GetTenantByName("   ");
        blank.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task GetDashboardStatistics_DerivesInactiveAndStatusCounts()
    {
        _mockRepository.Setup(r => r.GetStatusCountsAsync()).ReturnsAsync(new Dictionary<TenantStatus, int>
        {
            [TenantStatus.Active] = 3,
            [TenantStatus.Suspended] = 1,
            [TenantStatus.Archived] = 2
        });

        var result = await _sut.GetDashboardStatistics();

        var stats = result.Should().BeOfType<OkObjectResult>().Subject.Value!;
        ReadProperty(stats, "TotalTenants").Should().Be(6);
        ReadProperty(stats, "ActiveTenants").Should().Be(3);
        ReadProperty(stats, "InactiveTenants").Should().Be(3);

        var status = ReadProperty(stats, "Status")!;
        ReadProperty(status, "Suspended").Should().Be(1);
        ReadProperty(status, "Deleted").Should().Be(2);
    }

    private static Tenant CreateTenant(string name, TenantStatus status = TenantStatus.Active) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Slug = name.ToLowerInvariant(),
        AdminEmail = $"admin@{name.ToLowerInvariant()}.test",
        Status = status
    };

    private static object? ReadProperty(object value, string name) =>
        value.GetType().GetProperty(name)!.GetValue(value);
}
