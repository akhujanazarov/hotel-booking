using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

var root = Directory.GetCurrentDirectory();
var observations = new List<string>();
var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
var beforeName = "hotel_p09_before_" + stamp;
var afterName = "hotel_p09_after_" + stamp;
string Connection(string database) => $"Host=localhost;Port={Environment.GetEnvironmentVariable("HOTEL_DB_PORT") ?? "5432"};Database={database};Username=hotel;Password=hotel";
async Task<NpgsqlConnection> Open(string database) { var c = new NpgsqlConnection(Connection(database)); await c.OpenAsync(); return c; }
async Task<int> Execute(NpgsqlConnection c, string sql, NpgsqlTransaction? tx = null)
{ await using var cmd = new NpgsqlCommand(sql, c, tx); return await cmd.ExecuteNonQueryAsync(); }
async Task<long> Number(NpgsqlConnection c, string sql, NpgsqlTransaction? tx = null)
{ await using var cmd = new NpgsqlCommand(sql, c, tx); return Convert.ToInt64(await cmd.ExecuteScalarAsync()); }
void Check(bool value, string message) { if (!value) throw new Exception(message); observations.Add("- PASS " + message); Console.WriteLine("PASS " + message); }
const string overlap = "room='R7' AND status='Confirmed' AND check_in < DATE '2026-11-14' AND DATE '2026-11-12' < check_out";
string Insert(string id, string room, string start, string end, string status = "Confirmed") =>
 $"INSERT INTO reservations VALUES ('{id}','Lab','lab@example.test','{room}','{start}','{end}','{status}')";

await using (var admin = await Open("postgres"))
{
    await Execute(admin, $"CREATE DATABASE {beforeName}");
    await Execute(admin, $"CREATE DATABASE {afterName}");
}
var schema = await File.ReadAllTextAsync("db/init.sql");
var unprotected = schema[..schema.IndexOf("ALTER TABLE reservations ADD CONSTRAINT", StringComparison.Ordinal)];
await using (var db = await Open(beforeName)) await Execute(db, unprotected);
await using (var db = await Open(afterName)) await Execute(db, schema);

async Task<Process> Start(string database, int port)
{
    var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
    info.ArgumentList.Add(Path.Combine(root, "bin/Debug/net10.0/hotel-booking.dll"));
    info.Environment["HOTEL_DB_CONNECTION"] = Connection(database);
    info.Environment["HOTEL_PORT"] = port.ToString();
    info.Environment["HOTEL_URL"] = $"http://localhost:{port}";
    info.Environment["HOTEL_SLOW_STEP"] = "2000";
    info.Environment["HOTEL_CACHE"] = "0";
    info.Environment["Logging__LogLevel__Default"] = "Critical";
    var process = Process.Start(info)!;
    _ = process.StandardOutput.ReadToEndAsync(); _ = process.StandardError.ReadToEndAsync();
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
    for (var i=0;i<150;i++)
    {
        if (process.HasExited) throw new Exception("API startup failed");
        try
        {
            if ((await client.GetAsync($"http://localhost:{port}/stats")).IsSuccessStatusCode)
            {
                // Warm the booking handler/EF queries before measuring overlapping requests.
                using var warm = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                var day = port == 5089 ? "01" : "03";
                var checkout = port == 5089 ? "02" : "04";
                var response = await warm.PostAsJsonAsync($"http://localhost:{port}/reservations", new
                    { guestName="Warmup",guestEmail="warmup@example.test",room="R8",checkIn=$"2040-01-{day}",checkOut=$"2040-01-{checkout}" });
                response.EnsureSuccessStatusCode();
                return process;
            }
        }
        catch (HttpRequestException) { } catch (TaskCanceledException) { }
        await Task.Delay(100);
    }
    process.Kill(); throw new Exception("API startup timeout");
}
async Task Race(string database, int firstPort, int secondPort, string start, string end, int[] expected, string label)
{
    using var a = new HttpClient { BaseAddress = new($"http://localhost:{firstPort}") };
    using var b = new HttpClient { BaseAddress = new($"http://localhost:{secondPort}") };
    object Booking(string name) => new { guestName=name, guestEmail=name+"@example.test",room="R7",checkIn=start,checkOut=end };
    // A database barrier makes the interleaving deterministic: SELECTs can run, but
    // neither INSERT can proceed until both sessions have passed their pre-check.
    await using var gate = await Open(database);
    await using var gateTx = await gate.BeginTransactionAsync();
    await Execute(gate, "LOCK TABLE reservations IN SHARE MODE", gateTx);
    var maya = a.PostAsJsonAsync("/reservations",Booking("Maya"));
    var omar = b.PostAsJsonAsync("/reservations",Booking("Omar"));
    await using var observer = await Open(database);
    long waiting = 0;
    for(var i=0;i<200;i++)
    {
        waiting = await Number(observer,"SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() AND wait_event_type='Lock'");
        if(waiting>=2) break;
        await Task.Delay(100);
    }
    await gateTx.CommitAsync();
    Check(waiting>=2, label + ": both INSERT sessions reached the database barrier after their pre-checks");
    var both = await Task.WhenAll(maya, omar);
    var codes = both.Select(r=>(int)r.StatusCode).Order().ToArray();
    var bodies = await Task.WhenAll(both.Select(r=>r.Content.ReadAsStringAsync()));
    Check(codes.SequenceEqual(expected), label + $": HTTP {string.Join('/', codes)}; {string.Join(" | ", bodies)}");
    await using var db = await Open(database);
    var count = await Number(db,$"SELECT count(*) FROM reservations WHERE room='R7' AND status='Confirmed' AND check_in < DATE '{end}' AND DATE '{start}' < check_out");
    Check(count == expected.Count(c=>c==201), label + $": {count} Confirmed row(s)");
    observations.Add("  Responses: `"+string.Join(" | ",bodies)+"`");
}
foreach (var scenario in new[]{(beforeName,false),(afterName,true)})
{
    using var a = await Start(scenario.Item1,5089);
    Process? b=null;
    try
    {
        var expected = scenario.Item2 ? new[]{201,409} : new[]{201,201};
        await Race(scenario.Item1,5089,5089,"2026-11-12","2026-11-14",expected,scenario.Item2?"Constraint, one instance":"Before constraint, one instance");
        b = await Start(scenario.Item1,5090);
        await Race(scenario.Item1,5089,5090,"2026-12-12","2026-12-14",expected,scenario.Item2?"Constraint, two instances":"Before constraint, two instances");
    }
    finally
    {
        if(!a.HasExited){a.Kill(true);await a.WaitForExitAsync();}
        if(b is not null){if(!b.HasExited){b.Kill(true);await b.WaitForExitAsync();}b.Dispose();}
    }
}

