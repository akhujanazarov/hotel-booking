# L04 notes

Peak: 1,440 × 20 / 1,440 minutes × 10 = 200 searches/minute (3.33/second).

A shared persistent store must come before a second instance; independent in-memory lists disagree about bookings and disappear on restart.

A cached search may list a room that was just booked. Only PostgreSQL decides whether a booking is accepted; Reserve never reads availability cache. TTL and invalidation improve the search view but do not replace the booking check.
