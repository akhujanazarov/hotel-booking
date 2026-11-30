using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

// Creates a fresh lab DB, never resets or deletes existing bookings or databases.
var root = Directory.GetCurrentDirectory();
var database = "hotel_p10_" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
var connection = new NpgsqlConnectionStringBuilder
{
    Host = "localhost", Port = int.Parse(Environment.GetEnvironmentVariable("HOTEL_DB_PORT") ?? "5432"),
    Database = "postgres", Username = "hotel", Password = "hotel"
};
await using (var admin = new NpgsqlConnection(connection.ConnectionString))
{
    await admin.OpenAsync();
    await using var command = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
    await command.ExecuteNonQueryAsync();
}
connection.Database = database;
await using var db = new NpgsqlConnection(connection.ConnectionString);
await db.OpenAsync();
await using (var init = new NpgsqlCommand(await File.ReadAllTextAsync("db/init.sql"), db)) await init.ExecuteNonQueryAsync();
var rows = new List<object>();
var trace = new List<string>
{
    "# P10 queue trace", "", $"Observed 2026-11-30 on the local .NET 10 / PostgreSQL server. Dedicated database: `{database}`.",
    "No existing hotel data was reset. Simulated email: 1 second, one worker. Thirty sequential HTTP bookings per run, each for a distinct room/night.",
    "The high-capacity run is **bounded at 10000**, effectively unbounded for this small burst; it is not literally unlimited.", ""
};
void Check(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS " + message); }
async Task<(Process Process, Task<string> Output, Task<string> Error)> Start(string mode, int capacity)
{
    var info = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
    };
    info.ArgumentList.Add(Path.Combine(root, "bin/Debug/net10.0/hotel-booking.dll"));
    info.ArgumentList.Add("--stop-on-stdin");
    info.Environment["HOTEL_DB_CONNECTION"] = connection.ConnectionString;
    info.Environment["HOTEL_URL"] = "http://localhost:5092";
    info.Environment["HOTEL_CACHE"] = "0";
    info.Environment["HOTEL_SLOW_STEP"] = "0";
    info.Environment["HOTEL_EMAIL_SECONDS"] = "1";
    info.Environment["HOTEL_NOTIFICATIONS"] = mode;
    info.Environment["HOTEL_QUEUE_CAPACITY"] = capacity.ToString();
    info.Environment["HOTEL_WORKERS"] = "1";
    info.Environment["Logging__LogLevel__Default"] = "Warning";
    var process = Process.Start(info)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
    for (var i = 0; i < 200; i++)
    {
        if (process.HasExited) throw new Exception("API startup failed: " + await error);
        try { if ((await probe.GetAsync("http://localhost:5092/stats")).IsSuccessStatusCode) return (process, output, error); }
        catch (HttpRequestException) { } catch (TaskCanceledException) { }
        await Task.Delay(100);
    }
    process.Kill(true); throw new TimeoutException("Lab API did not start");
}

