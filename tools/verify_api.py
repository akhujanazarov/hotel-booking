"""P07/P08 live checks against a fresh, dedicated PostgreSQL database and Redis DB 15.

Set HOTEL_DB_CONNECTION first. This does not delete or reset a database.
Starts/stops only its own application processes. Outputs actual observations in docs/.
"""
import json
import os
from pathlib import Path
import subprocess
import time
from urllib.request import Request, urlopen
from urllib.error import HTTPError, URLError

ROOT = Path(__file__).resolve().parents[1]
BASE = 'http://localhost:5088'
SEARCH = '/rooms/availability?checkIn=2026-11-12&checkOut=2026-11-14'
evidence = []
process = None
log = None
assert os.environ.get('HOTEL_DB_CONNECTION'), 'Use a dedicated verification database connection.'

def request(method, path, body=None):
    data = None if body is None else json.dumps(body).encode()
    req = Request(BASE + path, data=data, method=method,
                  headers={} if body is None else {'Content-Type': 'application/json'})
    try:
        response = urlopen(req, timeout=30)
    except HTTPError as error:
        response = error
    with response:
        raw = response.read().decode()
        return response.status, json.loads(raw) if raw else None

def booking(room='R7', start='2026-11-12', end='2026-11-14'):
    return dict(guestName='Maya', guestEmail='maya@example.test', room=room, checkIn=start, checkOut=end)

def stop():
    global process, log
    if process:
        process.terminate()
        try:
            process.wait(timeout=15)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
        process = None
    if log:
        log.close()
        log = None

def start(cache, invalidate=True):
    global process, log
    stop()
    env = os.environ.copy()
    env.update(HOTEL_URL=BASE, HOTEL_CACHE='1' if cache else '0',
               HOTEL_INVALIDATE='1' if invalidate else '0',
               HOTEL_REDIS_CONNECTION='localhost:6379,defaultDatabase=15',
               Logging__LogLevel__Default='Warning')
    log = open(ROOT / 'docs/live-api.log', 'a', encoding='utf8')
    process = subprocess.Popen(['dotnet', str(ROOT / 'bin/Debug/net10.0/hotel-booking.dll')],
                               cwd=ROOT, env=env, stdout=log, stderr=log)
    for _ in range(200):
        if process.poll() is not None:
            raise RuntimeError('API failed to start; see docs/live-api.log')
        try:
            if request('GET', '/stats')[0] == 200:
                return
        except (URLError, ConnectionError):
            pass
        time.sleep(.1)
    raise TimeoutError('API startup timed out')

def check(name, method, path, status, body=None):
    actual, result = request(method, path, body)
    assert actual == status, (name, status, actual, result)
    evidence.append(f'- PASS **{name}**: `{actual} {json.dumps(result, separators=(",", ":"))}`')
    return result

def measure():
    raw = subprocess.check_output(['dotnet', str(ROOT / 'tools/Measure/bin/Debug/net10.0/Measure.dll'), BASE, '1000'],
                                  cwd=ROOT, text=True)
    return json.loads(raw)

