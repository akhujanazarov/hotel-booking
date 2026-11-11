using StackExchange.Redis;

namespace HotelBooking.Api;

public interface IKeyValueStore
{
    string? Get(string key);
    void Set(string key, string value, TimeSpan ttl);
    void Increment(string key);
}

public sealed class RedisKeyValueStore(IDatabase redis) : IKeyValueStore
{
    public string? Get(string key) => (string?)redis.StringGet(key);
    public void Set(string key, string value, TimeSpan ttl) => redis.StringSet(key, value, ttl);
    public void Increment(string key) => redis.StringIncrement(key);
}

public sealed class AvailabilityCache(IKeyValueStore store)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    public const string VersionKey = "availability:version";
    public string Key(DateOnly checkIn, DateOnly checkOut) =>
        $"availability:v{store.Get(VersionKey) ?? "0"}:{checkIn:yyyy-MM-dd}:{checkOut:yyyy-MM-dd}";
    public string? Get(string key) => store.Get(key);
    public void Set(string key, string roomNumbers) => store.Set(key, roomNumbers, Ttl);
    public void Invalidate() => store.Increment(VersionKey);
}