foreach (var (label, mode, capacity, start, kill) in new[]
{
    ("Before with synchronous sender", "sync", 10, new DateOnly(2026, 12, 1), false),
    ("High capacity burst", "queue", 10000, new DateOnly(2027, 1, 1), false),
    ("Bounded burst and graceful shutdown", "queue", 10, new DateOnly(2027, 2, 1), false),
    ("Abrupt process loss", "queue", 10, new DateOnly(2027, 3, 1), true)
})
{
    var app = await Start(mode, capacity);
    try
    {
        using var client = new HttpClient { BaseAddress = new("http://localhost:5092"), Timeout = TimeSpan.FromSeconds(15) };
        var accepted = 0; double slowest = 0; var clock = Stopwatch.StartNew();
        for (var i = 0; i < 30; i++)
        {
            var day = start.AddDays(i / 2); var one = Stopwatch.StartNew();
            using var response = await client.PostAsJsonAsync("/reservations", new
            {
                guestName = "P10 lab", guestEmail = "p10@example.test", room = i % 2 == 0 ? "R7" : "R8",
                checkIn = day.ToString("yyyy-MM-dd"), checkOut = day.AddDays(1).ToString("yyyy-MM-dd")
            });
            slowest = Math.Max(slowest, one.Elapsed.TotalMilliseconds);
            if (response.StatusCode == HttpStatusCode.Created) accepted++;
        }
        var seconds = clock.Elapsed.TotalSeconds;
        var stats = await client.GetFromJsonAsync<JsonElement>("/stats");
        long Value(string key) => stats.GetProperty("notifications" + key).GetInt64();
        Check(accepted == 30, label + ": all 30 bookings accepted");
        Check(Value("Queued") <= capacity, label + ": queue stays within capacity");
        if (mode == "queue") Check(Value("Accepted") + Value("Rejected") == 30, label + ": all notification offers accounted for");
        if (mode == "queue" && capacity == 10) Check(Value("Rejected") > 0, label + ": overload refusals counted");
        var result = new { label, mode, capacity, bookingsAccepted = accepted, slowestMilliseconds = slowest, totalSeconds = seconds, stats };
        rows.Add(result);
        trace.Add($"## {label}\n\n```json\n{JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true })}\n```\n");
        if (kill)
        {
            Check(Value("Accepted") > Value("Completed"), "Crash fixture still has unfinished mail");
            app.Process.Kill(entireProcessTree: true); // Only this freshly created lab child.
            await app.Process.WaitForExitAsync();
            trace.Add("The lab-owned child was killed with unfinished notifications. No drain ran. Memory jobs and process counters were lost; PostgreSQL bookings remained.");
        }
        else
        {
            await app.Process.StandardInput.WriteLineAsync("stop");
            await app.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(65));
            Check(app.Process.ExitCode == 0, "Graceful API exit");
            var output = await app.Output;
            Check(output.Contains("Notification worker stopped."), "Shutdown reported drain completion");
            trace.Add("Graceful shutdown output:\n\n```text\n" + output.Trim() + "\n```\n");
        }
        await using var count = new NpgsqlCommand("SELECT count(*) FROM reservations WHERE check_in >= @start AND check_in < @end", db);
        count.Parameters.AddWithValue("start", start); count.Parameters.AddWithValue("end", start.AddDays(15));
        Check(Convert.ToInt64(await count.ExecuteScalarAsync()) == 30, label + ": 30 reservations durable in PostgreSQL");
    }
    finally
    {
        if (!app.Process.HasExited) { app.Process.Kill(true); await app.Process.WaitForExitAsync(); }
        app.Process.Dispose();
    }
}
trace.Add("## Limits and interpretation\n\nQueued excludes in-flight mail. While sends succeed, accepted = completed + queued + in-flight. After a successful drain, accepted = completed and queued = 0. Failed sends remain accepted but not completed; P10 does not retry them. Process-local counters reset on restart.\n\nA 30000 burst exceeds the capacity-10000 queue: at most 10000 waiting jobs plus worker-owned work; excess offers are refused. A truly unbounded variant would continue growing memory. No claim about bytes or energy was measured.\n\nGraceful drain cannot cover a crash, power loss, forced kill or a permanently hung sender. Reservations and notifications are not an atomic pair. A transactional outbox is deferred to P17.\n\nReproduce: `dotnet run --project tools/P10Check/P10Check.csproj`. Each run creates a new database and retains it for inspection. Redis is bypassed in this queue experiment; existing cache tests run separately.");
await File.WriteAllTextAsync("docs/queue-trace.md", string.Join("\n", trace));
await File.WriteAllTextAsync("docs/p10-measurements.json", JsonSerializer.Serialize(new { database, observedDate = "2026-11-30", runs = rows }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("Evidence written to docs/queue-trace.md and docs/p10-measurements.json");
