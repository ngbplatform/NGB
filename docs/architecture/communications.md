# Communications

Communications is the platform service for outbound messages. Applications
define which business events and records can produce messages, how to resolve
recipients and what content they can see. NGB handles authorization for
interactive sends, durable queueing, delivery attempts and searchable history.

Set `FeatureManagement:Communications` in the API and Jobs hosts to enable
external delivery. The default is `false`. Work Center can deliver In-App
notifications independently.

## How a channel becomes available

Register a `CommunicationProvider` for a channel in API and Jobs, and one
matching sender in Jobs. The provider's `ChannelLabel` controls its display
name. A provider alone does not make every record eligible for sending.

| Producer | How it opts in |
| --- | --- |
| Business record | A `CommunicationDefinition` binds a scenario to an object kind, type code and channel. `ICommunicationService` prepares, previews and confirms the send. |
| Work Center | A notification declares `ExternalChannels`. The runtime checks applicable roles, per-channel settings and usable destinations. A task can explicitly link a notification through `CreationNotificationCode`. |
| Background job | The optional job notifier queues problem reports to configured operator mailboxes. |
| Application service | A trusted producer can use `ICommunicationQueue` for authorized Work Center, task or job events. |

The record menu uses the [capabilities response](/reference/communications#compose-and-confirm).
Available scenarios share a single **Send Message** entry across channels.
The **Communications** entry opens the same history as the sidebar with the
record filter applied. For a type with a registered scenario, users with
history access can open the page before the first send. For a type without
a scenario, the record must have a delivery visible to the user.
The global **Record type** filter also considers visible historical deliveries
so users can find messages after a scenario is retired.

## Ownership and authorization

The application supplies the scenario definition, recipient projection, packaged
templates and optional workbook generator. The API delegates to application
services. Runtime resolves the current actor and source, renders the preview and
checks recipient and file permissions. The PostgreSQL adapter persists the
operation, snapshots, deliveries, file bindings and outbox consumer
entries in a single transaction. Background Jobs owns delivery, maintenance
and the local provider health check. MailKit and MimeKit stay in the SMTP
adapter. No message is sent during object posting or an HTTP request.

An operation reserves its caller, source kind and request key. A matching repeat
returns the saved receipt. Changes to a confirmed business request conflict.
For automated notifications the producer authorizes the recipients and
assigns a stable event key. Replaying that event for the same source and
channel returns the original receipt even if the current contact list has
changed. A new notification requires a new event key. This guarantee lasts
while the operation is retained.

Each immutable content variant can have multiple deliveries. Each delivery
has one recipient, event and Message-ID. The outbox payload contains the
delivery ID. Addresses, body, attachments and provider credentials stay
outside that payload.

Runtime translates history filters and the validated cursor into a typed
`DeliveryHistoryQuery`. The PostgreSQL reader uses the scope and seek position
from that query. `HistoryQuery` and `SearchAsync` remain available for existing
repository consumers.

After file reads, the send transaction locks the sender's platform account and
access version before reserving a new operation. An inactive account, a new
identity binding or a changed version invalidates that authorization. An active
Keycloak administrator can also send before a platform user exists.

The initial commit authorizes automatic attempts. User-initiated history,
download and resend check current permissions. A resend creates a new operation
linked to the prior delivery, using the original rendered content. The current
address and sender can differ. Generated files use a private bucket and a
SHA-256 digest. Original Ready attachments use their sealed keys. Cleanup of
communications must never delete an original attachment.

## Recovery

The outbox consumer state has an optional `dispatch_partition` column.
Communications derives this opaque value from the consumer, provider code and
logical sender. The partial index keeps a backlog for an unavailable sender
out of the normal polling path. A credential rotation keeps the partition.
Work Center leaves the column empty. Schedule the migration with enough time
to build an index on the existing outbox state table.

Workers claim due events using short transactions and `SKIP LOCKED`. They check
expired leases first, including uncertain handoffs from a previous sender.
Only the remaining batch capacity is available for new deliveries. A durable
transmission marker precedes the external handoff. Both the marker and result
require the current outbox claim number. After a 30-minute stale lease, an
unmarked delivery can be reclaimed. A marked one becomes `Unknown`. An expired
owner cannot overwrite a newer result. A crash between marking and transmitting
can therefore leave an unsent message in `Unknown`. SMTP cannot guarantee
exactly-once delivery across this boundary.

| Delivery | Outbox | Operator interpretation |
| --- | --- | --- |
| Queued | Pending | Waiting for a compatible worker |
| Processing | Processing | Claimed, possibly transmitting |
| RetryScheduled | Failed with a next attempt | Temporary failure, unavailable provider or authentication pause |
| Accepted | Completed | The provider accepted the handoff. Receipt by the addressee is unconfirmed. |
| Failed | DeadLetter | Permanent rejection or exhausted attempt budget |
| Unknown | DeadLetter | Possible handoff, no automatic retry |

The default email budget includes the first attempt and four retries. Safe
retries use exponential backoff with jitter, starting around 15 seconds and
bounded by one hour. Temporary preparation failures have a separate budget.
Authentication rejection pauses the worker's channel without spending a
delivery attempt. Correct the credentials and restart affected workers.
Three `ProviderUnavailable` or `Unknown` provider outcomes without an intervening
successful connection open the local circuit for 60 seconds. One probe can
reopen it or resume normal operation. A provider's explicit temporary or
permanent refusal demonstrates connectivity even when the message fails.

The `communications.maintenance` job handles temporary uploads and terminal
history separately. It retains the operation until its final snapshot is
removed. An incomplete delivery prevents pruning its snapshot. Cleanup can
delete a generated object only after its final committed binding is released.
Queued and blocked work has no expiry or cancellation action.

See the [operator and user guide](/guides/communications) and
[API reference](/reference/communications).
