using HotelBooking.Api;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using Npgsql;
using HotelBooking.Rooms;
using HotelBooking.Rooms.Internal;
using HotelBooking.Reservations;
using HotelBooking.Reservations.Internal;
using HotelBooking.Notifications.Internal;
using HotelBooking.Payments.Internal;
using HotelBooking.Notifications;
using System.Globalization;
// P07/P08: the web composition root. Demo modes continue to use in-memory adapters.
if (!args.Any(a => a is "--demo" or "--race" or "--verify"))
{
    // The artificial blocking delay must not serialize the lab's HTTP requests through
    // thread-pool starvation; otherwise the race can be hidden rather than repaired.
    if (int.TryParse(Environment.GetEnvironmentVariable("HOTEL_SLOW_STEP"), out var labDelay) && labDelay > 0)
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, 16), io);
    }
    var builder = WebApplication.CreateBuilder(args);
    var connection = Environment.GetEnvironmentVariable("HOTEL_DB_CONNECTION")
        ?? $"Host=localhost;Port={Environment.GetEnvironmentVariable("HOTEL_DB_PORT") ?? "5432"};Database=hotel;Username=hotel;Password=hotel";
    builder.Services.AddDbContextFactory<RoomsDb>(o => o.UseNpgsql(connection));
    builder.Services.AddDbContextFactory<ReservationsDb>(o => o.UseNpgsql(connection));
    var app = builder.Build();
    var catalog = new PostgresRoomCatalog(app.Services.GetRequiredService<IDbContextFactory<RoomsDb>>());
    var apiRooms = catalog.All();
    var databases = app.Services.GetRequiredService<IDbContextFactory<ReservationsDb>>();
    var emailSeconds = double.Parse(Environment.GetEnvironmentVariable("HOTEL_EMAIL_SECONDS") ?? "0", CultureInfo.InvariantCulture);
    if (!double.IsFinite(emailSeconds) || emailSeconds is < 0 or > 60)
        throw new ArgumentOutOfRangeException("HOTEL_EMAIL_SECONDS", "Use a finite value from 0 to 60 seconds.");
    var emailSender = new EmailNotificationSender(emailSeconds);
    var stats = new Stats();
    ConnectionMultiplexer? redis = null;
    AvailabilityCache? cache = null;
    if (Environment.GetEnvironmentVariable("HOTEL_CACHE") != "0")
    {
        redis = ConnectionMultiplexer.Connect(Environment.GetEnvironmentVariable("HOTEL_REDIS_CONNECTION")
            ?? $"localhost:{Environment.GetEnvironmentVariable("HOTEL_REDIS_PORT") ?? "6379"}");
        cache = new(new RedisKeyValueStore(redis.GetDatabase()));
    }
    // The sync mode exists only to reproduce the before measurement with the same binary.
    await using var notifications = new QueuedNotificationSender(emailSender,
        int.Parse(Environment.GetEnvironmentVariable("HOTEL_QUEUE_CAPACITY") ?? "10"),
        int.Parse(Environment.GetEnvironmentVariable("HOTEL_WORKERS") ?? "1"));
    INotificationSender sender = Environment.GetEnvironmentVariable("HOTEL_NOTIFICATIONS") == "sync"
        ? emailSender : notifications;
    IResult Work(Func<BookingService, IIdempotencyStore, IResult> action)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var db = databases.CreateDbContext();
            using var transaction = db.Database.BeginTransaction();
            try
            {
                var pg = new PostgresReservationStore(db, apiRooms);
                var counted = new CountingReservationStore(pg, stats);
                var delay = int.TryParse(Environment.GetEnvironmentVariable("HOTEL_SLOW_STEP"), out var ms) ? Math.Clamp(ms, 0, 10000) : 0;
                var result = action(new BookingService(new InMemoryRoomCatalog(apiRooms), counted, sender, delay),
                    new PostgresIdempotencyStore(db));
                pg.SaveChanges();
                transaction.Commit();
                return result;
            }
            catch (Exception error) when (attempt < 2 && IsDeadlock(error))
            {
                // 40P01 guarantees this transaction was aborted. Repeat the WHOLE decision
                // with a fresh context; the failed INSERT never reached notification sending.
                // Do not retry network/commit uncertainty or classify deadlock as Unavailable.
                Thread.Sleep(25 * (attempt + 1));
            }
        }
    }
    static bool IsDeadlock(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (current is PostgresException { SqlState: "40P01" })
                return true;
        return false;
    }
    var replicaConnection = Environment.GetEnvironmentVariable("HOTEL_REPLICA_CONNECTION")
        ?? $"Host=localhost;Port={Environment.GetEnvironmentVariable("HOTEL_REPLICA_PORT") ?? "5433"};Database=hotel;Username=hotel;Password=hotel;Timeout=2;Command Timeout=2";
    var replicaOptions = new DbContextOptionsBuilder<ReservationsDb>().UseNpgsql(replicaConnection).Options;
    IResult ReadReplica(Func<BookingService, IIdempotencyStore, IResult> action)
    {
        using var db = new ReservationsDb(replicaOptions);
        var store = new CountingReservationStore(new PostgresReservationStore(db, apiRooms), stats);
        return action(new BookingService(new InMemoryRoomCatalog(apiRooms), store, sender), new PostgresIdempotencyStore(db));
    }
    HotelApi.Map(app, apiRooms, Work, stats, cache,
        invalidateOnChange: Environment.GetEnvironmentVariable("HOTEL_INVALIDATE") != "0",
        notificationCounts: notifications.Counts, replicaWork: ReadReplica);
    var port = Environment.GetEnvironmentVariable("HOTEL_PORT") ?? "5080";
    // Local measurement harness only: a graceful stop without a platform-specific console signal.
    // No HTTP shutdown endpoint is exposed.
    if (args.Contains("--stop-on-stdin"))
        _ = Task.Run(() => { if (Console.ReadLine() == "stop") app.Lifetime.StopApplication(); });
    try
    {
        await app.RunAsync(Environment.GetEnvironmentVariable("HOTEL_URL") ?? $"http://localhost:{port}");
    }
    finally
    {
        // RunAsync has stopped accepting HTTP work and waited for active requests first.
        Console.WriteLine("Draining the notification queue...");
        await notifications.CloseAsync();
        Console.WriteLine($"Notification worker stopped. {notifications.Counts()}");
        redis?.Dispose();
    }
    return;
}
// P06: only the composition root names implementations from other modules.
_ = new SimulatedPaymentService();
var r7 = new Room("R7", "Standard");
var r8 = new Room("R8", "Deluxe");
var maya = new Guest("Maya", "maya@example.com");
var omar = new Guest("Omar", "omar@example.com");
var nora = new Guest("Nora", "nora@example.com");
var store = new InMemoryReservationStore();
var email = new EmailNotificationSender();
var service = new BookingService(new InMemoryRoomCatalog([r7, r8]), store, email, args.Contains("--race") ? 500 : 0);
if (args.Contains("--race"))
{
    Console.WriteLine("Maya and Omar both book R7 for 12-14 Nov at the same moment...");
    var first = Task.Run(() => service.Reserve(maya, r7, Nov(12, 14)));
    await Task.Delay(100);
    var second = Task.Run(() => service.Reserve(omar, r7, Nov(12, 14)));
    await Task.WhenAll(first, second);
    Console.WriteLine($"Maya: {first.Result}");
    Console.WriteLine($"Omar: {second.Result}");
    var count = store.CountConfirmed(r7, Nov(12, 14));
    Console.WriteLine($"Confirmed reservations for R7 on 12-14 Nov: {count}");
    Console.WriteLine(count > 1 ? "Double booking! Both requests checked before either one saved." : "Only one guest has R7.");
}
else
{
    Console.WriteLine($"Free rooms 12-14 Nov: {Names(service.FindFreeRooms(Nov(12, 14)))}");
    Console.WriteLine($"Maya books R7 12-14 Nov: {service.Reserve(maya, r7, Nov(12, 14))}");
    Console.WriteLine($"Omar books R7 13-15 Nov: {service.Reserve(omar, r7, Nov(13, 15))}");
    Console.WriteLine($"Nora books R7 14-16 Nov: {service.Reserve(nora, r7, Nov(14, 16))}");
    Console.WriteLine($"Omar books R8 15-15 Nov: {service.Reserve(omar, r8, Nov(15, 15))}");
    Console.WriteLine($"Free rooms 12-14 Nov: {Names(service.FindFreeRooms(Nov(12, 14)))}");
    Console.WriteLine($"Maya cancels R101: {service.Cancel("R101")}");
    Console.WriteLine($"Free rooms 12-14 Nov: {Names(service.FindFreeRooms(Nov(12, 14)))}");
    Console.WriteLine($"Confirmation emails sent: {email.Sent}");
}
if (args.Contains("--verify"))
{
    static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
        Console.Error.WriteLine($"PASS: {message}");
    }
    var proofStore = new InMemoryReservationStore();
    var proofEmail = new EmailNotificationSender();
    var proofService = new BookingService(new InMemoryRoomCatalog([r7, r8]), proofStore, proofEmail);
    proofService.Reserve(maya, r7, Nov(12, 14));
    var found = proofStore.Find("R101");
    Check(found is not null && found.Guest == maya && found.Room == r7 && found.Stay == Nov(12, 14) && found.Status == ReservationStatus.Confirmed, "R5: R101 -> Maya, R7, 12-14 November, Confirmed");
    Check(proofStore.Find("missing") is null, "Unknown id returns null");
    Check(proofService.Cancel("R101") && proofStore.Find("R101")!.Status == ReservationStatus.Cancelled, "R4: cancellation retains the record as Cancelled");
    Check(!proofService.Cancel("R101") && !proofService.Cancel("missing"), "Repeated or unknown cancellation returns False");
    Check(proofService.Reserve(omar, r8, Nov(16, 15)).Outcome == "InvalidDates", "R3: reversed dates refused");
    proofService.Reserve(maya, r8, Nov(20, 22));
    Check(proofService.Reserve(omar, r8, Nov(21, 23)).Outcome == "Unavailable", "R3: R8 shared night 21 refused");
    Check(proofService.Reserve(nora, r8, Nov(22, 24)).Outcome == "Accepted", "R3: R8 adjacent stay accepted");
}
static DateRange Nov(int start, int end) => new(new(2026, 11, start), new(2026, 11, end));
static string Names(IReadOnlyList<Room> rooms) => string.Join(", ", rooms.Select(r => r.Number));

