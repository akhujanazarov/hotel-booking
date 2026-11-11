using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HotelBooking.Api;
using HotelBooking.Notifications.Internal;
using HotelBooking.Reservations;
using HotelBooking.Reservations.Internal;
using HotelBooking.Rooms;
using HotelBooking.Rooms.Internal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Xunit;

namespace HotelBooking.Tests;

public class ApiTests
{
    private const string Search = "/rooms/availability?checkIn=2026-11-12&checkOut=2026-11-14";
    private static object Booking(string room = "R7", string start = "2026-11-12", string end = "2026-11-14") =>
        new { guestName = "Maya", guestEmail = "maya@example.test", room, checkIn = start, checkOut = end };

    [Fact]
    public async Task Search_returns_200_with_cursor_pagination()
    {
        await using var host = await Fixture.Start();
        var response = await host.Client.GetAsync(Search);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = await Json(response);
        Assert.Equal(2, body.RootElement.GetProperty("rooms").GetArrayLength());
        using var first = await Json(await host.Client.GetAsync(Search + "&limit=1"));
        Assert.Equal("R7", first.RootElement.GetProperty("next").GetString());
        using var second = await Json(await host.Client.GetAsync(Search + "&limit=1&after=R7"));
        Assert.Equal("R8", second.RootElement.GetProperty("rooms")[0].GetProperty("number").GetString());
        Assert.Equal(JsonValueKind.Null, second.RootElement.GetProperty("next").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync(Search + "&limit=0")).StatusCode);
        var contract = await host.Client.GetStringAsync("/openapi.yaml");
        Assert.Contains("/stats:", contract);
    }

    [Fact]
    public async Task Book_returns_201_then_overlap_409()
    {
        await using var host = await Fixture.Start();
        var accepted = await host.Client.PostAsJsonAsync("/reservations", Booking());
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        using var result = await Json(accepted);
        Assert.Equal("R101", result.RootElement.GetProperty("id").GetString());
        Assert.False(result.RootElement.GetProperty("notificationFailed").GetBoolean());
        var clash = await host.Client.PostAsJsonAsync("/reservations", Booking(start: "2026-11-13", end: "2026-11-15"));
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Equal("application/problem+json", clash.Content.Headers.ContentType!.MediaType);
        using var problem = await Json(clash);
        Assert.Equal("Unavailable", problem.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Invalid_dates_and_bad_requests_return_400()
    {
        await using var host = await Fixture.Start();
        foreach (var bad in new[] { Booking(end: "2026-11-12"), Booking(end: "2026-11-11"), Booking(start: "wrong") })
            Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.PostAsJsonAsync("/reservations", bad)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.PostAsync("/reservations",
            new StringContent("{", Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.PostAsJsonAsync("/reservations", new { guestName = "Maya" })).StatusCode);
        var unknown = await host.Client.PostAsJsonAsync("/reservations", Booking(room: "R99"));
        using var problem = await Json(unknown);
        Assert.Equal("UnknownRoom", problem.RootElement.GetProperty("title").GetString());
        Assert.Equal(0, host.Store.Count);
    }

    [Fact]
    public async Task Cancel_returns_204_then_404_and_keeps_history()
    {
        await using var host = await Fixture.Start();
        await host.Client.PostAsJsonAsync("/reservations", Booking());
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync("/reservations/R101")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync("/reservations/R101")).StatusCode);
        Assert.Equal(ReservationStatus.Cancelled, host.Store.Find("R101")!.Status);
    }

    [Fact]
    public async Task Cache_reuses_search_expires_and_never_authorizes_booking()
    {
        await using var host = await Fixture.Start(cache: true, invalidate: false);
        await host.Client.GetAsync(Search);
        await host.Client.GetAsync(Search);
        using var stats = await Json(await host.Client.GetAsync("/stats"));
        Assert.Equal(2, stats.RootElement.GetProperty("databaseQueries").GetInt64());
        Assert.Equal(1, stats.RootElement.GetProperty("cacheHits").GetInt64());
        await host.Client.PostAsJsonAsync("/reservations", Booking());
        using var stale = await Json(await host.Client.GetAsync(Search));
        Assert.Equal(2, stale.RootElement.GetProperty("rooms").GetArrayLength());
        Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PostAsJsonAsync("/reservations", Booking())).StatusCode);
        host.CacheStore.Advance(TimeSpan.FromSeconds(31));
        using var fresh = await Json(await host.Client.GetAsync(Search));
        Assert.Single(fresh.RootElement.GetProperty("rooms").EnumerateArray());
        await host.Client.PostAsJsonAsync("/reservations", Booking(room: "R8"));
        host.CacheStore.Advance(TimeSpan.FromSeconds(31));
        using var empty = await Json(await host.Client.GetAsync(Search));
        Assert.Empty(empty.RootElement.GetProperty("rooms").EnumerateArray());
        await host.Client.GetAsync(Search); // An empty cached answer is still a hit.
        using var after = await Json(await host.Client.GetAsync("/stats"));
        Assert.Equal(6, after.RootElement.GetProperty("databaseQueries").GetInt64());
    }

    [Fact]
    public async Task Booking_and_cancellation_invalidate_every_cached_date_range()
    {
        await using var host = await Fixture.Start(cache: true);
        var overlapping = "/rooms/availability?checkIn=2026-11-13&checkOut=2026-11-15";
        await host.Client.GetAsync(Search);
        await host.Client.GetAsync(overlapping);
        await host.Client.PostAsJsonAsync("/reservations", Booking());
        Assert.Equal("1", host.CacheStore.Get(AvailabilityCache.VersionKey));
        using var booked = await Json(await host.Client.GetAsync(Search));
        using var other = await Json(await host.Client.GetAsync(overlapping));
        Assert.Single(booked.RootElement.GetProperty("rooms").EnumerateArray());
        Assert.Single(other.RootElement.GetProperty("rooms").EnumerateArray());
        await host.Client.DeleteAsync("/reservations/R101");
        Assert.Equal("2", host.CacheStore.Get(AvailabilityCache.VersionKey));
        using var cancelled = await Json(await host.Client.GetAsync(Search));
        Assert.Equal(2, cancelled.RootElement.GetProperty("rooms").GetArrayLength());
        await host.Client.DeleteAsync("/reservations/R101");
        Assert.Equal("2", host.CacheStore.Get(AvailabilityCache.VersionKey));
    }

    [Fact]
    public async Task Concurrent_requests_accept_one_booking_and_reject_the_other()
    {
        await using var host = await Fixture.Start(slowStepMs: 300);
        var responses = await Task.WhenAll(
            Task.Run(() => host.Client.PostAsJsonAsync("/reservations", Booking())),
            Task.Run(() => host.Client.PostAsJsonAsync("/reservations", Booking())));
        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).OrderBy(s => s));
        Assert.Equal(1, host.Store.CountConfirmed(new("R7", "Standard"), new(new(2026, 11, 12), new(2026, 11, 14))));
    }

    [Fact]
    public void Store_rejects_overlapping_save_without_precheck_but_allows_adjacent_and_cancelled()
    {
        var store = new InMemoryReservationStore();
        var room = new Room("R7", "Standard");
        var guest = new Guest("Maya", "maya@example.test");
        var first = new Reservation(store.NextReservationId(), guest, room, new(new(2026, 11, 12), new(2026, 11, 14)));
        store.Save(first);
        Assert.Throws<OverlapRejectedException>(() => store.Save(new(store.NextReservationId(), guest, room,
            new(new(2026, 11, 13), new(2026, 11, 15)))));
        store.Save(new(store.NextReservationId(), guest, room, new(new(2026, 11, 14), new(2026, 11, 16))));
        first.Cancel();
        store.Save(new(store.NextReservationId(), guest, room, new(new(2026, 11, 12), new(2026, 11, 14))));
        Assert.Equal(1, store.CountConfirmed(room, first.Stay));
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    private sealed class Fixture(WebApplication app, HttpClient client, InMemoryReservationStore store, FakeKeyValueStore cacheStore) : IAsyncDisposable
    {
        public HttpClient Client => client;
        public InMemoryReservationStore Store => store;
        public FakeKeyValueStore CacheStore => cacheStore;
        public static async Task<Fixture> Start(bool cache = false, bool invalidate = true, int slowStepMs = 0)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            var app = builder.Build();
            Room[] rooms = [new("R7", "Standard"), new("R8", "Deluxe")];
            var store = new InMemoryReservationStore();
            var stats = new Stats();
            var kv = new FakeKeyValueStore();
            IResult Work(Func<BookingService, IResult> action) => action(new(new InMemoryRoomCatalog(rooms),
                new CountingReservationStore(store, stats), new EmailNotificationSender(), slowStepMs));
            HotelApi.Map(app, rooms, Work, stats, cache ? new AvailabilityCache(kv) : null, invalidate);
            await app.StartAsync();
            return new(app, app.GetTestClient(), store, kv);
        }
        public async ValueTask DisposeAsync() { client.Dispose(); await app.DisposeAsync(); }
    }

    private sealed class FakeKeyValueStore : IKeyValueStore
    {
        private readonly Dictionary<string, (string Value, TimeSpan Expires)> rows = [];
        private TimeSpan now;
        public void Advance(TimeSpan amount) => now += amount;
        public string? Get(string key) => rows.TryGetValue(key, out var row) && row.Expires > now ? row.Value : null;
        public void Set(string key, string value, TimeSpan ttl) => rows[key] = (value, now + ttl);
        public void Increment(string key) => rows[key] = (((long.Parse(Get(key) ?? "0") + 1).ToString()), TimeSpan.MaxValue);
    }
}
