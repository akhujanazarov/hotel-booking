# Capacity estimate · P07

These are workload assumptions from the course, not measured performance.

## Five assumptions

1. 1,440 visitors per day; each makes 20 availability searches.
2. Peak traffic is 10 times the daily average.
3. 40 rooms in the planning scenario; the runnable lab initially has R7 and R8.
4. 20 reservations per day, each stored reservation approximately 1 KB before indexes/backups.
5. An availability answer is approximately 2 KB before protocol overhead.

## Five results

1. 28,800 searches/day = 20 searches/minute = 0.333 searches/second average.
2. Peak = 200 searches/minute = 3.333 searches/second.
3. 40 overlap queries/search × 3.333 = approximately 133 overlap queries/second at peak. With the two-room fixture, 1,000 uncached searches make 2,000 overlap queries.
4. 20 × 365 × 1 KB = approximately 7.3 MB/year of reservation row data before indexes/backups.
5. 28,800 × 2 KB = approximately 57.6 MB/day response payload, excluding headers, TLS and images.

## Two things measured in P08

- Average and p95 latency for 1,000 identical searches, before and after cache-aside; see cache-experiment.md for observed results.
- Overlap query reduction and cache hit/miss counts from /stats; these are a work proxy, not measured energy consumption.

The counters exclude loading the room catalog, writes and booking checks. A reduction in overlap queries is not by itself proof of a 20% reduction in energy. Measure power on appropriate equipment before making that claim.
