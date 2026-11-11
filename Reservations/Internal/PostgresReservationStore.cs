using HotelBooking.Rooms;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HotelBooking.Reservations.Internal;

public sealed class ReservationRow
{
    public required string Id { get; set; }
    public required string GuestName { get; set; }
    public required string GuestEmail { get; set; }
    public required string Room { get; set; }
    public DateOnly CheckIn { get; set; }
    public DateOnly CheckOut { get; set; }
    public required string Status { get; set; }
}

public sealed class ReservationsDb(DbContextOptions<ReservationsDb> options) : DbContext(options)
{
    public DbSet<ReservationRow> Reservations => Set<ReservationRow>();

    protected override void OnModelCreating(ModelBuilder model) => model.Entity<ReservationRow>(table =>
    {
        table.ToTable("reservations");
        table.HasKey(r => r.Id);
        table.Property(r => r.Id).HasColumnName("id");
        table.Property(r => r.GuestName).HasColumnName("guest_name");
        table.Property(r => r.GuestEmail).HasColumnName("guest_email");
        table.Property(r => r.Room).HasColumnName("room");
        table.Property(r => r.CheckIn).HasColumnName("check_in");
        table.Property(r => r.CheckOut).HasColumnName("check_out");
        table.Property(r => r.Status).HasColumnName("status");
    });
}

// One instance per request. Loaded objects are flushed after cancellation.
public sealed class PostgresReservationStore(ReservationsDb db, IReadOnlyList<Room> rooms) : IReservationStore
{
    private readonly Dictionary<string, (ReservationRow Row, Reservation Reservation)> loaded = [];
    public int Count => db.Reservations.Count();
    public string NextReservationId() => "R" + db.Database
        .SqlQueryRaw<long>("SELECT nextval('reservation_ids') AS \"Value\"").Single();
    public bool HasOverlap(Room room, DateRange stay) => Confirmed(room, stay).Any();
    public int CountConfirmed(Room room, DateRange stay) => Confirmed(room, stay).Count();

    public void Save(Reservation reservation)
    {
        db.Reservations.Add(new ReservationRow
        {
            Id = reservation.Id, GuestName = reservation.Guest.Name, GuestEmail = reservation.Guest.Email,
            Room = reservation.Room.Number, CheckIn = reservation.Stay.CheckIn,
            CheckOut = reservation.Stay.CheckOut, Status = reservation.Status.ToString()
        });
        // The exclusion constraint checks all writers, including other app instances and direct SQL.
        try { db.SaveChanges(); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: "23P01", ConstraintName: "reservations_no_overlap" })
        {
            // Do not retry the rejected INSERT during the unit-of-work flush.
            db.ChangeTracker.Clear();
            throw new OverlapRejectedException(error);
        }
    }

    public Reservation? Find(string id)
    {
        if (loaded.TryGetValue(id, out var existing)) return existing.Reservation;
        var row = db.Reservations.Find(id);
        if (row is null) return null;
        var reservation = new Reservation(row.Id, new(row.GuestName, row.GuestEmail),
            rooms.First(r => r.Number == row.Room), new(row.CheckIn, row.CheckOut));
        if (row.Status == "Cancelled") reservation.Cancel();
        loaded.Add(id, (row, reservation));
        return reservation;
    }

    public void SaveChanges()
    {
        foreach (var (row, reservation) in loaded.Values) row.Status = reservation.Status.ToString();
        db.SaveChanges();
    }

    private IQueryable<ReservationRow> Confirmed(Room room, DateRange stay) =>
        db.Reservations.Where(r => r.Room == room.Number && r.Status == "Confirmed"
            && r.CheckIn < stay.CheckOut && stay.CheckIn < r.CheckOut);
}
