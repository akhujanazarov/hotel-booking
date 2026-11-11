using System.Net.Http.Json;

var firstUrl = args.ElementAtOrDefault(0) ?? "http://localhost:5080";
var secondUrl = args.ElementAtOrDefault(1) ?? firstUrl;
using var first = new HttpClient { BaseAddress = new(firstUrl) };
using var second = new HttpClient { BaseAddress = new(secondUrl) };
object Booking(string name) => new { guestName = name, guestEmail = name.ToLowerInvariant() + "@example.test",
    room = "R7", checkIn = "2026-11-12", checkOut = "2026-11-14" };
var a = first.PostAsJsonAsync("/reservations", Booking("Maya"));
var b = second.PostAsJsonAsync("/reservations", Booking("Omar"));
var responses = await Task.WhenAll(a, b);
for (var i = 0; i < responses.Length; i++)
    Console.WriteLine($"{(i == 0 ? "Maya" : "Omar")}: {(int)responses[i].StatusCode} {await responses[i].Content.ReadAsStringAsync()}");
