#nullable enable

using FluentAssertions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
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

    [Fact]
    public async Task ReloadTenantsAsync_WhenRepositoryCompletesOnAnotherThread_AppliesConsecutiveReloadsWithoutErrors()
    {
        // Arrange: the initial load (constructor) returns immediately; reloads complete on a thread-pool thread,
        // so the continuation after the await does not run on the thread that entered the reload.
        var options = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DynamicTenantStoreReloadTests_{Guid.NewGuid()}")
            .Options;
        var repository = new Mock<TenantRepository>(MockBehavior.Loose, new InMemoryTenantDbContextFactory(new TenantDbContext(options)));
        repository.Setup(r => r.GetActiveTenantAsync()).ReturnsAsync(new List<Tenant>());

        var logger = new Mock<ILogger<DynamicTenantStore>>();
        var store = new DynamicTenantStore(
            repository.Object,
            logger.Object,
            Options.Create(new TenantIsolationOptions()));

        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var responses = new Queue<List<Tenant>>();
        responses.Enqueue(new List<Tenant> { NewTenant(tenantA, "Tenant A", DateTime.UtcNow) });
        responses.Enqueue(new List<Tenant>
        {
            NewTenant(tenantA, "Tenant A renamed", DateTime.UtcNow.AddMinutes(1)),
            NewTenant(tenantB, "Tenant B", DateTime.UtcNow)
        });
        repository.Setup(r => r.GetActiveTenantAsync())
            .Returns(() => Task.Run(async () =>
            {
                await Task.Delay(10);
                return responses.Dequeue();
            }));

        var registered = new List<Guid>();
        store.OnTenantRegistered += (_, e) => registered.Add(e.Tenant.Id);
        var reload = typeof(DynamicTenantStore).GetMethod("ReloadTenantsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

        // Act
        await (Task)reload.Invoke(store, null)!;
        await (Task)reload.Invoke(store, null)!;

        // Assert: both reloads applied, no exception escaped, and no error was logged.
        registered.Should().Equal(tenantA, tenantA, tenantB);
        (await store.GetTenantByIdAsync(tenantA))!.Name.Should().Be("Tenant A renamed");
        (await store.GetTenantByIdAsync(tenantB)).Should().NotBeNull();
        logger.Verify(
            l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
    }

    private static Tenant NewTenant(Guid id, string name, DateTime updatedAt) => new()
    {
        Id = id,
        Slug = name.ToLowerInvariant().Replace(' ', '-'),
        Name = name,
        AdminEmail = "admin@test.com",
        Status = TenantStatus.Active,
        IsolationStrategy = TenantIsolationStrategy.DatabasePerTenant,
        UpdatedAt = updatedAt
    };
}
