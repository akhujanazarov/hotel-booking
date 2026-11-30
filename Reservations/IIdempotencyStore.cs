namespace HotelBooking.Reservations;

// A key belongs to one client intention, not to a particular HTTP attempt.
public record IdempotencyRecord(string RequestHash, string ReservationId);

public interface IIdempotencyStore
{
    IdempotencyRecord? Find(string key);
    void Save(string key, IdempotencyRecord record);
}
