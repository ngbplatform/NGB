ALTER TABLE platform_user_notification_preferences
    DROP CONSTRAINT IF EXISTS platform_user_notification_preferences_channel_check,
    DROP CONSTRAINT IF EXISTS ck_platform_notification_preferences_channel;

ALTER TABLE platform_user_notification_preferences
    ADD CONSTRAINT ck_platform_notification_preferences_channel CHECK (channel BETWEEN 1 AND 5);

-- An optional, opaque partition keeps pending work for other senders off the claim path.
-- Existing consumers do not need a partition or any change to the event envelope.
ALTER TABLE platform_outbox_consumer_state ADD COLUMN IF NOT EXISTS dispatch_partition bytea;

CREATE INDEX IF NOT EXISTS ix_platform_outbox_consumer_partition
    ON platform_outbox_consumer_state (dispatch_partition, next_attempt_at_utc, event_id)
    WHERE status IN (1, 4) AND dispatch_partition IS NOT NULL;

-- The reservation outlives individual snapshots during partial retention.
CREATE TABLE IF NOT EXISTS platform_communication_operations (
    id uuid PRIMARY KEY,
    actor_key text NOT NULL CHECK (length(actor_key) BETWEEN 1 AND 512),
    actor_user_id uuid,
    source_kind smallint NOT NULL CHECK (source_kind BETWEEN 1 AND 4),
    source_key text NOT NULL CHECK (length(source_key) BETWEEN 1 AND 512),
    request_key text NOT NULL CHECK (length(request_key) BETWEEN 1 AND 200),
    fingerprint text NOT NULL CHECK (length(fingerprint) = 64),
    object_kind smallint CHECK (object_kind BETWEEN 1 AND 3),
    object_type_code text CHECK (length(object_type_code) BETWEEN 1 AND 200),
    object_id uuid,
    object_version bigint,
    resend_of uuid,
    correlation_id uuid NOT NULL,
    causation_id uuid,
    created_at_utc timestamptz NOT NULL,
    CHECK (num_nonnulls(object_kind, object_type_code, object_id) IN (0, 3)),
    CHECK (source_kind <> 2 OR object_id IS NOT NULL),
    CHECK (source_kind = 2 OR resend_of IS NULL),
    UNIQUE (actor_key, source_kind, request_key)
);

CREATE INDEX IF NOT EXISTS ix_communication_operations_object
    ON platform_communication_operations (object_kind, object_type_code, object_id)
    WHERE object_id IS NOT NULL;

CREATE TABLE IF NOT EXISTS platform_communications (
    id uuid PRIMARY KEY,
    operation_id uuid NOT NULL REFERENCES platform_communication_operations(id),
    channel smallint NOT NULL CHECK (channel BETWEEN 2 AND 5),
    definition_code text NOT NULL CHECK (length(definition_code) BETWEEN 1 AND 200),
    template_code text NOT NULL CHECK (length(template_code) BETWEEN 1 AND 200),
    template_version text NOT NULL CHECK (length(template_version) BETWEEN 1 AND 128),
    subject text NOT NULL CHECK (octet_length(subject) <= 998),
    body_text text NOT NULL CHECK (octet_length(body_text) <= 262144),
    body_html text CHECK (octet_length(body_html) <= 1048576),
    sender_key text NOT NULL CHECK (length(sender_key) BETWEEN 1 AND 512),
    sender_name text,
    reply_to text,
    metadata jsonb NOT NULL DEFAULT '{}',
    created_at_utc timestamptz NOT NULL,
    CHECK (channel <> 2 OR body_html IS NOT NULL),
    CHECK (octet_length(metadata::text) <= 16384)
);

CREATE INDEX IF NOT EXISTS ix_communications_operation ON platform_communications (operation_id);

