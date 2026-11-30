-- Module-owned tables: no cross-module foreign keys. P09 enforces overlapping-night correctness.
CREATE EXTENSION IF NOT EXISTS btree_gist;
CREATE SEQUENCE reservation_ids START 101;
CREATE TABLE rooms (
    number text PRIMARY KEY,
    type text NOT NULL
);
CREATE TABLE reservations (
    id text PRIMARY KEY,
    guest_name text NOT NULL,
    guest_email text NOT NULL,
    room text NOT NULL,
    check_in date NOT NULL,
    check_out date NOT NULL,
    status text NOT NULL CHECK (status IN ('Confirmed', 'Cancelled')),
    CHECK (check_out > check_in)
);
CREATE TABLE idempotency_keys (
    key text PRIMARY KEY,
    request_hash text NOT NULL,
    reservation_id text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);
INSERT INTO rooms VALUES ('R7', 'Standard'), ('R8', 'Deluxe');

ALTER TABLE reservations ADD CONSTRAINT reservations_no_overlap
    EXCLUDE USING gist (room WITH =, daterange(check_in, check_out, '[)') WITH &&)
    WHERE (status = 'Confirmed');
