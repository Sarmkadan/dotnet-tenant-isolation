#nullable enable

using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using TenantIsolation.Data;
using TenantIsolation.Models;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="TenantDbContext"/> using an EF Core InMemory database.
/// Each test gets a fresh database so seeded data never leaks between tests.
/// </summary>
public class TenantDbContextTests
{
    [Fact]
    public void ParameterlessConstructor_LeavesTenantIdUnset()
    {
        using var context = new TenantDbContext();

        context.TenantId.Should().BeNull();
    }

    [Fact]
    public void Constructors_NullOptions_ThrowArgumentNullException()
    {
        var withoutTenant = () => new TenantDbContext((DbContextOptions<TenantDbContext>)null!);
        var withTenant = () => new TenantDbContext((DbContextOptions<TenantDbContext>)null!, Guid.NewGuid());

        withoutTenant.Should().Throw<ArgumentNullException>().WithParameterName("options");
        withTenant.Should().Throw<ArgumentNullException>().WithParameterName("options");
    }

    [Fact]
    public void TenantIdConstructor_StoresTenantIdOrNullWhenOmitted()
    {
        var tenantId = Guid.NewGuid();

        using var scoped = new TenantDbContext(CreateOptions(), tenantId);
        using var unscoped = new TenantDbContext(CreateOptions());

        scoped.TenantId.Should().Be(tenantId);
        unscoped.TenantId.Should().BeNull();
    }

    [Fact]
    public async Task TenantScopedContext_FiltersOutOtherTenantsAndSoftDeletedRows()
    {
        var options = CreateOptions();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var orgA = CreateOrganization(tenantA);
        var deletedOrgA = CreateOrganization(tenantA, isDeleted: true);
        var orgB = CreateOrganization(tenantB);

        await using (var seed = new TenantDbContext(options))
        {
            seed.Organizations.AddRange(orgA, deletedOrgA, orgB);
            seed.Users.AddRange(CreateUser(orgA), CreateUser(orgB));
            await seed.SaveChangesAsync();
        }

        await using var scoped = new TenantDbContext(options, tenantA);

        (await scoped.Organizations.ToListAsync()).Select(o => o.Id).Should().BeEquivalentTo(new[] { orgA.Id });
        (await scoped.Users.ToListAsync()).Should().ContainSingle().Which.TenantId.Should().Be(tenantA);
    }

    [Fact]
    public async Task UnscopedContext_HidesSoftDeletedRowsAcrossAllTenants()
    {
        var options = CreateOptions();
        var activeTenant = CreateTenant("active");
        var deletedTenant = CreateTenant("deleted", isDeleted: true);
        var org = CreateOrganization(activeTenant.Id);
        var deletedOrg = CreateOrganization(activeTenant.Id, isDeleted: true);
        var otherOrg = CreateOrganization(deletedTenant.Id);

        await using (var seed = new TenantDbContext(options))
        {
            seed.Tenants.AddRange(activeTenant, deletedTenant);
            seed.Organizations.AddRange(org, deletedOrg, otherOrg);
            await seed.SaveChangesAsync();
        }

        await using var unscoped = new TenantDbContext(options);

        (await unscoped.Tenants.ToListAsync()).Select(t => t.Slug).Should().BeEquivalentTo(new[] { "active" });
        (await unscoped.Organizations.ToListAsync()).Select(o => o.Id).Should().BeEquivalentTo(new[] { org.Id, otherOrg.Id });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveChanges_StampsUpdatedAtOnlyWhenEntityIsModified(bool useAsync)
    {
        var options = CreateOptions();
        var stale = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var tenant = CreateTenant("acme");
        tenant.UpdatedAt = stale;

        await using (var add = new TenantDbContext(options))
        {
            add.Tenants.Add(tenant);
            await SaveAsync(add, useAsync);
        }

        await using (var check = new TenantDbContext(options))
        {
            (await check.Tenants.SingleAsync()).UpdatedAt.Should().Be(stale);
        }

        await using var edit = new TenantDbContext(options);
        var stored = await edit.Tenants.SingleAsync();
        stored.Name = "Acme Corp";
        await SaveAsync(edit, useAsync);

        stored.UpdatedAt.Should().BeAfter(stale);
        stored.UpdatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void OnModelCreating_ConfiguresUniqueIndexesAndStringEnumConversion()
    {
        using var context = new TenantDbContext(CreateOptions());

        var tenantEntity = context.Model.FindEntityType(typeof(Tenant))!;
        tenantEntity.GetIndexes().Should().Contain(i => i.IsUnique && i.Properties.Single().Name == nameof(Tenant.Slug));

        var configEntity = context.Model.FindEntityType(typeof(TenantConfiguration))!;
        configEntity.GetIndexes().Should().Contain(i => i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(TenantConfiguration.TenantId), nameof(TenantConfiguration.Key) }));

        var usageEntity = context.Model.FindEntityType(typeof(TenantUsageRecord))!;
        usageEntity.FindProperty(nameof(TenantUsageRecord.Period))!.GetProviderClrType().Should().Be(typeof(string));
    }

    // EF Core caches the model per context type, so tenant filters from OnModelCreating would be
    // frozen by whichever context was built first. Keying the cache on TenantId gives each tenant its own model.
    private static DbContextOptions<TenantDbContext> CreateOptions() =>
        new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ReplaceService<IModelCacheKeyFactory, TenantAwareModelCacheKeyFactory>()
            .Options;

    private sealed class TenantAwareModelCacheKeyFactory : ModelCacheKeyFactory
    {
        public TenantAwareModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies)
            : base(dependencies)
        {
        }

        public override object Create(DbContext context, bool designTime) =>
            (base.Create(context, designTime), (context as TenantDbContext)?.TenantId);
    }

    private static Tenant CreateTenant(string slug, bool isDeleted = false) => new()
    {
        Id = Guid.NewGuid(),
        Slug = slug,
        Name = slug,
        AdminEmail = $"admin@{slug}.example.test",
        IsDeleted = isDeleted
    };

    private static Organization CreateOrganization(Guid tenantId, bool isDeleted = false) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        Name = "Org",
        ContactEmail = "org@example.test",
        IsDeleted = isDeleted
    };

    private static User CreateUser(Organization organization) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = organization.TenantId,
        OrganizationId = organization.Id,
        Email = $"{Guid.NewGuid():N}@example.test",
        FirstName = "Jane",
        LastName = "Doe"
    };

    private static async Task SaveAsync(TenantDbContext context, bool useAsync)
    {
        if (useAsync)
        {
            await context.SaveChangesAsync();
        }
        else
        {
            context.SaveChanges();
        }
    }
}
