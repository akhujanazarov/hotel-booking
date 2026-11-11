using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

var address = args.ElementAtOrDefault(0) ?? "http://localhost:5080";
var count = int.Parse(args.ElementAtOrDefault(1) ?? "1000");
if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
using var http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(30) };
async Task<Dictionary<string, long>> Stats() =>
    await http.GetFromJsonAsync<Dictionary<string, long>>("/stats") ?? throw new InvalidOperationException("No stats");
var before = await Stats();
var elapsed = new List<double>();
var total = Stopwatch.StartNew();
for (var i = 0; i < count; i++)
{
    var request = Stopwatch.StartNew();
    using var response = await http.GetAsync("/rooms/availability?checkIn=2026-11-12&checkOut=2026-11-14");
    response.EnsureSuccessStatusCode();
    await response.Content.ReadAsByteArrayAsync();
    elapsed.Add(request.Elapsed.TotalMilliseconds);
}
total.Stop();
var after = await Stats();
elapsed.Sort();
Console.WriteLine(JsonSerializer.Serialize(new
{
    count, averageMs = elapsed.Average(), p95Ms = elapsed[(int)Math.Ceiling(count * .95) - 1],
    totalMs = total.Elapsed.TotalMilliseconds,
    statsDifference = after.ToDictionary(p => p.Key, p => p.Value - before.GetValueOrDefault(p.Key))
}, new JsonSerializerOptions { WriteIndented = true }));
