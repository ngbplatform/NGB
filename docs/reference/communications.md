# Communications API and configuration

All routes require authentication. Use the [platform guide](/guides/communications)
to enable outbound delivery and register scenarios in your application.
The [delivery model](/architecture/communications) explains retries and recovery.

## Business endpoints

Use the `/api/communications` prefix with the Communications feature enabled.
File and delivery IDs are UUIDs. The server owns storage keys, HTML templates
and MIME generation.

| Method and path | Purpose |
| --- | --- |
| `GET /capabilities` | Resolve actions for query parameters `kind`, `typeCode` and `objectId` |
| `POST /prepare` | Resolve the source, recipient choices and editable drafts |
| `POST /attachments/generate` | Prepare an authorized private workbook |
| `GET` or `POST /attachments/{id}/download` | Read a temporary or committed file after authorization |
| `POST /preview` | Render recipients, content and files and return a confirmation token |
| `POST /send` | Confirm the preview and queue deliveries |
| `POST /history/search` | Search the current user's permitted scope |
| `GET /deliveries/{id}` | Read the saved content, accessible files and `canResend` |
| `POST /deliveries/{id}/resend-preview` | Resolve the current destination for a terminal business delivery |
| `POST /deliveries/{id}/resend` | Queue a copy of the saved message |

### Compose and confirm

Use `scenarios` for **Send Message** and `canViewHistory` independently for
**Communications**. Group scenarios by `channel` and display `channelLabel`.
Use `code` for the scenario identifier and `label` for its title. Respect
`subjectLabel`, `addressInputType` and `customRecipient`. The server resolves
private destinations and does not allow manual entry for them.

1. Send `target` (fields `kind`, `typeCode` and `id`) and `definition` (the
   scenario code) to `/prepare`. When `requiresPeriod` is true, include `from`
   and `to` as ordered `YYYY-MM-DD` dates. Keep the returned `version`,
   `recipients` and optional `manual` draft.
2. If `generatedFile` is true, `/attachments/generate` accepts the same input.
   Generate the file before preview when `generatedFileRequired` is true.
   Offer existing attachments only when both `allowsAttachments` and
   `canAttach` are true. Respect `maxAttachments` and `maxBytes`.
3. Send the prepare input as `scenario` to `/preview` alongside `version`,
   `recipients`, `attachments` (source attachment IDs, or `[]`) and optional
   `generatedFileId`. Each edit carries `recipientId`, `name`, `address`,
   `subject` and `message`. Show the returned preview for review.
4. Send the exact preview **input** as `request` to `/send`, together with the
   returned `confirmation` and a new non-empty UUID as `requestId`. For a
   resend, call `resend-preview` first and submit only `confirmation` and a
   new `requestId` to `resend`.

Both queue operations return HTTP 202 with `operationId`, `deliveryIds` and
`status`. After a lost response, retry the unchanged request with the same
`requestId`. A changed replay or stale preview can return HTTP 409. Reload
and review stale content before confirming a new operation.

The controller limits prepare, generation, history search and resend requests
to 16 KiB each, preview and send to 1 MiB each. Interactive drafts allow up to
100 recipients, 998 UTF-8 bytes per subject and 64 KiB of UTF-8 message text
per edit. The separate `CommunicationMessageLimits` for queued content allow
up to 10,000 recipients, 256 KiB of text, 1 MiB of HTML and 8 KiB of metadata.

### Search history

Post `{}` for the newest deliveries first. Supply `ascending: true` for oldest
first. Filter by `target` or `typeCode`, `channel`, `status`, `source`,
`sender`, `template`, `provider` and `hasFiles`. Use `search` for a subject,
recipient name or public address. Creation timestamps use an inclusive
`fromUtc` and exclusive `untilUtc`. Send UTC timestamps with a `Z` suffix.

The response includes up to 50 `items`, `nextCursor`, `options` and optional
`targetDisplay`. Pass `nextCursor` as `cursor` until it is null. Start over
when the user, sort direction or any filter changes.

Use values and labels from `options.channels`, `options.statuses`,
`options.sources` and `options.recordTypes`. Record types come from accessible
metadata with a display name and either a registered scenario or visible
past deliveries. History options can include channels that are unavailable
for new sends.

## Permissions

| Action | Required access |
| --- | --- |
| Send from a record | Object `view` and `send_communication`, an eligible record, scenario and available provider |
| Enter a manual recipient | Additionally, `send_communication_to_custom_recipient` and support from both scenario and channel |
| Read history | `system.communications.view`. By default users see their own business sends and their own Work Center and task deliveries. Business records also require `view` and `view_communications`. |
| Include other users' deliveries | Additionally, `system.communications.view_all`. Business record access still applies. |
| Include background job alerts | `system.communications.view` and `system.communications.view_system`. This scope is independent of `view_all`. |
| Resend | History access, `system.communications.resend`, current send and file access, and a terminal business delivery with an available scenario and provider |

Check Print for print workbooks and View, Execute and Export for reports.
Source attachments require the Attachments feature and read access. Upload
also requires create access. Active administrators receive registered
permissions. Deployment flags apply to administrators too.

## Delivery preferences

`GET` and `PUT /api/me/notification-preferences` retain the InApp contract.
`GET` and `PUT /api/me/delivery-preferences` cover InApp and available external
channels for the current user's roles. The latter routes return HTTP 404 when
Communications is disabled or the host lacks `IDeliveryPreferences`.

Send a `preferences` array with up to 500 distinct changed pairs per PUT.
Each entry contains `code`, `channel`, `isEnabled` and the observed `version`
from GET, including zero. Respect `isMandatory`, `userCanDisable` and
`unavailableReason`. Reload after HTTP 409. Each batch commits independently.

## Environment defaults

