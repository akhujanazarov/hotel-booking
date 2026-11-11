# P09 observed interleavings and repairs

Observed against real PostgreSQL, with fresh dedicated databases `hotel_p09_before_20261111061020` and `hotel_p09_after_20261111061020`. Normal hotel database untouched by this tool. The same final application binary is used before/after; the before schema omits the exclusion constraint only. HOTEL_SLOW_STEP=2000 exposes the pre-check gap. A temporary SHARE table lock permits both pre-checks but holds their INSERTs; pg_stat_activity confirms both sessions are waiting before the barrier is released. The barrier is used only by this verification tool, not by the application.

- PASS Before constraint, one instance: both INSERT sessions reached the database barrier after their pre-checks
- PASS Before constraint, one instance: HTTP 201/201; {"id":"R103","status":"Confirmed","notificationFailed":false} | {"id":"R102","status":"Confirmed","notificationFailed":false}
- PASS Before constraint, one instance: 2 Confirmed row(s)
  Responses: `{"id":"R103","status":"Confirmed","notificationFailed":false} | {"id":"R102","status":"Confirmed","notificationFailed":false}`
- PASS Before constraint, two instances: both INSERT sessions reached the database barrier after their pre-checks
- PASS Before constraint, two instances: HTTP 201/201; {"id":"R105","status":"Confirmed","notificationFailed":false} | {"id":"R106","status":"Confirmed","notificationFailed":false}
- PASS Before constraint, two instances: 2 Confirmed row(s)
  Responses: `{"id":"R105","status":"Confirmed","notificationFailed":false} | {"id":"R106","status":"Confirmed","notificationFailed":false}`
- PASS Constraint, one instance: both INSERT sessions reached the database barrier after their pre-checks
- PASS Constraint, one instance: HTTP 201/409; {"title":"Unavailable","status":409,"detail":"The room is booked for at least one night of this stay."} | {"id":"R102","status":"Confirmed","notificationFailed":false}
- PASS Constraint, one instance: 1 Confirmed row(s)
  Responses: `{"title":"Unavailable","status":409,"detail":"The room is booked for at least one night of this stay."} | {"id":"R102","status":"Confirmed","notificationFailed":false}`
- PASS Constraint, two instances: both INSERT sessions reached the database barrier after their pre-checks
- PASS Constraint, two instances: HTTP 201/409; {"title":"Unavailable","status":409,"detail":"The room is booked for at least one night of this stay."} | {"id":"R106","status":"Confirmed","notificationFailed":false}
- PASS Constraint, two instances: 1 Confirmed row(s)
  Responses: `{"title":"Unavailable","status":409,"detail":"The room is booked for at least one night of this stay."} | {"id":"R106","status":"Confirmed","notificationFailed":false}`
- PASS Guard row: second connection waits before first commits
- PASS Guard row: loser re-reads one booking and refuses without inserting
- Observed guard-row wait: 281.52 ms (first transaction deliberately held for at least 250 ms).
- PASS Optimistic: two connections read the same version
- PASS Optimistic: winner UPDATE 1; loser UPDATE 0, then rollback
- PASS Optimistic: one full retry sees the conflict and refuses
- PASS Direct SQL without precheck rejected with 23P01 / reservations_no_overlap
- PASS Direct UPDATE from Cancelled to overlapping Confirmed is also rejected
- PASS Adjacent stay, Cancelled overlap and another room allowed; original room still has one booking
- PASS Database still rejects invalid dates with 23514, not an overlap error
- PASS Database cancellation releases nights for rebooking
- PASS Migration preserves data and advances sequence above max existing ID

## Interleaving

1. Maya checks: no overlap.
2. Omar checks before Maya saves: no overlap.
3. Each obtains a distinct sequence ID.
4. Before the constraint both INSERTs commit; after it, only one commits.
5. The rejected insert becomes Unavailable/409; no confirmation is sent for it.

## Four repairs

| Repair | Scope | Observed cost / limitation |
|---|---|---|
| In-process lock around check/save | One process | Unit tests preserve one booking; separate processes have separate locks, so cannot protect the shared database |
| Guard row FOR UPDATE | Cooperating database transactions | Measured wait above; all writers must remember the guard and recheck after acquiring it |
| Optimistic guard version | Cooperating transactions | UPDATE 1 vs UPDATE 0; loser rolls back and re-reads once; real contention can still wait on PostgreSQL row locks |
| Exclusion constraint | Every table writer | Same HTTP requests: 201/409 across one or two instances; direct SQL rejected with 23P01 |

Timings are measured for this local, deliberately scheduled experiment, not production latency. The optimistic schedule has no competing in-flight UPDATE lock; optimistic concurrency does not mean that PostgreSQL never takes locks.
