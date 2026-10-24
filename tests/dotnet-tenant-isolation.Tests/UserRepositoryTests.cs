#nullable enable

using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TenantIsolation.Data;
using TenantIsolation.Models;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="UserRepository"/> using an EF Core InMemory database (fresh per test).
/// </summary>
public class UserRepositoryTests
{
    private readonly DbContextOptions<TenantDbContext> _options = new DbContextOptionsBuilder<TenantDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private readonly UserRepository _sut;

    public UserRepositoryTests()
    {
        var mockFactory = new Mock<ITenantDbContextFactory<TenantDbContext>>();
        mockFactory.Setup(f => f.Create()).Returns(() => new TenantDbContext(_options));
        _sut = new UserRepository(mockFactory.Object);
    }

    [Fact]
    public async Task GetByEmailAsync_FindsUserInTenantOnly_AndSkipsDeleted()
    {
        var tenant = Guid.NewGuid();
        var org = Guid.NewGuid();
        await SeedAsync(
            NewUser(tenant, org, "ann@acme.test"),
            NewUser(Guid.NewGuid(), org, "bob@acme.test"),
            NewUser(tenant, org, "gone@acme.test", isDeleted: true));

        var found = await _sut.GetByEmailAsync("ann@acme.test", tenant);

        found!.Email.Should().Be("ann@acme.test");
        (await _sut.GetByEmailAsync("bob@acme.test", tenant)).Should().BeNull();
        (await _sut.GetByEmailAsync("gone@acme.test", tenant)).Should().BeNull();
    }

