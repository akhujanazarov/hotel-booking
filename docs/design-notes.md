# P03 design notes

## Why design before code
Low-level design decides which classes exist, what data and methods they keep, and which classes call each other. One overlap rule in DateRange avoids inconsistent website and reception rules.

## Where the methods live
- DateRange.IsValid and Overlaps own the date calculations.
- Reservation.Blocks combines room, Confirmed status and overlapping nights; Cancel changes its own status.
- ReservationStore.HasOverlap searches saved reservations; Save and Find keep and retrieve them.
- BookingService.FindFreeRooms, Reserve and Cancel coordinate a request.
- EmailSender.SendConfirmation simulates confirmation delivery.
Guest and Receptionist are both actors. When Nora phones, Receptionist operates the app; Nora is the stored guest.
Reservation refers to an independently existing Room and Guest, and owns its stay DateRange. The store keeps zero or many reservations.

## Activity traces
- Omar, R7, 13–15 while Maya has 12–14: valid dates Yes; overlap Yes (night 13); Unavailable, nothing saved.
- Nora, R7, 14–16: valid dates Yes; overlap No; save Confirmed, send confirmation, Accepted R102.
- Omar, R8, 15–15: valid dates No; InvalidDates, no overlap check, no save or email.

## Prediction
Nora gets Accepted R102: Maya checks out on the 14th and Nora checks in on the 14th, so they share no night. The normal run matched this prediction.

## The race
Prediction: two Confirmed reservations for R7 on 12–14.
Both requests call HasOverlap before either saves, so both receive false and both are accepted. The gap is between ReservationStore.HasOverlap and ReservationStore.Save in Reserve; a safe list operation does not make the combined business operation atomic.
The race is intentionally retained for P09. The 500 ms delay is a teaching simulation, not a measured production latency.

## P03 checklist
- R1–R5 have Check and Proof lines; R3 has five examples.
- Five editable draw.io pages: Use cases, Classes, Sequence - book, Sequence - cancel, Activity - book.
- Normal console run: nine expected lines. Race run: double booking reproduced.
- This existing project stays at the repository root; run commands name its actual csproj.

# P04 design notes

BookingService previously depended on concrete list storage and EmailSender (DIP violation), and provider changes required editing the booking use case (OCP). Interfaces IReservationStore and INotificationSender now describe the small promises it needs. SRP separates booking coordination, date rules, storage and message delivery. LSP requires every sender to obey the same success/failure promise; ISP avoids combining storage and notification operations in one broad interface.

R6 is an intentional new rule: a sender exception after Save does not undo the reservation. The fake sender makes this reproducible without network access. SMS can replace email through composition, without BookingService changes. Cancel retains history.

The six original behaviour examples cover search, book/view, overlap, adjacent stays, invalid dates and cancel; two further checks cover failed notification and replaceable sender. The normal nine lines remain the same. Refactoring alone does not make HasOverlap + Save atomic; race remains.

# P06 design notes

Rooms owns Room and IRoomCatalog; internal InMemoryRoomCatalog stores the list. Reservations owns date rules, reservations, the booking service and reservation store contract. Notifications owns Confirmation so its senders no longer import Reservation. Payments has IPaymentService, Paid/Declined and a simulated implementation; it is not wired into the booking workflow.

Program.cs is the composition root. Tests may instantiate implementations. The three architecture checks forbid Reservations from reaching other internals, Rooms from depending on the other modules, and Payments/Notifications from depending on Reservations.

Break-on-purpose exercise: temporarily add a concrete EmailNotificationSender dependency to BookingService, run the architecture test, capture the failure, then restore the code and run all checks again. See architecture-red.txt and p06-tests.txt for actual results.

The normal nine lines are compared against P04 output. The race remains demonstrable because HasOverlap and Save are still separate. Module boundaries improve change safety; they do not provide transactional correctness. Future P07 replaces the storage adapter and adds HTTP, when requested.

## Final execution evidence
P04: standard dotnet test ran 8 tests successfully. P06: all 11 existing xUnit Facts passed via tools/TestRunner because standard testhost could not connect in this environment. NetArchTest found the deliberately injected concrete notification dependency (10 pass / 1 fail); after undoing it, all 11 passed. This demonstrates that the boundary checks execute rather than merely compiling. P04 and P06 normal demo output files compare identically. The final race still has 2 Confirmed reservations as required by this stage.

# P07 design notes

