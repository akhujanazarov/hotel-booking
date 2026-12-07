namespace HotelBooking.Reservations.Internal;

public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private readonly Dictionary<string, IdempotencyRecord> rows = new(StringComparer.Ordinal);
    private readonly object gate = new();
    public IdempotencyRecord? Find(string key)
    {
        lock (gate)
            return rows.GetValueOrDefault(key);
    }
    public void Save(string key, IdempotencyRecord record)
    {
        lock (gate)
            rows.Add(key, record);
    }
}
