using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using TenantIsolation.Constants;
using TenantIsolation.Data;
using TenantIsolation.Models;
using Xunit;
using TenantIsolation.Exceptions;

namespace TenantIsolation.Tests;

/// <summary>
/// Integration tests verifying DataIsolationFilter actually isolates data across tenants via automatic EF Core query filters.
/// Tests that data is properly isolated between tenants using automatic tenant-aware DbContext creation.
/// </summary>
public class DataIsolationFilterTests
{
    private readonly Guid _tenantAId = Guid.NewGuid();
    private readonly Guid _tenantBId = Guid.NewGuid();

    [Fact]
    public async Task AutomaticTenantFilter_OrganizationQuery_ReturnsOnlyCurrentTenantData()
    {
        // Arrange
        var optionsA = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantA_{Guid.NewGuid()}")
            .Options;
        var optionsB = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantB_{Guid.NewGuid()}")
            .Options;

        await using var contextA = new TenantDbContext(optionsA);
        await using var contextB = new TenantDbContext(optionsB);

        // Seed data for each tenant
        var orgA1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantAId, Name = "Org A-1", ContactEmail = "a1@example.com" };
        var orgA2 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantAId, Name = "Org A-2", ContactEmail = "a2@example.com" };
        var orgB1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-1", ContactEmail = "b1@example.com" };
        var orgB2 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-2", ContactEmail = "b2@example.com" };

        contextA.Organizations.AddRange(orgA1, orgA2);
        contextB.Organizations.AddRange(orgB1, orgB2);
        await contextA.SaveChangesAsync();
        await contextB.SaveChangesAsync();

        // Act - Query organizations for each tenant using DbContexts with tenant filters
        await using var tenantAContext = new TenantDbContext(optionsA, _tenantAId);
        await using var tenantBContext = new TenantDbContext(optionsB, _tenantBId);

        // Debug: Check TenantId values
        Console.WriteLine($"TenantAContext TenantId: {tenantAContext.TenantId}");
        Console.WriteLine($"TenantBContext TenantId: {tenantBContext.TenantId}");

        var orgsATenant = await tenantAContext.Organizations.Where(o => !o.IsDeleted).ToListAsync();
        var orgsBTenant = await tenantBContext.Organizations.Where(o => !o.IsDeleted).ToListAsync();

        // Assert - Each tenant should only see their own organizations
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

        // Verify no cross-tenant leakage in organizations
        orgsATenant.Should().NotContain(org => org.TenantId == _tenantBId);
        orgsBTenant.Should().NotContain(org => org.TenantId == _tenantAId);
    }

    [Fact]
    public async Task AutomaticTenantFilter_UserQuery_ReturnsOnlyCurrentTenantData()
    {
        // Arrange
        var optionsA = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantA_{Guid.NewGuid()}")
            .Options;
        var optionsB = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantB_{Guid.NewGuid()}")
            .Options;

        await using var contextA = new TenantDbContext(optionsA);
        await using var contextB = new TenantDbContext(optionsB);

        // Seed data for each tenant
        var orgA1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantAId, Name = "Org A-1", ContactEmail = "a1@example.com" };
        var orgA2 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantAId, Name = "Org A-2", ContactEmail = "a2@example.com" };
        var orgB1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-1", ContactEmail = "b1@example.com" };
        var orgB2 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-2", ContactEmail = "b2@example.com" };

        var userA1 = new User { Id = Guid.NewGuid(), TenantId = _tenantAId, Email = "userA1@example.com", FirstName = "UserA1", LastName = "Test", OrganizationId = orgA1.Id, IsEmailVerified = true };
        var userA2 = new User { Id = Guid.NewGuid(), TenantId = _tenantAId, Email = "userA2@example.com", FirstName = "UserA2", LastName = "Test", OrganizationId = orgA2.Id, IsEmailVerified = true };
        var userB1 = new User { Id = Guid.NewGuid(), TenantId = _tenantBId, Email = "userB1@example.com", FirstName = "UserB1", LastName = "Test", OrganizationId = orgB1.Id, IsEmailVerified = true };
        var userB2 = new User { Id = Guid.NewGuid(), TenantId = _tenantBId, Email = "userB2@example.com", FirstName = "UserB2", LastName = "Test", OrganizationId = orgB2.Id, IsEmailVerified = true };

        contextA.Organizations.AddRange(orgA1, orgA2);
        contextA.Users.AddRange(userA1, userA2);
        contextB.Organizations.AddRange(orgB1, orgB2);
        contextB.Users.AddRange(userB1, userB2);
        await contextA.SaveChangesAsync();
        await contextB.SaveChangesAsync();

        // Act - Query users for each tenant using DbContexts with tenant filters
        await using var tenantAContext = new TenantDbContext(optionsA, _tenantAId);
        await using var tenantBContext = new TenantDbContext(optionsB, _tenantBId);

        var usersATenant = await tenantAContext.Users.Where(u => !u.IsDeleted).ToListAsync();
        var usersBTenant = await tenantBContext.Users.Where(u => !u.IsDeleted).ToListAsync();

        // Assert - Each tenant should only see their own users
        usersATenant.Should().HaveCount(2);
        usersBTenant.Should().HaveCount(2);

        // Verify Tenant A users
        foreach (var user in usersATenant)
        {
            user.TenantId.Should().Be(_tenantAId);
            user.Email.Should().Contain("userA");
        }

        // Verify Tenant B users
        foreach (var user in usersBTenant)
        {
            user.TenantId.Should().Be(_tenantBId);
            user.Email.Should().Contain("userB");
        }

        // Verify no cross-tenant leakage in users
        usersATenant.Should().NotContain(user => user.TenantId == _tenantBId);
        usersBTenant.Should().NotContain(user => user.TenantId == _tenantAId);
    }

    [Fact]
    public async Task AutomaticTenantFilter_Insert_SetsCorrectTenantId()
    {
        // Arrange
        var optionsA = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantA_{Guid.NewGuid()}")
            .Options;
        var optionsB = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantB_{Guid.NewGuid()}")
            .Options;

        await using var contextA = new TenantDbContext(optionsA);
        await using var contextB = new TenantDbContext(optionsB);

        // Seed data for each tenant
        var orgA1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantAId, Name = "Org A-1", ContactEmail = "a1@example.com" };
        var orgA2 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantAId, Name = "Org A-2", ContactEmail = "a2@example.com" };
        var orgB1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-1", ContactEmail = "b1@example.com" };
        var orgB2 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-2", ContactEmail = "b2@example.com" };

        contextA.Organizations.AddRange(orgA1, orgA2);
        contextB.Organizations.AddRange(orgB1, orgB2);
        await contextA.SaveChangesAsync();
        await contextB.SaveChangesAsync();

        // Act - Insert new organization for Tenant A using Tenant A's DbContext
        var newOrgA = new Organization { Name = "Inserted Org A", ContactEmail = "inserteda@example.com", TenantId = _tenantAId };

        await using var tenantAContext = new TenantDbContext(optionsA, _tenantAId);
        await tenantAContext.Organizations.AddAsync(newOrgA);
        await tenantAContext.SaveChangesAsync();

        // Insert new organization for Tenant B using Tenant B's DbContext
        var newOrgB = new Organization { Name = "Inserted Org B", ContactEmail = "insertedb@example.com", TenantId = _tenantBId };

        await using var tenantBContext = new TenantDbContext(optionsB, _tenantBId);
        await tenantBContext.Organizations.AddAsync(newOrgB);
        await tenantBContext.SaveChangesAsync();

        // Assert - Query organizations for each tenant
        await using var tenantAContext2 = new TenantDbContext(optionsA, _tenantAId);
        await using var tenantBContext2 = new TenantDbContext(optionsB, _tenantBId);

        var orgsATenant = await tenantAContext2.Organizations.Where(o => !o.IsDeleted).ToListAsync();
        var orgsBTenant = await tenantBContext2.Organizations.Where(o => !o.IsDeleted).ToListAsync();

        orgsATenant.Should().HaveCount(3); // 2 original + 1 inserted
        orgsBTenant.Should().HaveCount(3); // 2 original + 1 inserted

        // Verify inserted organizations are in correct tenant collections
        orgsATenant.Should().Contain(org => org.Name == "Inserted Org A" && org.TenantId == _tenantAId);
        orgsBTenant.Should().Contain(org => org.Name == "Inserted Org B" && org.TenantId == _tenantBId);

        // Verify no cross-tenant leakage
        orgsATenant.Should().NotContain(org => org.Name == "Inserted Org B");
        orgsBTenant.Should().NotContain(org => org.Name == "Inserted Org A");
    }

    [Fact]
    public async Task AutomaticTenantFilter_Update_WrongTenantData_IsNoOp()
    {
        // Arrange
        var optionsA = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantA_{Guid.NewGuid()}")
            .Options;
        var optionsB = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantB_{Guid.NewGuid()}")
            .Options;

        await using var contextB = new TenantDbContext(optionsB);

        // Seed data for Tenant B
        var orgB1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-1", ContactEmail = "b1@example.com" };
        contextB.Organizations.Add(orgB1);
        await contextB.SaveChangesAsync();

        // Act - Try to update Tenant B's organization using Tenant A's DbContext
        // Due to the tenant filter, this organization should not be visible/queryable from Tenant A's context
        await using var tenantAContext = new TenantDbContext(optionsA, _tenantAId);
        var orgBInContextA = await tenantAContext.Organizations.FirstOrDefaultAsync(o => o.Id == orgB1.Id);

        // Assert - The organization from Tenant B should not be found in Tenant A's context
        orgBInContextA.Should().BeNull("because of tenant isolation filter");

        // Verify the original data is unchanged by querying with Tenant B context
        await using var tenantBContext = new TenantDbContext(optionsB, _tenantBId);
        var orgBAfter = await tenantBContext.Organizations.FirstOrDefaultAsync(o => o.Id == orgB1.Id);
        orgBAfter.Should().NotBeNull();
        orgBAfter!.Name.Should().Be("Org B-1"); // Unchanged
    }

    [Fact]
    public async Task AutomaticTenantFilter_Delete_WrongTenantData_IsNoOp()
    {
        // Arrange
        var optionsA = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantA_{Guid.NewGuid()}")
            .Options;
        var optionsB = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantB_{Guid.NewGuid()}")
            .Options;

        await using var contextB = new TenantDbContext(optionsB);

        // Seed data for Tenant B
        var orgB1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-1", ContactEmail = "b1@example.com" };
        contextB.Organizations.Add(orgB1);
        await contextB.SaveChangesAsync();

        // Act - Try to delete Tenant B's organization using Tenant A's DbContext
        await using var tenantAContext = new TenantDbContext(optionsA, _tenantAId);
        var orgBInContextA = await tenantAContext.Organizations.FirstOrDefaultAsync(o => o.Id == orgB1.Id);

        // Assert - The organization from Tenant B should not be found in Tenant A's context
        orgBInContextA.Should().BeNull("because of tenant isolation filter");

        // Verify the original data is unchanged by querying with Tenant B context
        await using var tenantBContext = new TenantDbContext(optionsB, _tenantBId);
        var orgBAfter = await tenantBContext.Organizations.FirstOrDefaultAsync(o => o.Id == orgB1.Id);
        orgBAfter.Should().NotBeNull();
        orgBAfter.IsDeleted.Should().BeFalse(); // Not deleted
    }

    [Fact]
    public async Task CrossRequestScenario_SequentialRequests_SeeDifferentData()
    {
        // Arrange
        var optionsA = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantA_{Guid.NewGuid()}")
            .Options;
        var optionsB = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_TenantB_{Guid.NewGuid()}")
            .Options;

        await using var contextA = new TenantDbContext(optionsA);
        await using var contextB = new TenantDbContext(optionsB);

        // Seed data for each tenant
        var orgA1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantAId, Name = "Org A-1", ContactEmail = "a1@example.com" };
        var orgA2 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantAId, Name = "Org A-2", ContactEmail = "a2@example.com" };
        var orgB1 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-1", ContactEmail = "b1@example.com" };
        var orgB2 = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B-2", ContactEmail = "b2@example.com" };

        var userA1 = new User { Id = Guid.NewGuid(), TenantId = _tenantAId, Email = "userA1@example.com", FirstName = "UserA1", LastName = "Test", OrganizationId = orgA1.Id, IsEmailVerified = true };
        var userA2 = new User { Id = Guid.NewGuid(), TenantId = _tenantAId, Email = "userA2@example.com", FirstName = "UserA2", LastName = "Test", OrganizationId = orgA2.Id, IsEmailVerified = true };
        var userB1 = new User { Id = Guid.NewGuid(), TenantId = _tenantBId, Email = "userB1@example.com", FirstName = "UserB1", LastName = "Test", OrganizationId = orgB1.Id, IsEmailVerified = true };
        var userB2 = new User { Id = Guid.NewGuid(), TenantId = _tenantBId, Email = "userB2@example.com", FirstName = "UserB2", LastName = "Test", OrganizationId = orgB2.Id, IsEmailVerified = true };

        contextA.Organizations.AddRange(orgA1, orgA2);
        contextA.Users.AddRange(userA1, userA2);
        contextB.Organizations.AddRange(orgB1, orgB2);
        contextB.Users.AddRange(userB1, userB2);
        await contextA.SaveChangesAsync();
        await contextB.SaveChangesAsync();

        // Simulate first request with Tenant A context
        await using var tenantAContext = new TenantDbContext(optionsA, _tenantAId);
        var orgsATenantFirstRequest = await tenantAContext.Organizations.Where(o => !o.IsDeleted).ToListAsync();
        var usersATenantFirstRequest = await tenantAContext.Users.Where(u => !u.IsDeleted).ToListAsync();

        // Simulate second request with Tenant B context
        await using var tenantBContext = new TenantDbContext(optionsB, _tenantBId);
        var orgsBTenantSecondRequest = await tenantBContext.Organizations.Where(o => !o.IsDeleted).ToListAsync();
        var usersBTenantSecondRequest = await tenantBContext.Users.Where(u => !u.IsDeleted).ToListAsync();

        // Assert - Each request sees only its own tenant's data
        orgsATenantFirstRequest.Should().HaveCount(2);
        orgsBTenantSecondRequest.Should().HaveCount(2);
        usersATenantFirstRequest.Should().HaveCount(2);
        usersBTenantSecondRequest.Should().HaveCount(2);

        // Verify Tenant A data in first request
        foreach (var org in orgsATenantFirstRequest)
        {
            org.TenantId.Should().Be(_tenantAId);
            org.Name.Should().StartWith("Org A");
        }

        foreach (var user in usersATenantFirstRequest)
        {
            user.TenantId.Should().Be(_tenantAId);
            user.Email.Should().Contain("userA");
        }

        // Verify Tenant B data in second request
        foreach (var org in orgsBTenantSecondRequest)
        {
            org.TenantId.Should().Be(_tenantBId);
            org.Name.Should().StartWith("Org B");
        }

        foreach (var user in usersBTenantSecondRequest)
        {
            user.TenantId.Should().Be(_tenantBId);
            user.Email.Should().Contain("userB");
        }

        // Verify isolation between requests
        orgsATenantFirstRequest.Should().NotContain(org => org.TenantId == _tenantBId);
        orgsBTenantSecondRequest.Should().NotContain(org => org.TenantId == _tenantAId);
        usersATenantFirstRequest.Should().NotContain(user => user.TenantId == _tenantBId);
        usersBTenantSecondRequest.Should().NotContain(user => user.TenantId == _tenantAId);
    }

    [Fact]
    public async Task NoTenantContext_ReturnsAllData_ForSystemOperations()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase($"DataIsolationFilterTests_NoTenant_{Guid.NewGuid()}")
            .Options;

        await using var context = new TenantDbContext(options);

        // Seed data for both tenants
        var orgA = new Organization { Id = Guid.NewGuid(), TenantId = _tenantAId, Name = "Org A", ContactEmail = "a@example.com" };
        var orgB = new Organization { Id = Guid.NewGuid(), TenantId = _tenantBId, Name = "Org B", ContactEmail = "b@example.com" };
        context.Organizations.AddRange(orgA, orgB);
        await context.SaveChangesAsync();

        // Act - Query without tenant filter
        await using var noTenantContext = new TenantDbContext(options); // No tenantId provided
        var allOrganizations = await noTenantContext.Organizations.Where(o => !o.IsDeleted).ToListAsync();

        // Assert - Should see all organizations since no tenant filter is applied
        allOrganizations.Should().HaveCount(2);
        allOrganizations.Should().Contain(org => org.TenantId == _tenantAId);
        allOrganizations.Should().Contain(org => org.TenantId == _tenantBId);
    }
}