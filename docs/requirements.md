# Requirements: hotel booking app, version 1

Source: https://teaching.ultimerinc.com/#/P03/welcome
Dates are half-open: check-in included, check-out excluded. All examples use November 2026.

## R1 · Search
A guest or receptionist can list the rooms that are free for given dates.
Check: empty hotel, 12–14 November → R7, R8.
Proof: `Free rooms 12-14 Nov: R7, R8`

## R2 · Book
A guest or receptionist can book a free room. The app answers with a reservation id.
Check: Maya books R7 for 12–14 November → Accepted R101.
Proof: `Maya books R7 12-14 Nov: Accepted R101`

## R3 · No clash
A room never has two Confirmed bookings on the same night. Check-out must be after check-in.
Check: Omar asks for R7 on 13–15 → Unavailable. 15–15 → InvalidDates.
More examples:
- Maya R7 12–14 → Confirmed; occupies nights 12 and 13.
- Omar R7 13–15 → Unavailable; shares night 13 with Maya.
- Nora R7 14–16 → Accepted; check-out day is free.
- R8 already booked 20–22; request 22–24 → Accepted; no shared night.
- R8 already booked 20–22; request 21–23 → Unavailable; shares night 21.
Proof: `Omar books R7 13-15 Nov: Unavailable`
Proof: `Nora books R7 14-16 Nov: Accepted R102`
Proof: `Omar books R8 15-15 Nov: InvalidDates`
Limitation: sequential requests meet R3. `--race` intentionally demonstrates that overlapping requests break it. P09 provides the database fix.

## R4 · Cancel
A booking can be cancelled. It is kept as Cancelled and no longer blocks the room.
Check: Maya cancels R101 → R7 is free again for 12–14.
Proof: `Maya cancels R101: True`, followed by `Free rooms 12-14 Nov: R7, R8`.
The record remains accessible through ReservationStore.Find; Cancel never deletes it.

## R5 · View
A booking can be looked up by its id.
Check: R101 → Maya, R7, 12–14 November, Confirmed (before cancellation).
Proof: ReservationStore.Find("R101") returns that saved object; see `docs/verification.txt` for the executed R5 check.

## Scope
In-memory console app only. Prices, payments, invoices, logins, housekeeping, HTTP and PostgreSQL are outside P03.

## R6 · Notification failure
If confirmation delivery fails after saving, the booking stays Confirmed and the caller still gets Accepted.
Check: injected sender throws; booking can be found and another overlapping request is refused.
Proof: BookingServiceTests.Notification_failure_keeps_confirmed_booking.

## P07/P08 HTTP and storage evidence
The original R1–R6 rules now run behind HTTP with PostgreSQL persistence. GET /rooms/availability supports cursor pagination. POST /reservations checks the database and returns 201/409/400; DELETE retains Cancelled history and returns 204/404. Redis caches only search copies with 30-second TTL plus version invalidation. The sequential rule checks remain; concurrent overlap enforcement belongs to P09.
Evidence: docs/test-results/p08-tests.trx (17 passing tests), api-check.md (live requests and restart), cache-experiment.md (measured searches).

## P09 concurrent enforcement of R3
Save itself now rejects an overlapping Confirmed booking. PostgreSQL enforces the rule on all INSERT/UPDATE writers with reservations_no_overlap; the in-memory adapter checks under its lock. Two concurrent requests produce 201 and 409, with one Confirmed row, including across two app instances. Half-open adjacent stays, different rooms and Cancelled records remain valid.
Check: the two new concurrency tests and the real database experiment in docs/interleaving.md. Standard suite: docs/test-results/p09-tests.trx (19 passing tests). Prior P03/P08 failure outputs remain historical evidence.
