-- P11: apply to an existing database. Keys are retained for 24 hours by the cleanup job.
CREATE TABLE IF NOT EXISTS idempotency_keys (
    key text PRIMARY KEY,
    request_hash text NOT NULL,
    reservation_id text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);