// Alternative repair 1: a guard-row lock holds across check + insert + commit.
await using(var setup=await Open(beforeName))
    await Execute(setup,"CREATE TABLE room_booking_guard(room text PRIMARY KEY, version integer NOT NULL DEFAULT 0); INSERT INTO room_booking_guard(room) VALUES ('R7'),('R8')");
double waitMs;
await using(var a=await Open(beforeName))
await using(var b=await Open(beforeName))
{
    await using var ta=await a.BeginTransactionAsync();await using var tb=await b.BeginTransactionAsync();
    await Number(a,"SELECT version FROM room_booking_guard WHERE room='R8' FOR UPDATE",ta);
    var watch=Stopwatch.StartNew();
    var waiting=Number(b,"SELECT version FROM room_booking_guard WHERE room='R8' FOR UPDATE",tb);
    await Task.Delay(250);
    Check(!waiting.IsCompleted,"Guard row: second connection waits before first commits");
    await Execute(a,Insert("LOCK1","R8","2030-01-12","2030-01-14"),ta);
    await ta.CommitAsync();await waiting;waitMs=watch.Elapsed.TotalMilliseconds;
    var count=await Number(b,"SELECT count(*) FROM reservations WHERE room='R8' AND status='Confirmed' AND check_in < DATE '2030-01-14' AND DATE '2030-01-12' < check_out",tb);
    Check(count==1,"Guard row: loser re-reads one booking and refuses without inserting");
    await tb.CommitAsync();
}
observations.Add($"- Observed guard-row wait: {waitMs:F2} ms (first transaction deliberately held for at least 250 ms).");
// Alternative repair 2: both read the version, only one claims it, loser restarts the whole decision.
await using(var a=await Open(beforeName))
await using(var b=await Open(beforeName))
{
    await using var ta=await a.BeginTransactionAsync(); await using var tb=await b.BeginTransactionAsync();
    var va=await Number(a,"SELECT version FROM room_booking_guard WHERE room='R8'",ta);
    var vb=await Number(b,"SELECT version FROM room_booking_guard WHERE room='R8'",tb);
    Check(va==vb,"Optimistic: two connections read the same version");
    var claimed=await Execute(b,$"UPDATE room_booking_guard SET version=version+1 WHERE room='R8' AND version={vb}",tb);
    await Execute(b,Insert("OPT1","R8","2030-02-12","2030-02-14"),tb);await tb.CommitAsync();
    var lost=await Execute(a,$"UPDATE room_booking_guard SET version=version+1 WHERE room='R8' AND version={va}",ta);
    Check(claimed==1 && lost==0,"Optimistic: winner UPDATE 1; loser UPDATE 0, then rollback");
    await ta.RollbackAsync();
    var retry=await Number(a,"SELECT count(*) FROM reservations WHERE room='R8' AND status='Confirmed' AND check_in < DATE '2030-02-14' AND DATE '2030-02-12' < check_out");
    Check(retry==1,"Optimistic: one full retry sees the conflict and refuses");
}
await using(var db=await Open(afterName))
{
    try { await Execute(db,Insert("DIRECT","R7","2026-11-13","2026-11-15")); throw new Exception("Direct SQL bypassed constraint"); }
    catch(PostgresException ex) when(ex.SqlState=="23P01" && ex.ConstraintName=="reservations_no_overlap")
    { Check(true,"Direct SQL without precheck rejected with 23P01 / reservations_no_overlap"); }
    await Execute(db,Insert("ADJACENT","R7","2026-11-14","2026-11-16"));
    await Execute(db,Insert("CANCELLED","R7","2026-11-12","2026-11-14","Cancelled"));
    await Execute(db,Insert("OTHERROOM","R8","2026-11-12","2026-11-14"));
    try { await Execute(db,"UPDATE reservations SET status='Confirmed' WHERE id='CANCELLED'"); throw new Exception("Overlapping UPDATE succeeded"); }
    catch(PostgresException ex) when(ex.SqlState=="23P01" && ex.ConstraintName=="reservations_no_overlap")
    { Check(true,"Direct UPDATE from Cancelled to overlapping Confirmed is also rejected"); }
    Check(await Number(db,$"SELECT count(*) FROM reservations WHERE {overlap}")==1,"Adjacent stay, Cancelled overlap and another room allowed; original room still has one booking");
    try { await Execute(db,Insert("BADDATE","R8","2026-11-15","2026-11-15")); throw new Exception("Invalid dates saved"); }
    catch(PostgresException ex) when(ex.SqlState=="23514") { Check(true,"Database still rejects invalid dates with 23514, not an overlap error"); }
    // Verify cancellation releases the protected range.
    await Execute(db,$"UPDATE reservations SET status='Cancelled' WHERE {overlap}");
    await Execute(db,Insert("REBOOK","R7","2026-11-12","2026-11-14"));
    Check(await Number(db,$"SELECT count(*) FROM reservations WHERE {overlap}")==1,"Database cancellation releases nights for rebooking");
    // Existing-data migration is safe to reapply and advances above sparse IDs.
    await Execute(db,Insert("R900","R8","2031-01-12","2031-01-14"));
    await Execute(db,await File.ReadAllTextAsync("db/migrations/009-booking-concurrency.sql"));
    Check(await Number(db,"SELECT nextval('reservation_ids')")>=901,"Migration preserves data and advances sequence above max existing ID");
}
var text="# P09 observed interleavings and repairs\n\nObserved against real PostgreSQL, with fresh dedicated databases `"+beforeName+"` and `"+afterName+"`. Normal hotel database untouched by this tool. The same final application binary is used before/after; the before schema omits the exclusion constraint only. HOTEL_SLOW_STEP=2000 exposes the pre-check gap. A temporary SHARE table lock permits both pre-checks but holds their INSERTs; pg_stat_activity confirms both sessions are waiting before the barrier is released. The barrier is used only by this verification tool, not by the application.\n\n"+string.Join("\n",observations)+"\n\n## Interleaving\n\n1. Maya checks: no overlap.\n2. Omar checks before Maya saves: no overlap.\n3. Each obtains a distinct sequence ID.\n4. Before the constraint both INSERTs commit; after it, only one commits.\n5. The rejected insert becomes Unavailable/409; no confirmation is sent for it.\n\n## Four repairs\n\n| Repair | Scope | Observed cost / limitation |\n|---|---|---|\n| In-process lock around check/save | One process | Unit tests preserve one booking; separate processes have separate locks, so cannot protect the shared database |\n| Guard row FOR UPDATE | Cooperating database transactions | Measured wait above; all writers must remember the guard and recheck after acquiring it |\n| Optimistic guard version | Cooperating transactions | UPDATE 1 vs UPDATE 0; loser rolls back and re-reads once; real contention can still wait on PostgreSQL row locks |\n| Exclusion constraint | Every table writer | Same HTTP requests: 201/409 across one or two instances; direct SQL rejected with 23P01 |\n\nTimings are measured for this local, deliberately scheduled experiment, not production latency. The optimistic schedule has no competing in-flight UPDATE lock; optimistic concurrency does not mean that PostgreSQL never takes locks.\n";
await File.WriteAllTextAsync("docs/interleaving.md",text);
Console.WriteLine($"P09 live checks passed; evidence: docs/interleaving.md; databases: {beforeName}, {afterName}");
