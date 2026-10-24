#nullable enable

using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Configuration;
using TenantIsolation.Constants;
using TenantIsolation.Data;
using TenantIsolation.Models;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="DynamicTenantStore"/> class.
/// Tests cache invalidation of individual tenants.
/// </summary>
public class DynamicTenantStoreTests
{
    private static readonly Guid TestId = Guid.NewGuid();

    private readonly Mock<TenantRepository> _mockTenantRepository;
    private readonly DynamicTenantStore _sut;

    public DynamicTenantStoreTests()
    {
        // The repository constructor eagerly resolves a DbContext from the factory,
        // so the factory must return a real (in-memory) context rather than a loose mock's null.
        var options = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DynamicTenantStoreTests_{Guid.NewGuid()}")
            .Options;
        var contextFactory = new InMemoryTenantDbContextFactory(new TenantDbContext(options));

        _mockTenantRepository = new Mock<TenantRepository>(MockBehavior.Loose, contextFactory);
        _mockTenantRepository
            .Setup(r => r.GetActiveTenantAsync())
            .ReturnsAsync(new List<Tenant>());

        _sut = new DynamicTenantStore(
            _mockTenantRepository.Object,
            NullLogger<DynamicTenantStore>.Instance,
            Options.Create(new TenantIsolationOptions()));
    }

    private static Tenant CreateTenant(TenantStatus status) => new()
    {
        Id = TestId,
        Slug = "test-tenant",
        Name = "Test Tenant",
        AdminEmail = "admin@test.com",
        Status = status,
        IsolationStrategy = TenantIsolationStrategy.DatabasePerTenant
    };

    [Fact]
    public async Task InvalidateTenantAsync_WhenTenantIsActiveInDatabase_AddsTenantToCache()
    {
        // Arrange
        var tenant = CreateTenant(TenantStatus.Active);
        _mockTenantRepository.Setup(r => r.GetByIdAsync(TestId)).ReturnsAsync(tenant);
        var registered = 0;
        _sut.OnTenantRegistered += (_, _) => registered++;

        // Act
        await _sut.InvalidateTenantAsync(TestId);

        // Assert
        (await _sut.GetTenantByIdAsync(TestId)).Should().BeSameAs(tenant);
        registered.Should().Be(1);
    }

    [Fact]
    public async Task InvalidateTenantAsync_WhenTenantIsSuspendedInDatabase_RemovesTenantFromCache()
    {
        // Arrange
        _mockTenantRepository.Setup(r => r.GetByIdAsync(TestId)).ReturnsAsync(CreateTenant(TenantStatus.Active));
        await _sut.InvalidateTenantAsync(TestId);

        _mockTenantRepository.Setup(r => r.GetByIdAsync(TestId)).ReturnsAsync(CreateTenant(TenantStatus.Suspended));
        var removed = 0;
        _sut.OnTenantRemoved += (_, _) => removed++;

        // Act
        await _sut.InvalidateTenantAsync(TestId);

        // Assert
        (await _sut.GetTenantByIdAsync(TestId)).Should().BeNull();
        removed.Should().Be(1);
    }

    [Fact]
    public async Task InvalidateTenantAsync_WhenTenantIsNotInCacheAndNotActive_DoesNotRaiseRemovedEvent()
    {
        // Arrange
        _mockTenantRepository.Setup(r => r.GetByIdAsync(TestId)).ReturnsAsync(CreateTenant(TenantStatus.Suspended));
        var removed = 0;
        _sut.OnTenantRemoved += (_, _) => removed++;

        // Act
        await _sut.InvalidateTenantAsync(TestId);

        // Assert
        removed.Should().Be(0);
    }
}