try:
    start(False)
    search = check('1 Search', 'GET', SEARCH, 200)
    assert [r['number'] for r in search['rooms']] == ['R7', 'R8']
    first = check('2 Maya books', 'POST', '/reservations', 201, booking())
    check('3 Clash', 'POST', '/reservations', 409, booking(start='2026-11-13', end='2026-11-15'))
    check('4 Invalid dates', 'POST', '/reservations', 400, booking('R8', '2026-11-15', '2026-11-15'))
    search = check('5 Search after booking', 'GET', SEARCH, 200)
    assert [r['number'] for r in search['rooms']] == ['R8']
    check('6 Cancel', 'DELETE', '/reservations/' + first['id'], 204)
    check('7 Cancel again', 'DELETE', '/reservations/' + first['id'], 404)
    persisted = check('8 Rebook before restart', 'POST', '/reservations', 201, booking())
    start(False)
    search = check('9 Search after process restart', 'GET', SEARCH, 200)
    assert [r['number'] for r in search['rooms']] == ['R8']
    check('10 Release verification room', 'DELETE', '/reservations/' + persisted['id'], 204)
    before = measure()
    assert before['statsDifference']['databaseQueries'] == 2000, before
    start(True)
    after = measure()
    assert after['statsDifference']['databaseQueries'] == 2, after
    assert after['statsDifference']['cacheHits'] == 999, after

    # Keep the primed cache, suppress invalidation, and demonstrate safe refusal of stale booking.
    start(True, False)
    request('GET', SEARCH)
    stale_booking = check('Stale exercise: book', 'POST', '/reservations', 201, booking())
    stale = check('Stale exercise: cached search', 'GET', SEARCH, 200)
    assert 'R7' in [r['number'] for r in stale['rooms']], stale
    check('Stale exercise: booking still refused', 'POST', '/reservations', 409, booking())
    check('Stale exercise: cancel', 'DELETE', '/reservations/' + stale_booking['id'], 204)
    start(True)
    fresh_booking = check('Invalidation exercise: book', 'POST', '/reservations', 201, booking())
    fresh = check('Invalidation exercise: fresh search', 'GET', SEARCH, 200)
    assert [r['number'] for r in fresh['rooms']] == ['R8']
    check('Invalidation exercise: cancel', 'DELETE', '/reservations/' + fresh_booking['id'], 204)
    restored = check('Invalidation exercise: room released', 'GET', SEARCH, 200)
    assert [r['number'] for r in restored['rooms']] == ['R7', 'R8']
    (ROOT / 'docs/api-check.md').write_text('# P07/P08 live API verification\n\nObserved against PostgreSQL and Redis on this machine. Fresh dedicated verification database; no existing bookings reset.\n\n' + '\n'.join(evidence) + '\n', encoding='utf8')
    (ROOT / 'docs/measurements.json').write_text(json.dumps(dict(noCache=before, cacheAside=after), indent=2), encoding='utf8')
    lines = ['# Cache experiment · P08', '', 'Observed: 11 November 2026. Same two-room fixture and 1,000 sequential HTTP requests to 12–14 November. PostgreSQL 18 and Redis 8 in Docker. Counters cover overlap queries only.', '',
             '| Mode | Average ms | p95 ms | Total ms | Overlap queries | Hits | Misses |', '|---|---:|---:|---:|---:|---:|---:|']
    for label, row in [('No cache', before), ('Cache-aside, TTL 30 s', after)]:
        s = row['statsDifference']
        lines.append(f'| {label} | {row["averageMs"]:.3f} | {row["p95Ms"]:.3f} | {row["totalMs"]:.3f} | {s["databaseQueries"]} | {s["cacheHits"]} | {s["cacheMisses"]} |')
    lines += ['', '## Stale result', '', 'With invalidation explicitly disabled for the exercise: after Maya booked R7, the cached search still listed R7. A second booking returned 409 because Reserve checks PostgreSQL. See api-check.md for actual responses.', '',
              '## After invalidation', '', 'With invalidation enabled: booking made R7 disappear immediately; cancellation restored R7. Both date ranges and empty answers are also covered by the automated API tests.', '',
              '## Hot key and next bottleneck', '', 'If everyone searches 31 December–2 January, requests share one hot key. Cold expiry can cause simultaneous database misses (no single-flight in this lab). After search caching, booking writes and PostgreSQL become the next limit; scaling app instances alone does not solve it.', '',
              '## Limits', '', 'These are local sequential measurements, not a peak-load or production benchmark. Query reduction is an energy/work proxy; no watt-hour measurement was taken, so the proposed 20% energy target is not proven. Catalog loading, booking checks, writes, Redis commands and network overhead are excluded from the overlap-query counter. Raw observations: measurements.json.']
    (ROOT / 'docs/cache-experiment.md').write_text('\n'.join(lines) + '\n', encoding='utf8')
    print(json.dumps(dict(result='PASS', checks=len(evidence), measurements=dict(noCache=before, cacheAside=after)), indent=2))
finally:
    stop()
