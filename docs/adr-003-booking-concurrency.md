# ADR-003: Enforce no overlapping bookings with a PostgreSQL exclusion constraint

Status: Accepted, 11 November 2026

## Context

The P08 pre-check and INSERT are separate operations. Two requests can both observe no overlap, even across separate app instances. A Redis search result is irrelevant to booking correctness. Row-count-based IDs additionally race on the primary key, masking the overlap bug.

## Decision

Reservations owns `reservations_no_overlap`: a partial GiST exclusion constraint on equal room and overlapping half-open `daterange(check_in, check_out, '[)')`, for Confirmed rows only. PostgreSQL checks every writer, including direct SQL. `btree_gist` supplies text equality. IDs come from `reservation_ids`, independent of row count; gaps are expected after rejected inserts.

The PostgreSQL adapter translates only SQLSTATE 23P01 on this named constraint into OverlapRejectedException. BookingService converts that rejection into Unavailable before sending any confirmation; the existing API returns 409. Unrelated database failures propagate. After a rejected EF insert the change tracker is cleared, so the unit-of-work flush cannot retry it. The in-memory adapter mirrors the Save contract with a lock around overlap-check-and-add and uses an atomic ID allocator.

## Alternatives considered

1. An in-process lock protects only callers sharing that process and lock. Another app or SQL client bypasses it.
2. A Reservations-owned guard row locked with SELECT FOR UPDATE protects cooperating transactions, including when there are no existing reservations. The losing transaction waits and must re-read after acquiring the lock; every writer must remember the protocol. It serializes all requests for that room.
3. An optimistic guard version allows both callers to read first; one conditional UPDATE succeeds and the other affects zero rows. The loser rolls back and retries the whole decision, with a finite retry limit. Under actual overlapping UPDATEs PostgreSQL can still wait on row locks. This protocol also needs every writer's cooperation.

Measured guard wait and version outcomes are in interleaving.md. These alternatives are demonstrated with real database sessions; the final application keeps the exclusion constraint.

## Consequences

The rule holds across one or two API instances and direct SQL; adjacent stays, different rooms and Cancelled records remain allowed. PostgreSQL may wait for an in-flight conflicting transaction before rejecting an insert. GiST adds write/index overhead. Cancellation releases the protected nights while preserving history.

Migration 009 preserves rows, advances the sequence above the maximum numeric ID, and fails rather than silently resolving existing overlapping Confirmed rows. It takes a table lock during installation; stop writers while applying it. `init.sql` only initializes new volumes, so existing installations must apply the migration explicitly.

Notification failure and Redis invalidation are still separate concerns. Database protection does not supply request idempotency, reliable message delivery or atomic cache invalidation.

## Revisit when

Measured contention/index cost, room-capacity changes or a different database require another concurrency design. Preserve an invariant enforced for every writer and verify it under parallel requests before changing this decision.

## Observed deadlock handling
The synchronized two-instance PostgreSQL experiment exposed SQLSTATE 40P01 while the GiST exclusion index checked simultaneous inserts. The unit of work retries only this known-aborted transaction, at most twice after the initial attempt, using a fresh DbContext and re-running all reads and the decision. It never retries unknown commit outcomes or treats arbitrary faults as an overlap. The losing save has not sent a notification; the winner is found on the repeated pre-check or by the constraint.