## API decisions
Three business endpoints live in Api, outside the four modules. POST maps Accepted to 201, overlap to 409 and invalid input to 400. DELETE maps success to 204 and missing/already-cancelled to 404. Error bodies consistently use application/problem+json with title/status/detail. Search validates dates and limit, orders by ordinal room number and applies an after cursor. openapi.yaml version 1.1.0 also describes P08 /stats.

The existing repository keeps its project at the root, so commands use hotel-booking.csproj instead of the guide's HotelBooking subfolder. Web startup defaults to the API; --demo, --race and --verify preserve the console exercise. Rooms loads its catalog from PostgreSQL; Reservations gets a fresh DbContext/store per HTTP request. Save inserts before sending a confirmation; loaded cancellation changes are flushed before returning the unit of work. Database rows survive process restart.

## API tests
Four framework TestServer tests cover search/pagination, accepted then conflicting booking, invalid body/date/room, and cancellation. They run with in-memory adapters and isolate each test. EF stores use the exact module-owned schema in db/init.sql; live verification is separate from those tests.

## After
The final suite includes the four P07 tests and two P08 cache tests: 17 total. Actual seven-request and persistence observations are in api-check.md. No database-overlap protection is claimed; check/count/insert can still race across requests (P09).

# P08 design notes

## Cache rule
Only availability searches read Redis. Versioned keys include canonical dates; TTL is 30 seconds. Complete room-number results are cached before pagination; an empty string is a cache hit. A successful insert or persisted cancellation increments the global availability version, invalidating all overlapping date keys without scanning them.

/stats counts searches, search overlap queries, hits and misses. Booking checks are intentionally excluded; counters do not represent every SQL statement or energy usage. A local async-flow scope prevents unrelated requests from being counted as search work.

## After
Two cache tests cover reuse, TTL expiry, empty answers, safe booking refusal with stale search, and invalidation on both book and cancel. The lab's explicit HOTEL_INVALIDATE=0 mode reproduces stale results, while normal mode invalidates. Measurements and their limits are recorded in cache-experiment.md. PostgreSQL remains authoritative; cache invalidation is not atomic with database commit, and P09 concurrency, later reliable retries/outbox and production resilience are separate work.

# P09 design notes

## Reproduce and trace
The pre-check can be correct twice before either INSERT. PostgreSQL sequence IDs isolate this business-rule failure from a duplicate-primary-key failure. P09Check runs the same binary against an unprotected fixture schema and a protected schema, in fresh databases. A test-only SHARE table lock holds INSERTs after both pre-checks; pg_stat_activity verifies that both sessions reached the barrier before release. This makes the observed interleaving reproducible rather than relying on timing alone. The synthetic delay and a warmed booking handler do not represent production latency.

## Repair and compare
An in-process Save lock can guard a list only within that process. Database guard-row locking makes the second session wait and then re-read; optimistic version checking makes a stale claimant roll back and re-read. The final partial exclusion constraint protects INSERT and UPDATE for every writer. Only SQLSTATE 23P01 on reservations_no_overlap becomes OverlapRejectedException/Unavailable/409; unrelated errors remain errors. A rejected save never reaches the confirmation sender.

## After
19 standard tests passed, including simultaneous API booking and bypassing the pre-check. The normal nine-line demo is unchanged; --race now leaves exactly one Confirmed reservation. Live evidence and measured guard wait are in interleaving.md. Existing hotel schema was migrated without deleting rows; fresh installations get the same rule through init.sql. Failed ID allocations may leave sequence gaps. ADR-003 records the costs and future review conditions; this was the state at the end of P09.

The database experiment also exposed an exclusion-index deadlock (40P01) under a forced simultaneous insert. The web unit of work retries that known-aborted operation with a fresh context, bounded to three total attempts and repeating the entire decision. It does not retry connection failures or unknown commit outcomes. This handles observed contention without falsely reporting every database error as Unavailable.
# P10 design notes

The notification is one stage caused by a request, but not owned by the request's lifetime. It needs an explicit backlog limit. Capacity 10 and one worker are the default, with non-waiting counted refusals. PostgreSQL remains responsible for the booking rule.

- Actor: no room-state ownership is required for sending an email; it cannot replace the database invariant across writers.
- Reactive stream: no multi-stage flow needing an operator pipeline.
- Fork-join: the booking must not wait to join the notification result.
- Structured concurrency per request: email must outlive that request; workers belong to the app lifetime.
- STM: no multi-value in-memory business transaction; it cannot roll back an external email.
- Kept: bounded queue with a worker, because it separates one slow stage and defines overload. Limit: process death loses memory jobs; graceful drain is not durability.

Implementation and consequences: [ADR-004](adr-004-notification-concurrency.md). Observations and reproduction: [queue trace](queue-trace.md).
