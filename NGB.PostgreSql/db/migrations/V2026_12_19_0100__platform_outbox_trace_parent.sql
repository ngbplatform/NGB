-- Existing events have no producer context. Accept only our own definition
-- when the complete platform DDL is replayed on an initialized database.
DO $migration$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM pg_attribute
        WHERE attrelid = 'public.platform_outbox_events'::regclass
          AND attname = 'trace_parent'
          AND NOT attisdropped
    ) THEN
        IF NOT EXISTS (
            SELECT 1
            FROM pg_attribute
            WHERE attrelid = 'public.platform_outbox_events'::regclass
              AND attname = 'trace_parent'
              AND atttypid = 'text'::regtype
              AND NOT attnotnull
              AND NOT atthasdef
              AND NOT attisdropped
              AND col_description(attrelid, attnum) = 'NGB outbox W3C producer traceparent'
        ) THEN
            RAISE EXCEPTION 'Conflicting platform_outbox_events.trace_parent column';
        END IF;
    ELSE
        ALTER TABLE public.platform_outbox_events ADD COLUMN trace_parent text NULL;
        COMMENT ON COLUMN public.platform_outbox_events.trace_parent IS 'NGB outbox W3C producer traceparent';
    END IF;
END
$migration$;