These variables are inputs to the sample Compose files and the application
template. Compose maps them to .NET configuration in each host. For direct
hosting, set `FeatureManagement__Communications` in API and Jobs. Use
`Communications__Bucket`, `Communications__Email__FromAddress`,
`Communications__Smtp__Host` and the corresponding nested keys below.

Keep the sender, provider, bucket and attachment limits consistent across
hosts. Pass `Communications__Smtp__Username` and `Communications__Smtp__Password`
only to Jobs. For authenticated SMTP, set `Communications__Smtp__UsernameConfigured`
and `Communications__Smtp__PasswordConfigured` to `true` in the API. Compose
derives these indicators from the presence of the credentials.

For file storage, both hosts use the `Attachments:MinIO` connection.
Use a distinct private bucket for generated workbooks. The supplied initializer
accepts 3–63 lowercase letters, digits and hyphens, starting and ending with
a letter or digit.

### Feature, storage and SMTP

| Variable or group | Default and behavior |
| --- | --- |
| `FEATURE_COMMUNICATIONS` | `false`. Applies to API, Jobs and the MinIO initializer. |
| `MINIO_COMMUNICATIONS_BUCKET` | `ngb-communications`, distinct from the source attachment bucket |
| `COMMUNICATIONS_EMAIL_PROVIDER` | `Smtp` for the built-in adapter |
| `COMMUNICATIONS_SMTP_HOST`, `COMMUNICATIONS_EMAIL_FROM_ADDRESS` | Both empty by default. Email is unavailable if either is missing. |
| `COMMUNICATIONS_SMTP_PORT`, `COMMUNICATIONS_SMTP_SECURITY` | 587 (1–65,535) and `StartTls`. `SslOnConnect` is also supported. |
| `COMMUNICATIONS_SMTP_USERNAME`, `COMMUNICATIONS_SMTP_PASSWORD` | Empty by default. Both are required unless anonymous mode is enabled. |
| `COMMUNICATIONS_SMTP_ANONYMOUS` | `false`. Anonymous mode rejects configured credentials. |
| `COMMUNICATIONS_EMAIL_FROM_NAME`, `COMMUNICATIONS_EMAIL_REPLY_TO` | Optional display name and reply address |
| `COMMUNICATIONS_SMTP_CONNECT_TIMEOUT_SECONDS` | 15 (1–900) |
| `COMMUNICATIONS_SMTP_STREAM_TIMEOUT_SECONDS`, `COMMUNICATIONS_SMTP_FINAL_RESPONSE_TIMEOUT_SECONDS` | 60 each (1–900) |

### Delivery limits

Jobs reads dispatch settings from `Communications:<channel>`. The supplied
Compose files expose email settings. The overall timeout includes preparation
and can expire before a longer SMTP stage timeout.

| Variable | Default and range |
| --- | --- |
| `COMMUNICATIONS_EMAIL_TIMEOUT_SECONDS` | 60 (1–900) |
| `COMMUNICATIONS_EMAIL_BATCH_SIZE` | 20 (1–100) |
| `COMMUNICATIONS_EMAIL_PARALLELISM` | 4 (1–32) |
| `COMMUNICATIONS_EMAIL_POLL_INTERVAL_SECONDS` | 2 (1–300) |
| `COMMUNICATIONS_EMAIL_MAX_ATTEMPTS` | 5 including the first attempt (1–20) |
| `COMMUNICATIONS_EMAIL_RATE_LIMIT_PER_MINUTE` | 0 disables the per-process limit (0–100,000) |
| `COMMUNICATIONS_EMAIL_MAX_ATTACHMENTS` | 10 files (0–100) |
| `COMMUNICATIONS_EMAIL_MAX_ATTACHMENTS_SIZE_BYTES` | 15,728,640 raw bytes total (0–104,857,600) |

### Job notifications

Jobs reads `Communications:JobNotifications`. The built-in notifier requires
an available email provider and leaves an existing custom `IPlatformJobNotifier`
in place. It reports unsuccessful runs and successful runs with a nonzero
`problem` or positive `problem_count` counter. The two switches below
control cancelled runs and runs skipped because of overlap.

| Variable | Default and behavior |
| --- | --- |
| `COMMUNICATIONS_JOB_NOTIFICATIONS_ENABLED` | `false` |
| `COMMUNICATIONS_JOB_NOTIFICATION_RECIPIENTS` | Empty. When enabled, supply 1–100 unique valid mailboxes separated by commas. |
| `COMMUNICATIONS_JOB_NOTIFICATIONS_INCLUDE_CANCELLED` | `false` |
| `COMMUNICATIONS_JOB_NOTIFICATIONS_INCLUDE_SKIPPED_OVERLAP` | `false` |

### Retention and cleanup

Jobs reads `Communications:RetentionDays` and `Communications:Maintenance`.

| Variable | Default and behavior |
| --- | --- |
| `COMMUNICATIONS_RETENTION_DAYS` | 365 days from last terminal completion (0–36,500). Zero disables history pruning. |
| `COMMUNICATIONS_MAINTENANCE_TEMPORARY_AGE_HOURS` | 24 (1–8,760) |
| `COMMUNICATIONS_MAINTENANCE_BATCH_SIZE` | 100 (1–1,000) |
| `COMMUNICATIONS_MAINTENANCE_BATCHES_PER_RUN` | 10 (1–100) |
| `COMMUNICATIONS_MAINTENANCE_INTERVAL_MINUTES` | 60 (1–1,440). The interval must evenly divide an hour or consist of whole hours that evenly divide a day. |

At the default hourly interval, each cleanup pass can examine up to 100 rows
per batch × 10 batches per run × 24 runs per day, or 24,000 rows per day.
History pruning and file cleanup have separate budgets. Actual throughput
depends on the database and storage. Waiting messages do not expire.