    [Fact]
    public async Task NullOrEmptyArguments_ThrowArgumentException()
    {
        var tenant = Guid.NewGuid();
        Func<Task>[] calls =
        {
            () => _sut.GetByEmailAsync(null!, tenant),
            () => _sut.GetByEmailAsync("", tenant),
            () => _sut.GetByRoleAsync(tenant, null!),
            () => _sut.GetByRoleAsync(tenant, ""),
            () => _sut.SearchAsync(tenant, null!),
            () => _sut.SearchAsync(tenant, ""),
        };
        foreach (var call in calls)
            await call.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GetActiveUsersInOrganizationAsync_ReturnsActiveMembersOrderedByName()
    {
        var tenant = Guid.NewGuid();
        var acme = Guid.NewGuid();
        await SeedAsync(
            NewUser(tenant, acme, "z@acme.test", first: "Zoe", last: "Adams"),
            NewUser(tenant, acme, "a@acme.test", first: "Adam", last: "Zed"),
            NewUser(tenant, acme, "b@acme.test", first: "Adam", last: "Baker"),
            NewUser(tenant, acme, "off@acme.test", first: "Olga", isActive: false),
            NewUser(tenant, acme, "del@acme.test", first: "Dan", isDeleted: true),
            NewUser(tenant, Guid.NewGuid(), "other@x.test", first: "Eve"));

        var members = await _sut.GetActiveUsersInOrganizationAsync(acme);

        members.Select(u => u.Email).Should().Equal("b@acme.test", "a@acme.test", "z@acme.test");
        (await _sut.GetActiveUsersInOrganizationAsync(Guid.NewGuid())).Should().BeEmpty();
    }

    [Fact]
    public async Task GetByRoleAsync_AndGetUnverifiedUsersAsync_FilterWithinTenant_AndSkipDeleted()
    {
        var tenant = Guid.NewGuid();
        var org = Guid.NewGuid();
        await SeedAsync(
            NewUser(tenant, org, "admin1@t.test", role: "Admin"),
            NewUser(tenant, org, "user1@t.test", verified: false),
            NewUser(tenant, org, "admin-old@t.test", role: "Admin", verified: false, isDeleted: true),
            NewUser(Guid.NewGuid(), org, "ghost@other.test", verified: false),
            NewUser(Guid.NewGuid(), org, "admin-other@t.test", role: "Admin"));

        var admins = await _sut.GetByRoleAsync(tenant, "Admin");
        var unverified = await _sut.GetUnverifiedUsersAsync(tenant);

        admins.Select(u => u.Email).Should().Equal("admin1@t.test");
        unverified.Select(u => u.Email).Should().Equal("user1@t.test");
        (await _sut.GetByRoleAsync(tenant, "Owner")).Should().BeEmpty();
    }

    [Fact]
    public async Task GetNeverLoggedInAsync_OrdersByCreation_AndGetRecentlyActiveAsync_UsesDayWindow()
    {
        var tenant = Guid.NewGuid();
        var org = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await SeedAsync(
            NewUser(tenant, org, "newer@t.test", createdAt: now.AddDays(-1)),
            NewUser(tenant, org, "older@t.test", createdAt: now.AddDays(-30)),
            NewUser(tenant, org, "deleted@t.test", createdAt: now.AddDays(-60), isDeleted: true),
            NewUser(tenant, org, "fresh@t.test", lastLoginAt: now.AddDays(-2)),
            NewUser(tenant, org, "edge@t.test", lastLoginAt: now.AddDays(-6)),
            NewUser(tenant, org, "stale@t.test", lastLoginAt: now.AddDays(-8)));

        var neverLoggedIn = await _sut.GetNeverLoggedInAsync(tenant);
        var recent = await _sut.GetRecentlyActiveAsync(tenant);

        neverLoggedIn.Select(u => u.Email).Should().Equal("older@t.test", "newer@t.test");
        recent.Select(u => u.Email).Should().Equal("fresh@t.test", "edge@t.test");
        (await _sut.GetRecentlyActiveAsync(tenant, 1)).Should().BeEmpty();
    }

    [Fact]
    public async Task GetLockedAccountsAsync_OnlyFutureLocks_AndGetUserCountAsync_ExcludesDeletedAndOtherTenants()
    {
        var tenant = Guid.NewGuid();
        var org = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await SeedAsync(
            NewUser(tenant, org, "locked@t.test", lockedUntil: now.AddMinutes(15)),
            NewUser(tenant, org, "expired@t.test", lockedUntil: now.AddMinutes(-1)),
            NewUser(tenant, org, "free@t.test"),
            NewUser(tenant, org, "gone@t.test", lockedUntil: now.AddMinutes(15), isDeleted: true),
            NewUser(Guid.NewGuid(), org, "elsewhere@t.test", lockedUntil: now.AddMinutes(15)));

        var locked = await _sut.GetLockedAccountsAsync(tenant);

        locked.Select(u => u.Email).Should().Equal("locked@t.test");
        (await _sut.GetUserCountAsync(tenant)).Should().Be(3);
        (await _sut.GetUserCountAsync(Guid.NewGuid())).Should().Be(0);
    }

    [Fact]
    public async Task SearchAsync_MatchesEmailOrNames_CaseInsensitively_AndSkipsDeleted()
    {
        var tenant = Guid.NewGuid();
        var org = Guid.NewGuid();
        await SeedAsync(
            NewUser(tenant, org, "jane@acme.test", first: "Jane", last: "Doe"),
            NewUser(tenant, org, "mark@ACME-partners.test", first: "Mark", last: "Ross"),
            NewUser(tenant, org, "leo@other.test", first: "Leonard", last: "Acmeson"),
            NewUser(tenant, org, "kim@other.test", first: "Kim", last: "Lee"),
            NewUser(tenant, org, "acme-old@acme.test", isDeleted: true),
            NewUser(Guid.NewGuid(), org, "acme-x@acme.test"));

        var results = await _sut.SearchAsync(tenant, "ACME");

        results.Select(u => u.Email).Should().Equal("jane@acme.test", "leo@other.test", "mark@ACME-partners.test");
        (await _sut.SearchAsync(tenant, "zzz")).Should().BeEmpty();
    }

    private async Task SeedAsync(params User[] users)
    {
        await using var db = new TenantDbContext(_options);
        db.Set<User>().AddRange(users);
        await db.SaveChangesAsync();
    }

    private static User NewUser(Guid tenantId, Guid organizationId, string email, string first = "First",
        string last = "Last", string role = "User", bool isActive = true, bool verified = true,
        bool isDeleted = false, DateTime? lastLoginAt = null, DateTime? lockedUntil = null,
        DateTime? createdAt = null) => new()
    {
        Id = Guid.NewGuid(), TenantId = tenantId, OrganizationId = organizationId, Email = email,
        FirstName = first, LastName = last, Role = role, IsActive = isActive, IsEmailVerified = verified,
        IsDeleted = isDeleted, LastLoginAt = lastLoginAt, LockedUntil = lockedUntil,
        CreatedAt = createdAt ?? DateTime.UtcNow
    };
}
