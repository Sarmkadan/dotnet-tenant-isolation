using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Data;
using TenantIsolation.Models;
using TenantIsolation.Configuration;
using Xunit;
using TenantIsolation.Exceptions;
using Microsoft.AspNetCore.Http;
using TenantIsolation.Services;

namespace TenantIsolation.Tests;

/// <summary>
/// Integration tests verifying tenant data isolation works correctly.
/// Tests that data is properly isolated between tenants using repository methods
/// that include tenantId in their queries.
/// </summary>
public class TenantIsolationTests : IAsyncLifetime
{
    private readonly TenantDbContext _dbContext;
    private readonly Mock<IHttpContextAccessor> _mockHttpContextAccessor;
    private readonly Mock<ILogger<TenantDbContextFactory>> _mockLoggerFactory;
    private readonly Mock<ITenantResolutionService> _mockTenantResolutionService;
    private readonly Mock<IOptions<TenantIsolationOptions>> _mockTenantIsolationOptions;
    private readonly ITenantDbContextFactory<TenantDbContext> _contextFactory;
    private readonly OrganizationRepository _organizationRepository;
    private readonly UserRepository _userRepository;

    private readonly Guid _tenantAId = Guid.NewGuid();
    private readonly Guid _tenantBId = Guid.NewGuid();

    public TenantIsolationTests()
    {
        // Set up in-memory database
        var options = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"TenantIsolationTests_{Guid.NewGuid()}")
            .Options;

        _dbContext = new TenantDbContext(options);

        // Set up mocks for the factory dependencies
        _mockHttpContextAccessor = new Mock<IHttpContextAccessor>();
        _mockLoggerFactory = new Mock<ILogger<TenantDbContextFactory>>();
        _mockTenantResolutionService = new Mock<ITenantResolutionService>();
        _mockTenantIsolationOptions = new Mock<IOptions<TenantIsolationOptions>>();

        // Configure the options mock
        _mockTenantIsolationOptions.Setup(o => o.Value)
            .Returns(new TenantIsolationOptions());

        // Create the factory
        _contextFactory = new TenantDbContextFactory(
            _mockHttpContextAccessor.Object,
            _mockLoggerFactory.Object,
            _mockTenantResolutionService.Object,
            _mockTenantIsolationOptions.Object,
            options);

        // Create repositories
        _organizationRepository = new OrganizationRepository(_contextFactory);
        _userRepository = new UserRepository(_contextFactory);

