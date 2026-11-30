# P10 queue trace

Observed 2026-11-30 on the local .NET 10 / PostgreSQL server. Dedicated database: `hotel_p10_20261130140837`.
No existing hotel data was reset. Simulated email: 1 second, one worker. Thirty sequential HTTP bookings per run, each for a distinct room/night.
The high-capacity run is **bounded at 10000**, effectively unbounded for this small burst; it is not literally unlimited.

## Before with synchronous sender

```json
{
  "label": "Before with synchronous sender",
  "mode": "sync",
  "capacity": 10,
  "bookingsAccepted": 30,
  "slowestMilliseconds": 1707.8894,
  "totalSeconds": 32.2995201,
  "stats": {
    "searches": 0,
    "databaseQueries": 0,
    "cacheHits": 0,
    "cacheMisses": 0,
    "notificationsAccepted": 0,
    "notificationsRejected": 0,
    "notificationsCompleted": 0,
    "notificationsQueued": 0
  }
}
```

Graceful shutdown output:

```text
Draining the notification queue...
Notification worker stopped. NotificationCounts { Accepted = 0, Rejected = 0, Completed = 0, Queued = 0 }
```

## High capacity burst

```json
{
  "label": "High capacity burst",
  "mode": "queue",
  "capacity": 10000,
  "bookingsAccepted": 30,
  "slowestMilliseconds": 857.5039,
  "totalSeconds": 1.3814281,
  "stats": {
    "searches": 0,
    "databaseQueries": 0,
    "cacheHits": 0,
    "cacheMisses": 0,
    "notificationsAccepted": 30,
    "notificationsRejected": 0,
    "notificationsCompleted": 0,
    "notificationsQueued": 29
  }
}
```

Graceful shutdown output:

```text
Draining the notification queue...
Notification worker stopped. NotificationCounts { Accepted = 30, Rejected = 0, Completed = 30, Queued = 0 }
```

## Bounded burst and graceful shutdown

```json
{
  "label": "Bounded burst and graceful shutdown",
  "mode": "queue",
  "capacity": 10,
  "bookingsAccepted": 30,
  "slowestMilliseconds": 762.9791,
  "totalSeconds": 1.2857026,
  "stats": {
    "searches": 0,
    "databaseQueries": 0,
    "cacheHits": 0,
    "cacheMisses": 0,
    "notificationsAccepted": 11,
    "notificationsRejected": 19,
    "notificationsCompleted": 0,
    "notificationsQueued": 10
  }
}
```

Graceful shutdown output:

```text
Draining the notification queue...
Notification worker stopped. NotificationCounts { Accepted = 11, Rejected = 19, Completed = 11, Queued = 0 }
```

## Abrupt process loss

```json
{
  "label": "Abrupt process loss",
  "mode": "queue",
  "capacity": 10,
  "bookingsAccepted": 30,
  "slowestMilliseconds": 738.8031,
  "totalSeconds": 1.2510513,
  "stats": {
    "searches": 0,
    "databaseQueries": 0,
    "cacheHits": 0,
    "cacheMisses": 0,
    "notificationsAccepted": 11,
    "notificationsRejected": 19,
    "notificationsCompleted": 0,
    "notificationsQueued": 10
  }
}
```

The lab-owned child was killed with unfinished notifications. No drain ran. Memory jobs and process counters were lost; PostgreSQL bookings remained.
## Limits and interpretation

Queued excludes in-flight mail. While sends succeed, accepted = completed + queued + in-flight. After a successful drain, accepted = completed and queued = 0. Failed sends remain accepted but not completed; P10 does not retry them. Process-local counters reset on restart.

A 30000 burst exceeds the capacity-10000 queue: at most 10000 waiting jobs plus worker-owned work; excess offers are refused. A truly unbounded variant would continue growing memory. No claim about bytes or energy was measured.

Graceful drain cannot cover a crash, power loss, forced kill or a permanently hung sender. Reservations and notifications are not an atomic pair. A transactional outbox is deferred to P17.

Reproduce: `dotnet run --project tools/P10Check/P10Check.csproj`. Each run creates a new database and retains it for inspection. Redis is bypassed in this queue experiment; existing cache tests run separately.