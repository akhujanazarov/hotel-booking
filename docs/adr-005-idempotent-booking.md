# ADR-005: a booking can be retried safely

## Status

Accepted (P11)

## Context

After a lost reply, a client cannot distinguish a lost request, a failed transaction, and a booking
that committed before its reply disappeared. Blindly retrying the last case would make the guest
receive a 409 for their own room.

## Decision

`POST /reservations` accepts an optional `Idempotency-Key`. A client generates it once per intent
and sends the same key on every retry. The server records the key, SHA-256 request fingerprint and
reservation id in `idempotency_keys` in the same database transaction as the booking. A repeat with
the same fingerprint returns the original 201 reservation; a different fingerprint returns 422.
Clients use full-jitter exponential backoff (100 ms through 3200 ms) and stop at their deadline.

## Consequences

This adds one row per booking intent, retained for 24 hours; a cleanup job must remove older keys.
Deleting a key too early turns a late retry into a new request. The guarantee covers this database
only: it does not make future payment-provider calls transactional. It complements, rather than
replaces, P09's exclusion constraint.

## Rejected

Checking for a matching booking before retrying uses the same unreliable network and cannot define
whether a guest intended one booking or two. Asking the client what happened is impossible when the
reply is the thing that was lost.