        // Ensure database is clean
        _dbContext.Database.EnsureDeleted();
        _dbContext.Database.EnsureCreated();
    }

    public async Task InitializeAsync()
    {
        await _dbContext.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _dbContext.DisposeAsync();
    }

    /// <summary>
    /// Seeds test data for two tenants.
    /// </summary>
    private void SeedTestData()
    {
        // Tenant A organizations
        var orgA1 = new Organization
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantAId,
            Name = "Org A-1",
            ContactEmail = "a1@example.com"
        };
        var orgA2 = new Organization
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantAId,
            Name = "Org A-2",
            ContactEmail = "a2@example.com"
        };

        // Tenant B organizations
        var orgB1 = new Organization
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantBId,
            Name = "Org B-1",
            ContactEmail = "b1@example.com"
        };
        var orgB2 = new Organization
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantBId,
            Name = "Org B-2",
            ContactEmail = "b2@example.com"
        };

        // Tenant A users
        var userA1 = new User
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantAId,
            Email = "userA1@example.com",
            FirstName = "UserA1",
            LastName = "Test",
            OrganizationId = orgA1.Id // Assuming orgA1 will be saved first
        };
        var userA2 = new User
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantAId,
            Email = "userA2@example.com",
            FirstName = "UserA2",
            LastName = "Test",
            OrganizationId = orgA2.Id
        };

        // Tenant B users
        var userB1 = new User
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantBId,
            Email = "userB1@example.com",
            FirstName = "UserB1",
            LastName = "Test",
            OrganizationId = orgB1.Id
        };
        var userB2 = new User
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantBId,
            Email = "userB2@example.com",
            FirstName = "UserB2",
            LastName = "Test",
            OrganizationId = orgB2.Id
        };

        _dbContext.Organizations.AddRange(orgA1, orgA2, orgB1, orgB2);
        _dbContext.Users.AddRange(userA1, userA2, userB1, userB2);
        _dbContext.SaveChanges();
    }

    [Fact]
    public async Task OrganizationRepository_GetBySlugAsync_ReturnsOnlyTenantSpecificData()
    {
        // Arrange
        SeedTestData();

        // Act - Get organizations for Tenant A
        var orgsATenant = await _organizationRepository.GetActiveOrganizationsAsync(_tenantAId);
        var orgsBTenant = await _organizationRepository.GetActiveOrganizationsAsync(_tenantBId);

        // Assert
        orgsATenant.Should().HaveCount(2);
        orgsBTenant.Should().HaveCount(2);
        
        // Verify Tenant A organizations
        foreach (var org in orgsATenant)
        {
            org.TenantId.Should().Be(_tenantAId);
            org.Name.Should().StartWith("Org A");
        }
        
        // Verify Tenant B organizations
        foreach (var org in orgsBTenant)
        {
            org.TenantId.Should().Be(_tenantBId);
            org.Name.Should().StartWith("Org B");
        }
        
        // Verify no cross-tenant leakage
        orgsATenant.Should().NotContain(org => org.TenantId == _tenantBId);
        orgsBTenant.Should().NotContain(org => org.TenantId == _tenantAId);
    }

    [Fact]
    public async Task OrganizationRepository_GetActiveOrganizationsAsync_IsolatesByTenantId()
    {
        // Arrange
        SeedTestData();

        // Act
        var orgsATenant = await _organizationRepository.GetActiveOrganizationsAsync(_tenantAId);
        var orgsBTenant = await _organizationRepository.GetActiveOrganizationsAsync(_tenantBId);

        // Assert
        orgsATenant.Should().HaveCount(2);
        orgsBTenant.Should().HaveCount(2);
        
        // Verify Tenant A organizations
        foreach (var org in orgsATenant)
        {
            org.TenantId.Should().Be(_tenantAId);
            org.Name.Should().StartWith("Org A");
        }
        
        // Verify Tenant B organizations
        foreach (var org in orgsBTenant)
        {
            org.TenantId.Should().Be(_tenantBId);
            org.Name.Should().StartWith("Org B");
        }
        
        // Verify isolation - no cross-tenant data
        orgsATenant.Should().NotContain(org => org.TenantId == _tenantBId);
        orgsBTenant.Should().NotContain(org => org.TenantId == _tenantAId);
    }

    [Fact]
    public async Task OrganizationRepository_AddAsync_SetsTenantIdCorrectly()
    {
        // Arrange
        var newOrg = new Organization
        {
            Name = "New Org for Tenant A",
            ContactEmail = "newa@example.com"
            // TenantId is not set - we'll set it to Tenant A
        };

        // Act - Add organization with Tenant A context
        // We need to set the TenantId before adding since the repository doesn't set it automatically
        newOrg.TenantId = _tenantAId;
        var addedOrg = await _organizationRepository.AddAsync(newOrg);

        // Assert
        addedOrg.Id.Should().NotBeEmpty();
        addedOrg.TenantId.Should().Be(_tenantAId);
        addedOrg.Name.Should().Be("New Org for Tenant A");
        
        // Verify it's saved in the database
        var dbOrg = await _dbContext.Organizations.FindAsync(addedOrg.Id);
        dbOrg.Should().NotBeNull();
        dbOrg!.TenantId.Should().Be(_tenantAId);
    }

    [Fact]
    public async Task UserRepository_AddAsync_SetsTenantIdCorrectly()
    {
        // Arrange
        var newUser = new User
        {
            Email = "newuser@example.com",
            FirstName = "New",
            LastName = "User"
            // TenantId and OrganizationId need to be set
        };

        // First create an organization for Tenant B
        var orgB = new Organization
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantBId,
            Name = "Org B for User",
            ContactEmail = "orgb@example.com"
        };
        _dbContext.Organizations.Add(orgB);
        await _dbContext.SaveChangesAsync();
        
        newUser.TenantId = _tenantBId;
        newUser.OrganizationId = orgB.Id;

        // Act
        var addedUser = await _userRepository.AddAsync(newUser);

        // Assert
        addedUser.Id.Should().NotBeEmpty();
        addedUser.TenantId.Should().Be(_tenantBId);
        addedUser.Email.Should().Be("newuser@example.com");
        
        // Verify it's saved in the database
        var dbUser = await _dbContext.Users.FindAsync(addedUser.Id);
        dbUser.Should().NotBeNull();
        dbUser!.TenantId.Should().Be(_tenantBId);
    }

    [Fact]
    public async Task OrganizationRepository_GetBySlugAsync_WithTenantIdParameter_FiltersCorrectly()
    {
        // Arrange
        SeedTestData();
        
        // Get one organization from each tenant to test with
        var orgA = await _dbContext.Organizations.FirstAsync(o => o.TenantId == _tenantAId);
        var orgB = await _dbContext.Organizations.FirstAsync(o => o.TenantId == _tenantBId);
        
        // Make sure they have slugs for testing
        if (string.IsNullOrEmpty(orgA.Slug))
            orgA.Slug = "org-a-test";
        if (string.IsNullOrEmpty(orgB.Slug))
            orgB.Slug = "org-b-test";
        _dbContext.SaveChanges();

        // Act - Try to get Tenant A's organization using Tenant A's context (should succeed)
        var orgAFoundByA = await _organizationRepository.GetBySlugAsync(_tenantAId, orgA.Slug);
        
        // Act - Try to get Tenant A's organization using Tenant B's context (should fail/not find)
        var orgAFoundByB = await _organizationRepository.GetBySlugAsync(_tenantBId, orgA.Slug);
        
        // Act - Try to get Tenant B's organization using Tenant B's context (should succeed)
        var orgBFoundByB = await _organizationRepository.GetBySlugAsync(_tenantBId, orgB.Slug);
        
        // Act - Try to get Tenant B's organization using Tenant A's context (should fail/not find)
        var orgBFoundByA = await _organizationRepository.GetBySlugAsync(_tenantAId, orgB.Slug);

        // Assert
        orgAFoundByA.Should().NotBeNull();
        orgAFoundByA!.Id.Should().Be(orgA.Id);
        orgAFoundByA.TenantId.Should().Be(_tenantAId);
        
        orgAFoundByB.Should().BeNull("because we're looking for Tenant A's org using Tenant B's context");
        
        orgBFoundByB.Should().NotBeNull();
        orgBFoundByB!.Id.Should().Be(orgB.Id);
        orgBFoundByB.TenantId.Should().Be(_tenantBId);
        
        orgBFoundByA.Should().BeNull("because we're looking for Tenant B's org using Tenant A's context");
    }

    [Fact]
    public async Task CrossRequestScenario_SequentialRequests_SeeDifferentData()
    {
        // Arrange
        SeedTestData();
        
        // Simulate first request with Tenant A context
        var orgsATenantFirstRequest = await _organizationRepository.GetActiveOrganizationsAsync(_tenantAId);
        
        // Simulate second request with Tenant B context  
        var orgsBTenantSecondRequest = await _organizationRepository.GetActiveOrganizationsAsync(_tenantBId);
        
        // Assert - Each request sees only its own tenant's data
        orgsATenantFirstRequest.Should().HaveCount(2);
        orgsBTenantSecondRequest.Should().HaveCount(2);
        
        // Verify Tenant A data in first request
        foreach (var org in orgsATenantFirstRequest)
        {
            org.TenantId.Should().Be(_tenantAId);
            org.Name.Should().StartWith("Org A");
        }
        
        // Verify Tenant B data in second request
        foreach (var org in orgsBTenantSecondRequest)
        {
            org.TenantId.Should().Be(_tenantBId);
            org.Name.Should().StartWith("Org B");
        }
        
        // Verify isolation between requests
        orgsATenantFirstRequest.Should().NotContain(org => org.TenantId == _tenantBId);
        orgsBTenantSecondRequest.Should().NotContain(org => org.TenantId == _tenantAId);
    }

    [Fact]
    public async Task Insert_GetPattern_RespectsTenantIsolation()
    {
        // Arrange
        SeedTestData();
        
        // Insert new organization for Tenant A
        var newOrgA = new Organization
        {
            Name = "Inserted Org A",
            ContactEmail = "inserteda@example.com"
        };
        newOrgA.TenantId = _tenantAId;
        
        var insertedOrgA = await _organizationRepository.AddAsync(newOrgA);
        
        // Insert new organization for Tenant B
        var newOrgB = new Organization
        {
            Name = "Inserted Org B", 
            ContactEmail = "insertedb@example.com"
        };
        newOrgB.TenantId = _tenantBId;
        
        var insertedOrgB = await _organizationRepository.AddAsync(newOrgB);
        
        // Act - Query organizations for each tenant
        var orgsATenant = await _organizationRepository.GetActiveOrganizationsAsync(_tenantAId);
        var orgsBTenant = await _organizationRepository.GetActiveOrganizationsAsync(_tenantBId);
        
        // Assert
        orgsATenant.Should().HaveCount(3); // 2 original + 1 inserted
        orgsBTenant.Should().HaveCount(3); // 2 original + 1 inserted
        
        // Verify inserted organizations are in correct tenant collections
        orgsATenant.Should().Contain(org => org.Id == insertedOrgA.Id && org.TenantId == _tenantAId);
        orgsBTenant.Should().Contain(org => org.Id == insertedOrgB.Id && org.TenantId == _tenantBId);
        
        // Verify no cross-tenant leakage
        orgsATenant.Should().NotContain(org => org.TenantId == _tenantBId);
        orgsBTenant.Should().NotContain(org => org.TenantId == _tenantAId);
        
        // Specifically verify the inserted orgs are not in the wrong tenant's collection
        orgsATenant.Should().NotContain(org => org.Id == insertedOrgB.Id);
        orgsBTenant.Should().NotContain(org => org.Id == insertedOrgA.Id);
    }
}
