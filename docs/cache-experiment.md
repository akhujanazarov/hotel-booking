# Cache experiment · P08

Observed: 11 November 2026. Same two-room fixture and 1,000 sequential HTTP requests to 12–14 November. PostgreSQL 18 and Redis 8 in Docker. Counters cover overlap queries only.

| Mode | Average ms | p95 ms | Total ms | Overlap queries | Hits | Misses |
|---|---:|---:|---:|---:|---:|---:|
| No cache | 7.621 | 11.395 | 7624.342 | 2000 | 0 | 0 |
| Cache-aside, TTL 30 s | 4.662 | 5.637 | 4665.285 | 2 | 999 | 1 |

## Stale result

With invalidation explicitly disabled for the exercise: after Maya booked R7, the cached search still listed R7. A second booking returned 409 because Reserve checks PostgreSQL. See api-check.md for actual responses.

## After invalidation

With invalidation enabled: booking made R7 disappear immediately; cancellation restored R7. Both date ranges and empty answers are also covered by the automated API tests.

## Hot key and next bottleneck

If everyone searches 31 December–2 January, requests share one hot key. Cold expiry can cause simultaneous database misses (no single-flight in this lab). After search caching, booking writes and PostgreSQL become the next limit; scaling app instances alone does not solve it.

## Limits

These are local sequential measurements, not a peak-load or production benchmark. Query reduction is an energy/work proxy; no watt-hour measurement was taken, so the proposed 20% energy target is not proven. Catalog loading, booking checks, writes, Redis commands and network overhead are excluded from the overlap-query counter. Raw observations: measurements.json.
