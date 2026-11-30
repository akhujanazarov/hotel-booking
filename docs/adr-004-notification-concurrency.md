# ADR-004 Send confirmations from a bounded queue

- Status: accepted
- Date: 2026-11-30
- Extends ADR-003; the booking invariant remains in PostgreSQL.

## Context

The booking used to call the sender inside its request. A simulated one-second sender makes each guest wait for an email after their reservation has already committed. The before/after experiment is recorded in [queue-trace.md](queue-trace.md). Measurements concern this local lab, not production latency guarantees.

## Decision

Use a bounded in-memory `Channel<Confirmation>`, capacity **10**, with **one background worker** by default. The existing notification contract stays public; its queued implementation stays inside Notifications.Internal. BookingService does not depend on the implementation.

The producer uses `TryWrite`, with `FullMode=Wait` so a full channel returns false rather than silently dropping a job while reporting success. It never waits for capacity or delivery. A full/closed queue refuses the notification and increments rejected; the booking still returns 201. The short synchronization lock protects counter/channel bookkeeping, never mail sending.

Publish `notificationsAccepted`, `notificationsRejected`, `notificationsCompleted`, `notificationsQueued` beside the existing cache counters on GET /stats. Queued means waiting, excluding in-flight jobs. Successful delivery gives `accepted = completed + queued + in-flight`; after a successful drain, accepted equals completed. A failed send is accepted but not completed; a counter gap at idle reveals it. There is no retry in P10.

After the HTTP host stops accepting and finishes active requests, complete the writer and await workers, including in-flight sends. Reject offers after closure. Default graceful shutdown drains accepted jobs; a deliberately non-draining close is available for the lab. The existing console demo remains synchronous for its original nine-line output.

## Alternatives considered

1. **Actor per room:** serializes ownership of room state, but email work has no room-state mutation to own. It would not replace the database invariant for other writers or multiple instances.
2. **Reactive stream:** useful for multiple transformation stages with downstream demand. This is one send stage, so a channel with a bounded offer is sufficient.
3. **Fork-join / parallel streams:** splits one computation into independent parts and joins results. No booking request should join this email result.
4. **Structured concurrency tied to the request:** appropriate for child work the request owns and waits for. The email deliberately outlives that request; the application lifetime owns the workers instead.
5. **Software transactional memory:** composes shared in-memory state changes. Here the business state is in PostgreSQL and the channel already provides safe handoff; STM would not make external delivery transactional.

Also rejected: synchronous sending (guest waits), and an actually unbounded queue (memory can grow without an explicit bound). Capacity 10000 is an experiment setting that behaves as unbounded for thirty jobs, not an unlimited queue.

## Consequences

- The request no longer waits for simulated mail latency. The queue never authorizes a booking; P09 still rejects overlaps before any notification offer.
- Some guests get a room and **no email** during overload. This cost is counted, not converted into a failed-looking booking or 503 after a successful commit.
- `notificationFailed=false` is not a delivery receipt in queued mode. Worker failures and queue refusals happen independently of the booking response; inspect the counters.
- A clean shutdown waits for accepted jobs. A permanently blocked sender can still delay shutdown; the teaching sender has a finite configurable delay. This is not a durable job runner.
- A killed process loses its waiting and in-flight memory work. Reservations survive in PostgreSQL, but there is **no durable record of the emails owed**. Counters also vanish on restart.
- Each instance has its own bound and counters. Increasing capacity increases tolerance for backlog, not sender throughput. More workers may exceed an external provider's limits and require measurement.
- Queue bookkeeping snapshots are consistent; the four cache counters are independent process-local counters. No energy or memory-byte savings are claimed.

## When to revisit

Use a transactional outbox when loss becomes unacceptable (P17). Investigate persistent rejections, growing backlog or failed-send gaps; compare provider throughput, capacity and worker count rather than increasing limits blindly. Revisit a job runner/broker when more job types or cross-instance delivery requirements appear.

Source requirements: https://teaching.ultimerinc.com/api/materials/p10-print.html (read 2026-11-30).