-- Outbox and original delivery identifiers deliberately survive independent pruning.
CREATE TABLE IF NOT EXISTS platform_communication_deliveries (
    id uuid PRIMARY KEY,
    communication_id uuid NOT NULL REFERENCES platform_communications(id) ON DELETE CASCADE,
    event_id uuid NOT NULL UNIQUE,
    deduplication_key text NOT NULL UNIQUE CHECK (length(deduplication_key) = 64),
    provider_code text NOT NULL CHECK (length(provider_code) BETWEEN 1 AND 100),
    recipient_kind smallint NOT NULL CHECK (recipient_kind BETWEEN 1 AND 5),
    recipient_id uuid,
    destination_key text NOT NULL CHECK (length(destination_key) = 64),
    recipient_name text,
    address text NOT NULL CHECK (length(address) BETWEEN 1 AND 2048),
    resend_of uuid,
    status smallint NOT NULL DEFAULT 1 CHECK (status BETWEEN 1 AND 6),
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    preparation_failures integer NOT NULL DEFAULT 0 CHECK (preparation_failures >= 0),
    claim_number integer NOT NULL DEFAULT 0 CHECK (claim_number >= 0),
    transmission_started boolean NOT NULL DEFAULT false,
    provider_id text,
    reason_code text CHECK (length(reason_code) <= 100),
    created_at_utc timestamptz NOT NULL,
    attempted_at_utc timestamptz,
    completed_at_utc timestamptz,
    CHECK ((status >= 4) = (completed_at_utc IS NOT NULL)),
    CHECK (NOT transmission_started OR status = 2),
    CHECK (completed_at_utc IS NULL OR completed_at_utc >= created_at_utc)
);

CREATE INDEX IF NOT EXISTS ix_communication_deliveries_message
    ON platform_communication_deliveries (communication_id, id);
CREATE INDEX IF NOT EXISTS ix_communication_deliveries_history
    ON platform_communication_deliveries (created_at_utc, id);
CREATE INDEX IF NOT EXISTS ix_communication_deliveries_recipient
    ON platform_communication_deliveries (recipient_id, created_at_utc, id) WHERE recipient_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_communication_deliveries_active
    ON platform_communication_deliveries (event_id, communication_id) WHERE status < 4;
CREATE INDEX IF NOT EXISTS ix_communication_deliveries_errors
    ON platform_communication_deliveries (completed_at_utc) WHERE status IN (5, 6);
CREATE INDEX IF NOT EXISTS ix_communication_deliveries_terminal
    ON platform_communication_deliveries (completed_at_utc, communication_id) WHERE status >= 4;

-- Pending, temporary, committed and deleting. Multiple committed bindings can share a generated object.
CREATE TABLE IF NOT EXISTS platform_communication_attachments (
    id uuid PRIMARY KEY,
    communication_id uuid REFERENCES platform_communications(id),
    owner_key text NOT NULL,
    object_kind smallint NOT NULL CHECK (object_kind BETWEEN 1 AND 3),
    object_type_code text NOT NULL,
    object_id uuid NOT NULL,
    attachment_id uuid,
    snapshot_id uuid,
    storage_key text NOT NULL,
    version_tag text,
    file_name text NOT NULL CHECK (length(file_name) BETWEEN 1 AND 255),
    content_type text NOT NULL CHECK (length(content_type) BETWEEN 1 AND 200),
    size_bytes bigint NOT NULL CHECK (size_bytes >= 0),
    binding jsonb NOT NULL,
    state smallint NOT NULL CHECK (state BETWEEN 1 AND 4),
    created_at_utc timestamptz NOT NULL,
    updated_at_utc timestamptz NOT NULL,
    CHECK (num_nonnulls(attachment_id, snapshot_id) = 1),
    CHECK ((state = 3) = (communication_id IS NOT NULL)),
    CHECK (attachment_id IS NULL OR state = 3)
);

CREATE INDEX IF NOT EXISTS ix_communication_attachments_message
    ON platform_communication_attachments (communication_id);
CREATE INDEX IF NOT EXISTS ix_communication_attachments_snapshot
    ON platform_communication_attachments (snapshot_id) WHERE snapshot_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_communication_attachments_cleanup
    ON platform_communication_attachments (updated_at_utc, id) WHERE state <> 3;
