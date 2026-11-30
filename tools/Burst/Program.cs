using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

// Use fresh dates or a dedicated empty lab database. Never clears existing reservations.
var url = args.ElementAtOrDefault(0) ?? "http://localhost:5080";
var start = DateOnly.Parse(args.ElementAtOrDefault(1) ?? "2026-12-01");
using var client = new HttpClient { BaseAddress = new(url), Timeout = TimeSpan.FromMinutes(2) };
var accepted = 0; var rejected = 0; double slowest = 0;
var timer = Stopwatch.StartNew();
for (var i = 0; i < 30; i++)
{
    var day = start.AddDays(i / 2);
    var one = Stopwatch.StartNew();
    using var response = await client.PostAsJsonAsync("/reservations", new
    {
        guestName = $"Guest{i}", guestEmail = $"guest{i}@example.test", room = i % 2 == 0 ? "R7" : "R8",
        checkIn = day.ToString("yyyy-MM-dd"), checkOut = day.AddDays(1).ToString("yyyy-MM-dd")
    });
    slowest = Math.Max(slowest, one.Elapsed.TotalMilliseconds);
    if (response.StatusCode == HttpStatusCode.Created) accepted++; else rejected++;
}
var result = new { bookingsAccepted = accepted, bookingsRejected = rejected,
    slowestMilliseconds = slowest, totalSeconds = timer.Elapsed.TotalSeconds,
    stats = await client.GetFromJsonAsync<JsonElement>("/stats") };
Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
return rejected == 0 ? 0 : 1;
