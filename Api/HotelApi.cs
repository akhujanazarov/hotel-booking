using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using HotelBooking.Reservations;
using HotelBooking.Rooms;
using HotelBooking.Notifications;

namespace HotelBooking.Api;

public delegate IResult UnitOfWork(Func<BookingService, IIdempotencyStore, IResult> work);

public static class HotelApi
{
    private static readonly ConcurrentDictionary<string, object> KeyGates = new(StringComparer.Ordinal);
    private static readonly string[] Fields = ["guestName", "guestEmail", "room", "checkIn", "checkOut"];
    private const string BodyDetail = "The body must be JSON with guestName, guestEmail, room, checkIn and checkOut.";
    private const string DateDetail = "checkIn and checkOut must be dates such as 2026-11-12.";
    private static IResult Problem(int status, string title, string detail) =>
        Results.Json(new
        {
            title,
            status,
            detail
        }, contentType: "application/problem+json", statusCode: status);
    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    public static void Map(WebApplication app, IReadOnlyList<Room> rooms, UnitOfWork unitOfWork,
        Stats stats, AvailabilityCache? cache = null, bool invalidateOnChange = true,
        Func<NotificationCounts>? notificationCounts = null, UnitOfWork? replicaWork = null)
    {
        IResult Read(HttpContext context, Func<BookingService, IIdempotencyStore, IResult> action)
        {
            var recent = long.TryParse(context.Request.Cookies["hotel-wrote-at"], out var written)
                && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - written is >= 0 and < 5000;
            if (!recent && replicaWork is not null)
            {
                try
                {
                    var answer = replicaWork(action);
                    context.Response.Headers["Hotel-Read-From"] = "replica";
                    return answer;
                }
                catch (Npgsql.NpgsqlException) { }
                catch (System.Net.Sockets.SocketException) { }
            }
            context.Response.Headers["Hotel-Read-From"] = "primary";
            return unitOfWork(action);
        }
        static void MarkWrite(HttpContext context) => context.Response.Cookies.Append("hotel-wrote-at",
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromSeconds(5), Secure = context.Request.IsHttps });
        app.MapGet("/openapi.yaml", () => Results.Text(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "openapi.yaml")), "application/yaml"));
        app.MapGet("/stats", () => Results.Json(stats.Answer(notificationCounts?.Invoke())));
        app.MapGet("/rooms/availability", (HttpContext context, string? checkIn, string? checkOut, string? limit, string? after) =>
        {
            if (ParseDate(checkIn) is not { } start || ParseDate(checkOut) is not { } end)
                return Problem(400, "InvalidDates", DateDetail);
            var stay = new DateRange(start, end);
            if (!stay.IsValid())
                return Problem(400, "InvalidDates", "checkOut must be after checkIn.");
            limit ??= "20";
            if (!Regex.IsMatch(limit, @"^[0-9]{1,3}\z") || !int.TryParse(limit, out var size) || size is < 1 or > 100)
                return Problem(400, "InvalidRequest", "limit must be a whole number from 1 to 100.");
            stats.AddSearch();
            var key = cache?.Key(start, end);
            var cached = key is null ? null : cache!.Get(key);
            IResult Page(IEnumerable<Room> available)
            {
                var rest = available.Where(r => string.CompareOrdinal(r.Number, after ?? "") > 0)
                    .OrderBy(r => r.Number, StringComparer.Ordinal).ToArray();
                var page = rest.Take(size).ToArray();
                return Results.Json(new
                {
                    checkIn,
                    checkOut,
                    rooms = page.Select(r => new { number = r.Number, type = r.Type }),
                    next = rest.Length > page.Length ? page[^1].Number : null
                });
            }
            if (cached is not null)
            {
                stats.AddHit();
                var numbers = cached.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                return Page(rooms.Where(r => numbers.Contains(r.Number)));
            }
            if (cache is not null)
                stats.AddMiss();
            using var measurement = stats.MeasureSearch();
            return Read(context, (service, _) =>
            {
                var available = service.FindFreeRooms(stay);
                if (key is not null)
                    cache!.Set(key, string.Join(',', available.Select(r => r.Number)));
                return Page(available);
            });
        });
        app.MapPost("/reservations", async (HttpContext context, HttpRequest request) =>
        {
            if (!request.HasJsonContentType())
                return Problem(400, "InvalidRequest", BodyDetail);
            JsonDocument document;
            try
            {
                document = await JsonDocument.ParseAsync(request.Body);
            }
            catch (JsonException) { return Problem(400, "InvalidRequest", BodyDetail); }
            using (document)
            {
                var body = document.RootElement;
                string? Text(string field) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(field, out var value)
                    && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;
                if (Fields.Any(f => Text(f) is null))
                    return Problem(400, "InvalidRequest", BodyDetail);
                if (ParseDate(Text("checkIn")) is not { } start || ParseDate(Text("checkOut")) is not { } end)
                    return Problem(400, "InvalidDates", DateDetail);
                if (rooms.FirstOrDefault(r => r.Number == Text("room")) is not { } room)
                    return Problem(400, "UnknownRoom", $"There is no room {Text("room")}.");
                var key = request.Headers["Idempotency-Key"].FirstOrDefault();
                if (key is not null && string.IsNullOrWhiteSpace(key))
                    return Problem(400, "InvalidRequest", "Idempotency-Key must not be empty.");
                if (key is { Length: > 200 })
                    return Problem(400, "InvalidRequest", "Idempotency-Key must be at most 200 characters.");
                var hash = Hash($"{Text("guestName")}\n{Text("guestEmail")}\n{room.Number}\n{start:yyyy-MM-dd}\n{end:yyyy-MM-dd}");
                IResult Process(BookingService service, IIdempotencyStore keys)
                {
                    if (key is not null && keys.Find(key) is { } existing)
                    {
                        if (existing.RequestHash != hash)
                            return Problem(422, "IdempotencyKeyReuse", "This Idempotency-Key was already used for a different request.");
                        return Results.Json(new
                        {
                            id = existing.ReservationId,
                            status = "Confirmed",
                            notificationFailed = false
                        }, statusCode: 201);
                    }
                    var result = service.Reserve(new(Text("guestName")!, Text("guestEmail")!), room, new(start, end));
                    if (result.Outcome == "Accepted")
                    {
                        if (key is not null)
                            keys.Save(key, new(hash, result.ReservationId!));
                        if (invalidateOnChange)
                            cache?.Invalidate();
                        return Results.Json(new
                        {
                            id = result.ReservationId,
                            status = "Confirmed",
                            notificationFailed = result.NotificationFailed
                        }, statusCode: 201);
                    }
                    return result.Outcome == "Unavailable"
                        ? Problem(409, "Unavailable", "The room is booked for at least one night of this stay.")
                        : Problem(400, "InvalidDates", "checkOut must be after checkIn.");
                }
                // A key has one owner inside this process. PostgreSQL's primary key remains the
                // cross-instance guard; this gate also makes simultaneous retries deterministic.
                IResult response;
                if (key is null)
                    response = unitOfWork(Process);
                else
                    lock (KeyGates.GetOrAdd(key, _ => new object()))
                        response = unitOfWork(Process);
                if (response is Microsoft.AspNetCore.Http.IStatusCodeHttpResult { StatusCode: 201 })
                    MarkWrite(context);
                return response;
            }
        });
        app.MapGet("/reservations/{id}", (HttpContext context, string id) => Read(context, (service, _) =>
        {
            var reservation = service.FindReservation(id);
            return reservation is null ? Problem(404, "NotFound", $"There is no reservation {id}.") : Results.Json(reservation);
        }));
        app.MapDelete("/reservations/{id}", (HttpContext context, string id) =>
        {
            var changed = false;
            var response = unitOfWork((service, _) =>
            {
                changed = service.Cancel(id);
                return changed ? Results.NoContent() : Problem(404, "NotFound", $"There is no confirmed reservation {id}.");
            });
            // The unit of work flushes cancellation to PostgreSQL before invalidation.
            if (changed && invalidateOnChange)
                cache?.Invalidate();
            if (changed)
                MarkWrite(context);
            return response;
        });
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
}
