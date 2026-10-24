#nullable enable

using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Configuration;
using TenantIsolation.Data;
using TenantIsolation.Models;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="TenantDbContextFactory"/> class.
/// Tests context creation for an explicit tenant and for the tenant resolved from the current request.
/// </summary>
public class TenantDbContextFactoryTests
{
    private readonly Mock<ITenantResolutionService> _mockResolutionService;
    private readonly DbContextOptions<TenantDbContext> _masterOptions;
    private readonly TenantDbContextFactory _sut;

    public TenantDbContextFactoryTests()
    {
        _mockResolutionService = new Mock<ITenantResolutionService>();
        _masterOptions = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"TenantDbContextFactoryTests_{Guid.NewGuid()}")
            .Options;

        _sut = new TenantDbContextFactory(
            new HttpContextAccessor(),
            NullLogger<TenantDbContextFactory>.Instance,
            _mockResolutionService.Object,
            Options.Create(new TenantIsolationOptions()),
            _masterOptions);
    }

    [Fact]
    public void Constructor_NullDependency_ThrowsArgumentNullException()
    {
        // Arrange & Act
        var act = () => new TenantDbContextFactory(
            null!,
            NullLogger<TenantDbContextFactory>.Instance,
            _mockResolutionService.Object,
            Options.Create(new TenantIsolationOptions()),
            _masterOptions);

        // Assert
        act.Should().Throw<ArgumentNullException>().WithParameterName("httpContextAccessor");
    }

    [Fact]
    public void Constructor_NullMasterOptions_ThrowsArgumentNullException()
    {
        // Arrange & Act
        var act = () => new TenantDbContextFactory(
            new HttpContextAccessor(),
            NullLogger<TenantDbContextFactory>.Instance,
            _mockResolutionService.Object,
            Options.Create(new TenantIsolationOptions()),
            null!);

        // Assert
        act.Should().Throw<ArgumentNullException>().WithParameterName("masterDbContextOptions");
    }

    [Fact]
    public void Create_WithTenantId_ReturnsContextScopedToTenantAndKeepsMasterProvider()
    {
        // Arrange
        var tenantId = Guid.NewGuid();

        // Act
        using var context = _sut.Create(tenantId);

        // Assert
        context.TenantId.Should().Be(tenantId);
        context.Database.IsInMemory().Should().BeTrue();
    }

    [Fact]
    public void Create_WithEmptyGuid_ReturnsContextWithEmptyTenantId()
    {
        // Act
        using var context = _sut.Create(Guid.Empty);

        // Assert
        context.TenantId.Should().Be(Guid.Empty);
    }

    [Fact]
    public void Create_CalledTwice_ReturnsDistinctContextInstances()
    {
        // Arrange
        var tenantId = Guid.NewGuid();

        // Act
        using var first = _sut.Create(tenantId);
        using var second = _sut.Create(tenantId);

        // Assert
        first.Should().NotBeSameAs(second);
    }

    [Fact]
    public void Create_WhenTenantResolved_ReturnsContextForResolvedTenant()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        _mockResolutionService.Setup(s => s.GetCurrentTenant())
            .Returns(new Tenant { Id = tenantId, Slug = "acme", Name = "Acme" });

        // Act
        using var context = _sut.Create();

        // Assert
        context.TenantId.Should().Be(tenantId);
        _mockResolutionService.Verify(s => s.GetCurrentTenant(), Times.Once);
    }

    [Fact]
    public void Create_WhenNoTenantResolved_ReturnsContextWithoutTenantId()
    {
        // Arrange
        _mockResolutionService.Setup(s => s.GetCurrentTenant()).Returns((Tenant?)null);

        // Act
        using var context = _sut.Create();

        // Assert
        context.TenantId.Should().BeNull();
        context.Database.IsInMemory().Should().BeTrue();
    }
}
