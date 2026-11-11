-- Apply to an existing P08 database with psql -v ON_ERROR_STOP=1.
-- Stops on conflicting historical bookings; never deletes or silently cancels them.
BEGIN;
LOCK TABLE reservations IN ACCESS EXCLUSIVE MODE;
CREATE EXTENSION IF NOT EXISTS btree_gist;
CREATE SEQUENCE IF NOT EXISTS reservation_ids START 101;
-- Use max numeric ID, not count: rows may have been deleted and sequence gaps are valid.
SELECT setval('reservation_ids', GREATEST(
    101,
    COALESCE((SELECT max(substring(id from 2)::bigint) + 1 FROM reservations WHERE id ~ '^R[0-9]+$'), 101),
    (SELECT last_value + CASE WHEN is_called THEN 1 ELSE 0 END FROM reservation_ids)
), false);
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'reservations_no_overlap'
                   AND conrelid = 'reservations'::regclass) THEN
        ALTER TABLE reservations ADD CONSTRAINT reservations_no_overlap
            EXCLUDE USING gist (room WITH =, daterange(check_in, check_out, '[)') WITH &&)
            WHERE (status = 'Confirmed');
    END IF;
END $$;
COMMIT;
