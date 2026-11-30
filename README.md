# Hotel booking · P10 (.NET 10)

P03–P06 domain and modules, P07 HTTP/PostgreSQL, P08 Redis availability cache, P09 database-enforced booking concurrency, and P10 bounded background confirmations.

## Run

Start Docker Desktop, then run from D:\hotel-booking:

```powershell
docker compose up -d --wait
dotnet run --project hotel-booking.csproj --no-launch-profile
```

The API listens on http://localhost:5080. GET /openapi.yaml serves the contract. Local Docker credentials are hotel/hotel and services bind only to loopback. PostgreSQL data persists in the hotel-data volume. `docker compose down` stops services and retains bookings.

For an existing P08 volume, stop application writers and apply the P09 migration before starting the new API:

```powershell
Get-Content db/migrations/009-booking-concurrency.sql -Raw | docker compose exec -T db psql -U hotel -d hotel -v ON_ERROR_STOP=1
```

It preserves data and fails if historical Confirmed bookings conflict. A new volume gets the constraint and sequence directly from db/init.sql. Do not remove the volume to upgrade.

```powershell
curl.exe "http://localhost:5080/rooms/availability?checkIn=2026-11-12&checkOut=2026-11-14"
curl.exe -X POST -H "Content-Type: application/json" --data "@docs/requests/maya-r7.json" http://localhost:5080/reservations
curl.exe -X DELETE http://localhost:5080/reservations/R101
curl.exe http://localhost:5080/stats
```

POST: 201 Accepted or 409 Unavailable. Invalid dates/body/room: 400 problem details. DELETE: 204, then 404 when repeated. Search supports `limit` (1–100, default 20) and `after` room-number cursor.

## Checks and original console modes

```powershell
dotnet test HotelBooking.Tests/HotelBooking.Tests.csproj -m:1 -p:BuildInParallel=false
dotnet run --project hotel-booking.csproj --no-launch-profile -- --demo
dotnet run --project hotel-booking.csproj --no-launch-profile -- --race
dotnet run --project hotel-booking.csproj --no-launch-profile -- --verify
```

22 xUnit tests: 8 behaviour + 3 architecture + 8 API/cache/concurrency + 3 notification queue tests. TestServer uses in-memory adapters and a fake cache clock; live PostgreSQL observations are separate. Queue tests use a gated sender to verify non-waiting responses, counted overload, in-flight drain, closure and failed-send isolation without relying on timing thresholds. The nine demo lines are retained. The --race mode accepts one booking and refuses the other; historical pre-fix outputs remain in docs/p03-program.cs.txt and docs/p08-race.txt.

If a restricted environment prevents testhost connections, tools/TestRunner invokes the same Fact methods and awaits asynchronous tests:

```powershell
dotnet build tools/TestRunner/TestRunner.csproj -m:1 -p:BuildInParallel=false
dotnet tools/TestRunner/bin/Debug/net10.0/TestRunner.dll
```

## Cache experiment

Cache-aside stores complete available room-number lists for 30 seconds in Redis. POST and persisted DELETE increment availability:version. Pagination is applied afterwards. Booking always checks PostgreSQL, even when a cached search is stale.

For the uncached experiment set `$env:HOTEL_CACHE = "0"` before starting the app; remove the variable or set it to "1" to enable the cache. `HOTEL_INVALIDATE=0` is an explicit teaching mode for stale-result demonstrations; normal execution enables invalidation. /stats counters are process-local and count overlap queries during searches only, not all SQL, writes or booking checks.

```powershell
dotnet run --project tools/Measure/Measure.csproj -- http://localhost:5080 1000
```

It reports average/p95/total time and /stats differences. Query counts are a work proxy, not a power/energy measurement. See docs/cache-experiment.md and docs/measurements.json for observed results.

Observed on 11 November 2026: 17/17 standard xUnit tests and 18 live checks passed. For 1,000 searches, overlap queries fell from 2,000 to 2; average latency went from 7.62 ms to 4.66 ms and p95 from 11.40 ms to 5.64 ms. Restart persistence, deliberately stale search/409 refusal and normal invalidation were verified against real PostgreSQL and Redis. These are local sequential results.

`tools/verify_api.py` reproduces the live sequence using a fresh dedicated PostgreSQL database named in HOTEL_DB_CONNECTION and Redis database 15. Initialize the dedicated database with db/init.sql first. The script does not reset existing data; it expects no existing reservations in that database, starts its own API on port 5088, records evidence, and stops its own processes afterwards. Use a fresh database for each run. The observed run used hotel_p08_checks_20261111. The normal hotel database was not used for verification.

## Configuration

