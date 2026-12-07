using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelBooking.Api;
using HotelBooking.Notifications;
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

public class NotificationTests
{
    private static object Booking(int night, string room = "R7") => new
    {
        guestName = "Queue lab",
        guestEmail = "queue@example.test",
        room,
        checkIn = $"2026-12-{night:00}",
        checkOut = $"2026-12-{night + 1:00}"
    };

    [Fact]
    public async Task Booking_answers_while_sender_is_blocked_and_conflict_adds_no_job()
    {
        using var mail = new GatedSender();
        await using var queue = new QueuedNotificationSender(mail);
        await using var app = await Start(queue);
        using var client = app.GetTestClient();
        // The sender cannot finish until the test releases it: no timing-based speed assertion.
        var response = await client.PostAsJsonAsync("/reservations", Booking(1)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await mail.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new(1, 0, 0, 0), queue.Counts());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/reservations", Booking(1))).StatusCode);
        Assert.Equal(1, queue.Counts().Accepted);
        mail.Release();
        await queue.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new(1, 0, 1, 0), queue.Counts());
    }

    [Fact]
    public async Task Full_queue_refuses_emails_not_bookings_and_stats_preserves_cache_counters()
    {
        using var mail = new GatedSender();
        await using var queue = new QueuedNotificationSender(mail, capacity: 10);
        await using var app = await Start(queue);
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/reservations", Booking(1))).StatusCode);
        await mail.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var i = 1; i < 30; i++)
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/reservations",
                Booking(1 + i / 2, i % 2 == 0 ? "R7" : "R8"))).StatusCode);
        using var stats = JsonDocument.Parse(await client.GetStringAsync("/stats"));
        var body = stats.RootElement;
        Assert.Equal(11, body.GetProperty("notificationsAccepted").GetInt64());
        Assert.Equal(19, body.GetProperty("notificationsRejected").GetInt64());
        Assert.Equal(10, body.GetProperty("notificationsQueued").GetInt32());
        Assert.Equal(0, body.GetProperty("notificationsCompleted").GetInt64());
        foreach (var name in new[] { "searches", "databaseQueries", "cacheHits", "cacheMisses" })
            Assert.Equal(0, body.GetProperty(name).GetInt64());
        mail.Release();
        await queue.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new(11, 19, 11, 0), queue.Counts());
    }

    [Fact]
    public async Task Shutdown_drains_inflight_work_rejects_new_offers_and_failed_send_does_not_kill_worker()
    {
        using var mail = new GatedSender();
        await using (var queue = new QueuedNotificationSender(mail, capacity: 2))
        {
            queue.SendConfirmation(Job);
            await mail.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queue.SendConfirmation(Job);
            var close = queue.CloseAsync();
            Assert.False(close.IsCompleted); // A removed/in-flight job is still owed.
            queue.SendConfirmation(Job);
            Assert.Equal(1, queue.Counts().Rejected);
            mail.Release();
            await close.WaitAsync(TimeSpan.FromSeconds(5));
            await queue.CloseAsync(); // Idempotent.
            Assert.Equal(new(2, 1, 2, 0), queue.Counts());
        }
        await using (var queue = new QueuedNotificationSender(new ThrowOnceSender(), capacity: 2))
        {
            queue.SendConfirmation(Job);
            queue.SendConfirmation(Job);
            await queue.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new(2, 0, 1, 0), queue.Counts()); // Failure remains visible, no fake completion.
        }
        using var abandonedMail = new GatedSender();
        await using (var queue = new QueuedNotificationSender(abandonedMail, capacity: 2))
        {
            queue.SendConfirmation(Job);
            await abandonedMail.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queue.SendConfirmation(Job);
            queue.SendConfirmation(Job);
            var close = queue.CloseAsync(drain: false);
            abandonedMail.Release();
            await close.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new(3, 0, 1, 2), queue.Counts()); // Deliberately abandoned, not delivered.
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => new QueuedNotificationSender(new EmailNotificationSender(), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new QueuedNotificationSender(new EmailNotificationSender(), workers: 0));
    }

    private static Confirmation Job => new("R101", "queue@example.test", "R7", new(2026, 12, 1), new(2026, 12, 2));
    private sealed class GatedSender : INotificationSender, IDisposable
    {
        private readonly ManualResetEventSlim release = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void SendConfirmation(Confirmation job)
        {
            Started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Test gate was not released");
        }
        public void Release() => release.Set();
        public void Dispose()
        {
            release.Set();
            release.Dispose();
        }
    }
    private sealed class ThrowOnceSender : INotificationSender
    {
        private int calls;
        public void SendConfirmation(Confirmation job)
        {
            if (Interlocked.Increment(ref calls) == 1)
                throw new InvalidOperationException("Simulated mail failure");
        }
    }
    private static async Task<WebApplication> Start(QueuedNotificationSender queue)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        Room[] rooms = [new("R7", "Standard"), new("R8", "Deluxe")];
        var store = new InMemoryReservationStore();
        var keys = new InMemoryIdempotencyStore();
        IResult Work(Func<BookingService, IIdempotencyStore, IResult> action) => action(new(new InMemoryRoomCatalog(rooms), store, queue), keys);
        HotelApi.Map(app, rooms, Work, new(), notificationCounts: queue.Counts);
        await app.StartAsync();
        return app;
    }
}
