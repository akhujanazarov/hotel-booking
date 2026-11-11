# L05 notes

1. A transaction boundary must cover the invariant: checking before a later save is not enough. With READ COMMITTED, two requests can both see no matching row; FOR UPDATE on an empty result locks nothing.
2. A guard row supplies an always-existing lock target owned by Reservations. Optimistic version checking rejects a stale claim but must retry all reads and the decision, not only the UPDATE.
3. Prefer the partial exclusion constraint for this invariant: every Confirmed reservation for one room must have disjoint half-open nights. Use a sequence for unique IDs and map the named constraint violation to a normal Unavailable response.