- HOTEL_DB_PORT: PostgreSQL host port (default 5432); Compose uses it too.
- HOTEL_DB_CONNECTION: optional full PostgreSQL connection string, kept outside source control.
- HOTEL_REDIS_PORT: Redis host port (default 6379); Compose uses it too.
- HOTEL_REDIS_CONNECTION: optional StackExchange.Redis configuration string.
- HOTEL_URL: application bind URL (default http://localhost:5080).
- HOTEL_PORT: alternative port when HOTEL_URL is not set (default 5080).
- HOTEL_SLOW_STEP: teaching delay between the pre-check and Save, in milliseconds (0 by default, capped at 10000).
- HOTEL_EMAIL_SECONDS: simulated mail delay, 0–60 finite seconds (default 0); no real email is sent.
- HOTEL_QUEUE_CAPACITY: maximum waiting confirmations (positive integer, default 10).
- HOTEL_WORKERS: background notification workers (positive integer, default 1).
- HOTEL_NOTIFICATIONS=sync: teaching baseline only; normal/unset uses the queue.

## P09 concurrency experiment

The final Save contract rejects an overlap even if HasOverlap was skipped. PostgreSQL uses the named reservations_no_overlap exclusion constraint; the list adapter checks-and-adds under one lock. PostgreSQL sequence IDs remain unique across instances. Constraint rejection returns 409 and sends no confirmation. Sequence gaps are normal.

```powershell
dotnet run --project tools/RaceHttp/RaceHttp.csproj -- http://localhost:5080 http://localhost:5081
dotnet run --project tools/P09Check/P09Check.csproj
```

RaceHttp sends two overlapping requests; use an unbooked fixture stay (12–14 November). For two instances, set HOTEL_PORT=5081 in a second terminal, and HOTEL_SLOW_STEP=500 in both for the visible pre-check gap. With the P09 schema, one response is 201 and the other 409; if the stay is already booked both return 409.

P09Check creates fresh dedicated before/after databases on the local Docker PostgreSQL server, runs one/two-instance races with the same application binary, measures a guard-row wait, demonstrates an optimistic stale version, verifies direct SQL rejection and migration sequence advancement. It never resets existing bookings and stops only the app processes it starts. It writes observed results to docs/interleaving.md. ADR-003 records the selected repair and alternatives.

## P10 bounded notification processing

The API wraps the simulated email sender in a bounded channel. A successful reservation no longer waits for mail delivery. Full or closed queues refuse and count notification offers; they do not fail the booking. `/stats` adds `notificationsAccepted`, `notificationsRejected`, `notificationsCompleted`, `notificationsQueued` while retaining the four search/cache counters. `notificationFailed=false` is not a delivery receipt: background failures and overload are separate from the HTTP booking result.

Queued counts waiting jobs, excluding in-flight sends. For successful sends, accepted = completed + queued + in-flight. After a successful drain accepted = completed and queued = 0. Failed sends remain accepted but not completed. P10 deliberately has no retries or durable job record.

```powershell
$env:HOTEL_EMAIL_SECONDS = '1'
$env:HOTEL_QUEUE_CAPACITY = '10'
dotnet run --project hotel-booking.csproj --no-launch-profile
# Another terminal; use fresh room/night fixtures, never reset existing bookings:
dotnet run --project tools/Burst/Burst.csproj -- http://localhost:5080 2026-12-01
```

Ctrl+C stops the HTTP host, then drains waiting and in-flight notification work and prints final counts. A killed process loses memory work and counters while bookings remain in PostgreSQL. A permanently hung sender can also prevent a full drain; the teaching sender uses a finite delay. A transactional outbox is deferred to P17.

```powershell
dotnet run --project tools/P10Check/P10Check.csproj
```

P10Check creates a new dedicated database, bypasses Redis for the queue comparison, runs the same API binary on loopback port 5092, measures synchronous/high-capacity/bounded bursts, and compares graceful drain with forced termination of its own lab child. It never clears existing data and retains its database for inspection. `--stop-on-stdin` is a local harness-only app flag: input `stop` requests normal host shutdown; there is no HTTP shutdown endpoint. Run the command from the repository root after `docker compose up -d --wait` and a build. See [queue trace](docs/queue-trace.md) for evidence/status and [ADR-004](docs/adr-004-notification-concurrency.md) for five rejected concurrency models and accepted losses.

Observed 30 November 2026: 22 tests passed. Thirty sequential HTTP bookings with a one-second simulated sender took 32.30 s synchronously and 1.29 s with capacity 10 / one worker. All 30 reservations persisted; the queue accepted 11 notifications and refused 19. Graceful shutdown finished all 11 accepted sends. The capacity-10000 run accepted all 30 and drained all 30. A separate forced-kill run retained its 30 reservations while losing unfinished memory work. These local runs include the first cold booking request; they are not steady-state or production latency guarantees. Full values are in docs/p10-measurements.json.

Rooms and Reservations own separate DbContexts/tables. Api remains outside the four business modules; Program.cs composes Internal implementations. Notifications and Payments are simulations. Draw.io has the eight earlier design pages; db/init.sql, docs/openapi.yaml, capacity.md, api-check.md, cache-experiment.md and ADR-002 document P07/P08.
