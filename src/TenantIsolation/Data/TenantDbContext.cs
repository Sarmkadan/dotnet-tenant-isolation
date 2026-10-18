#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.EntityFrameworkCore;
using TenantIsolation.Models;

namespace TenantIsolation.Data;

/// <summary>
/// Provides the Entity Framework Core database context for the tenant isolation framework.
/// Manages entity configurations, relationships, and soft-delete filters for all tenant-related models.
/// </summary>
public class TenantDbContext : DbContext
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TenantDbContext"/> class.
    /// </summary>
    public TenantDbContext()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantDbContext"/> class with specified options.
    /// </summary>
    /// <param name="options">The options to be used by the <see cref="DbContext"/>.</param>
    public TenantDbContext(DbContextOptions<TenantDbContext> options)
        : base(options)
    {
        ArgumentNullException.ThrowIfNull(options);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantDbContext"/> class with specified options and tenant identifier.
    /// </summary>
    /// <param name="options">The options to be used by the <see cref="DbContext"/>.</param>
    /// <param name="tenantId">The tenant identifier for which to apply isolation filters.</param>
    public TenantDbContext(DbContextOptions<TenantDbContext> options, Guid? tenantId = null)
        : base(options)
    {
        ArgumentNullException.ThrowIfNull(options);
        TenantId = tenantId;
    }

    /// <summary>
    /// Gets the tenant identifier for which isolation filters are applied.
    /// </summary>
    public Guid? TenantId { get; }

    // DbSets for domain models
    public DbSet<Tenant> Tenants { get; set; }
    public DbSet<TenantConfiguration> TenantConfigurations { get; set; }
    public DbSet<TenantConnectionString> TenantConnectionStrings { get; set; }
    public DbSet<Organization> Organizations { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<DataIsolationPolicy> DataIsolationPolicies { get; set; }
    public DbSet<TenantFeature> TenantFeatures { get; set; }
public DbSet<TenantUsageRecord> TenantUsageRecords { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        base.OnModelCreating(modelBuilder);

        // Configure Tenant entity
        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Slug).IsUnique();
            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.CreatedAt);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Slug).IsRequired().HasMaxLength(100);
            entity.Property(e => e.AdminEmail).IsRequired();
            entity.Property(e => e.Metadata).HasColumnType("nvarchar(max)");
        });

        // Configure TenantConfiguration entity
        modelBuilder.Entity<TenantConfiguration>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.TenantId, e.Key }).IsUnique();
            entity.HasIndex(e => e.TenantId);
            entity.Property(e => e.Key).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Value).IsRequired();
            entity.HasOne(e => e.Tenant)
                .WithMany()
                .HasForeignKey(e => e.TenantId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure TenantConnectionString entity
        modelBuilder.Entity<TenantConnectionString>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.TenantId, e.IsPrimary });
            entity.HasIndex(e => e.TenantId);
            entity.Property(e => e.ConnectionString).IsRequired();
            entity.Property(e => e.DatabaseType).IsRequired().HasMaxLength(50);
            entity.HasOne(e => e.Tenant)
                .WithMany()
                .HasForeignKey(e => e.TenantId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure Organization entity
        modelBuilder.Entity<Organization>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.TenantId, e.Slug });
            entity.HasIndex(e => e.TenantId);
            entity.HasIndex(e => e.IsActive);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.ContactEmail).IsRequired();
            entity.Property(e => e.Metadata).HasColumnType("nvarchar(max)");
            entity.HasOne(e => e.Tenant)
                .WithMany()
                .HasForeignKey(e => e.TenantId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Users)
                .WithOne(u => u.Organization)
                .HasForeignKey(u => u.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure User entity
        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.TenantId, e.Email }).IsUnique();
            entity.HasIndex(e => new { e.OrganizationId, e.IsActive });
            entity.HasIndex(e => e.TenantId);
            entity.HasIndex(e => e.IsActive);
            entity.HasIndex(e => e.LastLoginAt);
            entity.Property(e => e.Email).IsRequired().HasMaxLength(255);
            entity.Property(e => e.FirstName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.LastName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Role).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Preferences).HasColumnType("nvarchar(max)");
            entity.HasOne(e => e.Tenant)
                .WithMany()
                .HasForeignKey(e => e.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Organization)
                .WithMany(o => o.Users)
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure DataIsolationPolicy entity
        modelBuilder.Entity<DataIsolationPolicy>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.TenantId, e.EntityType });
            entity.HasIndex(e => e.TenantId);
            entity.HasIndex(e => e.PolicyType);
            entity.Property(e => e.EntityType).IsRequired().HasMaxLength(100);
            entity.Property(e => e.FilterRule).HasColumnType("nvarchar(max)");
            entity.HasOne(e => e.Tenant)
                .WithMany()
                .HasForeignKey(e => e.TenantId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure TenantFeature entity
        modelBuilder.Entity<TenantFeature>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.TenantId, e.FeatureKey }).IsUnique();
            entity.HasIndex(e => e.TenantId);
            entity.HasIndex(e => e.IsEnabled);
            entity.Property(e => e.FeatureKey).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Metadata).HasColumnType("nvarchar(max)");
            entity.HasOne(e => e.Tenant)
                .WithMany()
                .HasForeignKey(e => e.TenantId)
                .OnDelete(DeleteBehavior.Cascade);
        });

