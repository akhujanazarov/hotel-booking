using HotelBooking.Rooms;
using HotelBooking.Reservations;
namespace HotelBooking.Reservations.Internal;

public class InMemoryReservationStore : IReservationStore
{
    private readonly List<Reservation> rows = [];
    // Protect list operations only. HasOverlap + Save remains non-atomic on purpose.
    private readonly object gate = new();
    private int nextId = 100;
    public string NextReservationId() => $"R{Interlocked.Increment(ref nextId)}";
    public int Count
    {
        get
        {
            lock (gate)
                return rows.Count;
        }
    }
    public bool HasOverlap(Room room, DateRange stay)
    {
        lock (gate)
            return rows.Any(r => r.Blocks(room, stay));
    }
    public void Save(Reservation reservation)
    {
        lock (gate)
        {
            if (rows.Any(r => r.Blocks(reservation.Room, reservation.Stay))
                && reservation.Status == ReservationStatus.Confirmed)
                throw new OverlapRejectedException();
            if (rows.Any(r => r.Id == reservation.Id))
                throw new InvalidOperationException("Duplicate reservation id.");
            rows.Add(reservation);
        }
    }
    public Reservation? Find(string id)
    {
        lock (gate)
            return rows.Find(r => r.Id == id);
    }
    public int CountConfirmed(Room room, DateRange stay)
    {
        lock (gate)
            return rows.Count(r => r.Blocks(room, stay));
    }
}
