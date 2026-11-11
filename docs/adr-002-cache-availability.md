# ADR-002: Cache availability searches in Redis

Status: Accepted, 11 November 2026

## Context

P07 makes one overlap query per room for every search. Most guests ask for the same dates, but the database answer changes only when a booking is made or cancelled. Search latency and repeated database work are the P08 experiment subjects.

## Decision

Use Redis cache-aside for complete availability results before cursor pagination. Key: `availability:v{version}:{checkIn}:{checkOut}`. TTL: 30 seconds. On a miss, ask the booking service and cache the available room numbers; an empty string is a valid cached empty result. Increment `availability:version` after every successful POST and persisted DELETE. All application instances share Redis and PostgreSQL.

PostgreSQL is the source of truth. Booking and cancellation never read cached search answers. `HOTEL_CACHE=0` disables cache for comparison; `HOTEL_INVALIDATE=0` is a teaching-only mode to reproduce a stale search.

## Alternatives considered

No cache avoids a second dependency but repeats database work. Per-instance memory cache cannot share invalidation with another instance. TTL alone permits stale results for 30 seconds. Version invalidation handles all overlapping date ranges without scanning keys.

## Consequences

Repeated searches reduce overlap queries. Old versions become unreachable and expire naturally. Redis adds availability and operational concerns; the P08 lab requires Redis while enabled and does not silently substitute a local cache. A delayed reader may populate an old version, but it will not be used after invalidation. Successful booking can still race with another booking: P09 addresses database correctness. The version key must survive at least as long as result keys; do not delete it independently while old entries remain.

Invalidation is not transactional with the database: if Redis fails after a persisted change, the HTTP request may fail despite a saved booking and cached copies may remain until TTL. Future retry/outbox work should handle that explicitly; this lab does not claim exactly-once behaviour.

## Revisit when

Measured hot-key contention, Redis failures, larger result payloads, stampedes or different freshness requirements justify batching, single-flight, a different TTL or more reliable invalidation delivery.
