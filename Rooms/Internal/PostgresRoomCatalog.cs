using Microsoft.EntityFrameworkCore;

namespace HotelBooking.Rooms.Internal;

public sealed class RoomRow
{
    public required string Number
    {
        get; set;
    }
    public required string Type
    {
        get; set;
    }
}

public sealed class RoomsDb(DbContextOptions<RoomsDb> options) : DbContext(options)
{
    public DbSet<RoomRow> Rooms => Set<RoomRow>();

    protected override void OnModelCreating(ModelBuilder model) => model.Entity<RoomRow>(table =>
    {
        table.ToTable("rooms");
        table.HasKey(r => r.Number);
        table.Property(r => r.Number).HasColumnName("number");
        table.Property(r => r.Type).HasColumnName("type");
    });
}

public sealed class PostgresRoomCatalog(IDbContextFactory<RoomsDb> databases) : IRoomCatalog
{
    public IReadOnlyList<Room> All()
    {
        using var db = databases.CreateDbContext();
        return db.Rooms.AsNoTracking().OrderBy(r => r.Number)
            .Select(r => new Room(r.Number, r.Type)).ToArray();
    }
}
