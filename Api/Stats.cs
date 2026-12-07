using HotelBooking.Reservations;
using HotelBooking.Rooms;
using HotelBooking.Notifications;

namespace HotelBooking.Api;

// Counts the reservation-store overlap queries made by searches, not every SQL command.
public sealed class Stats
{
    private long searches, databaseQueries, cacheHits, cacheMisses;
    private readonly AsyncLocal<bool> searching = new();
    public bool IsSearching => searching.Value;
    public IDisposable MeasureSearch()
    {
        var previous = searching.Value;
        searching.Value = true;
        return new Scope(() => searching.Value = previous);
    }
    private sealed class Scope(Action finish) : IDisposable
    {
        public void Dispose() => finish();
    }
    public void AddSearch() => Interlocked.Increment(ref searches);
    public void AddQuery() => Interlocked.Increment(ref databaseQueries);
    public void AddHit() => Interlocked.Increment(ref cacheHits);
    public void AddMiss() => Interlocked.Increment(ref cacheMisses);
    public object Answer(NotificationCounts? notifications = null)
    {
        notifications ??= new(0, 0, 0, 0);
        return new
        {
            searches = Interlocked.Read(ref searches),
            databaseQueries = Interlocked.Read(ref databaseQueries),
            cacheHits = Interlocked.Read(ref cacheHits),
            cacheMisses = Interlocked.Read(ref cacheMisses),
            notificationsAccepted = notifications.Accepted,
            notificationsRejected = notifications.Rejected,
            notificationsCompleted = notifications.Completed,
            notificationsQueued = notifications.Queued
        };
    }
}

public sealed class CountingReservationStore(IReservationStore inner, Stats stats) : IReservationStore
{
    public int Count => inner.Count;
    public string NextReservationId() => inner.NextReservationId();
    public bool HasOverlap(Room room, DateRange stay)
    {
        if (stats.IsSearching)
            stats.AddQuery();
        return inner.HasOverlap(room, stay);
    }
    public void Save(Reservation reservation) => inner.Save(reservation);
    public Reservation? Find(string id) => inner.Find(id);
    public int CountConfirmed(Room room, DateRange stay) => inner.CountConfirmed(room, stay);
}
