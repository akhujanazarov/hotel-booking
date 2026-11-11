# P07/P08 live API verification

Observed on 11 November 2026 against PostgreSQL 18 and Redis 8 on this machine. Fresh dedicated verification database hotel_p08_checks_20261111; Redis DB 15; no existing bookings reset. The test API ran on localhost:5088 to avoid interfering with the normal localhost:5080 application.

- PASS **1 Search**: `200 {"checkIn":"2026-11-12","checkOut":"2026-11-14","rooms":[{"number":"R7","type":"Standard"},{"number":"R8","type":"Deluxe"}],"next":null}`
- PASS **2 Maya books**: `201 {"id":"R101","status":"Confirmed","notificationFailed":false}`
- PASS **3 Clash**: `409 {"title":"Unavailable","status":409,"detail":"The room is booked for at least one night of this stay."}`
- PASS **4 Invalid dates**: `400 {"title":"InvalidDates","status":400,"detail":"checkOut must be after checkIn."}`
- PASS **5 Search after booking**: `200 {"checkIn":"2026-11-12","checkOut":"2026-11-14","rooms":[{"number":"R8","type":"Deluxe"}],"next":null}`
- PASS **6 Cancel**: `204 null`
- PASS **7 Cancel again**: `404 {"title":"NotFound","status":404,"detail":"There is no confirmed reservation R101."}`
- PASS **8 Rebook before restart**: `201 {"id":"R102","status":"Confirmed","notificationFailed":false}`
- PASS **9 Search after process restart**: `200 {"checkIn":"2026-11-12","checkOut":"2026-11-14","rooms":[{"number":"R8","type":"Deluxe"}],"next":null}`
- PASS **10 Release verification room**: `204 null`
- PASS **Stale exercise: book**: `201 {"id":"R103","status":"Confirmed","notificationFailed":false}`
- PASS **Stale exercise: cached search**: `200 {"checkIn":"2026-11-12","checkOut":"2026-11-14","rooms":[{"number":"R7","type":"Standard"},{"number":"R8","type":"Deluxe"}],"next":null}`
- PASS **Stale exercise: booking still refused**: `409 {"title":"Unavailable","status":409,"detail":"The room is booked for at least one night of this stay."}`
- PASS **Stale exercise: cancel**: `204 null`
- PASS **Invalidation exercise: book**: `201 {"id":"R104","status":"Confirmed","notificationFailed":false}`
- PASS **Invalidation exercise: fresh search**: `200 {"checkIn":"2026-11-12","checkOut":"2026-11-14","rooms":[{"number":"R8","type":"Deluxe"}],"next":null}`
- PASS **Invalidation exercise: cancel**: `204 null`
- PASS **Invalidation exercise: room released**: `200 {"checkIn":"2026-11-12","checkOut":"2026-11-14","rooms":[{"number":"R7","type":"Standard"},{"number":"R8","type":"Deluxe"}],"next":null}`
