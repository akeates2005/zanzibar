using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Poc.Shipping;

public sealed class Parcel
{
    public required string Id { get; init; }

    public required string CustomerId { get; init; }

    public required string Description { get; init; }

    public required string CreatedBy { get; init; }
}

public enum ParcelChangeKind
{
    Register,
    Remove,
}

/// <summary>A change the platform has to hear about, saved in the same transaction as the parcel it describes.</summary>
public sealed class ParcelChange
{
    public long Sequence { get; init; }

    public required ParcelChangeKind Kind { get; init; }

    public required string ParcelId { get; init; }

    public required string CustomerId { get; init; }

    /// <summary>Set once the platform has answered, whether it accepted or refused.</summary>
    public bool Delivered { get; set; }

    /// <summary>Whether the platform said the engine already has it.</summary>
    public bool Applied { get; set; }

    /// <summary>The platform's refusal code, when it refused.</summary>
    public string? RefusedCode { get; set; }
}

public sealed class ShippingDbContext(DbContextOptions<ShippingDbContext> options) : DbContext(options)
{
    public DbSet<Parcel> Parcels => Set<Parcel>();

    public DbSet<ParcelChange> Changes => Set<ParcelChange>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Parcel>().HasKey(p => p.Id);
        modelBuilder.Entity<ParcelChange>(b =>
        {
            b.HasKey(c => c.Sequence);
            b.Property(c => c.Kind).HasConversion<string>();
            b.HasIndex(c => c.Delivered);
        });
    }
}

/// <summary>An in-memory database, kept alive by one open connection, as the platform's demo mode does.</summary>
public sealed class ShippingDatabase : IDisposable
{
    private readonly SqliteConnection _keepAlive;

    public ShippingDatabase()
    {
        ConnectionString = $"Data Source=shipping-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(ConnectionString);
        _keepAlive.Open();
    }

    public string ConnectionString { get; }

    public void Dispose() => _keepAlive.Dispose();
}