// Configure TenantUsageRecord entity
modelBuilder.Entity<TenantUsageRecord>(entity =>
{
    entity.HasKey(e => e.Id);
    entity.HasIndex(e => new { e.TenantId, e.MetricKey }).IsUnique();
    entity.HasIndex(e => e.TenantId);
    entity.HasIndex(e => e.PeriodStart);
    entity.Property(e => e.MetricKey).IsRequired().HasMaxLength(100);
    entity.Property(e => e.Period).HasConversion<string>();
    entity.HasOne(e => e.Tenant)
        .WithMany()
        .HasForeignKey(e => e.TenantId)
        .OnDelete(DeleteBehavior.Cascade);
});

        // Apply tenant isolation filters if TenantId is provided
        if (TenantId.HasValue)
        {
            var tenantIdValue = TenantId.Value;

            // Apply tenant isolation filters for tenant-scoped entities
            modelBuilder.Entity<Organization>().HasQueryFilter(o => o.TenantId == tenantIdValue && !o.IsDeleted);
            modelBuilder.Entity<User>().HasQueryFilter(u => u.TenantId == tenantIdValue && !u.IsDeleted);
            modelBuilder.Entity<TenantConfiguration>().HasQueryFilter(tc => tc.TenantId == tenantIdValue);
            modelBuilder.Entity<TenantConnectionString>().HasQueryFilter(tcs => tcs.TenantId == tenantIdValue);
            modelBuilder.Entity<DataIsolationPolicy>().HasQueryFilter(dip => dip.TenantId == tenantIdValue);
            modelBuilder.Entity<TenantFeature>().HasQueryFilter(tf => tf.TenantId == tenantIdValue);
            modelBuilder.Entity<TenantUsageRecord>().HasQueryFilter(tur => tur.TenantId == tenantIdValue);
        }
        else
        {
            // Apply only soft delete filters when no tenant context (for system operations)
            modelBuilder.Entity<Tenant>().HasQueryFilter(e => !e.IsDeleted);
            modelBuilder.Entity<Organization>().HasQueryFilter(e => !e.IsDeleted);
            modelBuilder.Entity<User>().HasQueryFilter(e => !e.IsDeleted);
        }


    }

    /// <summary>
    /// Save changes with current tenant enforcement
    /// </summary>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // Set CreatedAt and UpdatedAt timestamps
        var entries = ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified);

        foreach (var entry in entries)
        {
            if (entry.Entity is Tenant || entry.Entity is Organization || entry.Entity is User)
            {
                if (entry.State == EntityState.Modified)
                {
                    entry.Property("UpdatedAt").CurrentValue = DateTime.UtcNow;
                }
            }
        }

        return await base.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Synchronous save changes override
    /// </summary>
    public override int SaveChanges()
    {
        var entries = ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified);

        foreach (var entry in entries)
        {
            if (entry.Entity is Tenant || entry.Entity is Organization || entry.Entity is User)
            {
                if (entry.State == EntityState.Modified)
                {
                    entry.Property("UpdatedAt").CurrentValue = DateTime.UtcNow;
                }
            }
        }

        return base.SaveChanges();
    }

    public override string ToString() => $"TenantDbContext {{ Tenants = {Tenants}, TenantConfigurations = {TenantConfigurations}, TenantConnectionStrings = {TenantConnectionStrings}, Organizations = {Organizations}, Users = {Users}, DataIsolationPolicies = {DataIsolationPolicies} }}";
}
