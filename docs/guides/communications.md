# Send and operate outbound communications

Use Communications to send a reviewed message from a saved record, deliver
Work Center notifications or alert operators about background jobs.
The platform provides the composer, delivery queue and history. Your
application supplies the scenarios, recipients and channel configuration.

| Goal | Where to start |
| --- | --- |
| Enable delivery in an application | [Configure the API and Jobs hosts](#configure-and-deploy) |
| Let users send from a record | [Register a scenario](#add-a-scenario) and [configure a channel](#add-a-channel) |
| Notify users about events | [Work Center preferences](#work-center-preferences) |
| Alert operators about job outcomes | [Job notifications](/reference/communications#job-notifications) |
| Investigate a delivery | [Find a delivery](#find-a-delivery-or-send-a-copy) or [diagnose a queue](#diagnose-a-queue) |

## Send from a record

The application registers a scenario for a record type and a channel.
**Send Message** appears when the record, your permissions and the available
providers allow at least one scenario. The same action serves every channel.

1. Save changes to the record. A document must be posted. Records marked for
   deletion cannot be used for a new send. Open **More → Send Message**.
2. If several channels are available, choose **Channel**. A single channel is
   selected automatically. Choose **Scenario** and enter **From** and
   **Through** when requested. Changing channel discards the current draft.
3. Select **Prepare**. Check the recipients, edit the message for each one and
   review any subject or title. **Add recipient** is available only when the
   scenario and your permissions allow manual entry.
4. For email, select permitted files or choose **Generate XLSX** when offered.
   **Upload and Attach** adds a permanent attachment to the record even if you
   close the composer without sending. A generated workbook is stored separately.
5. Select **Preview**. Review each recipient's rendered message and download
   the files to check their contents. Use **Edit** for changes, then preview
   again. Select **Confirm and queue** once.

The receipt identifies queued work. If the reply is lost, retry the same
confirmation in the open composer or check history before starting a new send.

## Find a delivery or send a copy

Open **Communications** in the sidebar for all deliveries you can see. From
**More → Communications**, the same page opens with the current record
selected. Choose **Clear record filter** to broaden the search. Under
**More filters**, **Record type** lists accessible types with registered
scenarios or visible history. It can include a type before its first send.
The **All sources** filter distinguishes business records, Work Center, tasks
and background jobs.

The two record actions are independent. **Send Message** requires an available
scenario and channel. Users with history access can still see past deliveries
when a provider is unavailable or a scenario has been retired. If neither
action is available, the record menu omits the group.
See [permissions](/reference/communications#permissions).

Open a row to see **Delivery details**. **Accepted** means the provider accepted
the message. Inbox delivery is unconfirmed. **Unknown** means the provider may
have received it. Check with the recipient or provider before sending a duplicate.
Where **Resend** is available, review the current destination and select
**Confirm resend**. This queues another copy of the original content and files.
Start a new message to change the content.

## Work Center preferences

Open **Work Center preferences** to see notifications for your roles.
Each notification can offer several channels. Choose the optional channels
independently and save. Required channels stay enabled. Correct a missing
or invalid profile email before enabling email. After a conflicting edit,
select **Reload preferences**, review and save again.

## Configure and deploy

External delivery is off by default. For an existing deployment, follow
the [upgrade instructions for your installed release](/architecture/external-app-upgrades#compatibility-and-supported-transitions)
before enabling it. Back up PostgreSQL and existing private buckets together.
Test restore in an isolated environment with outbound access disabled.

1. Apply the platform migrations with the application's Migrator and deploy
   matching API and Jobs binaries. Preserve application-owned registrations
   and custom gateway methods.
2. Register the provider in both hosts and its sender in Jobs. For record
   messages, register the [scenario](#add-a-scenario) in the API. Keep
   `FEATURE_COMMUNICATIONS=false` while checking existing In-App preferences,
   roles, pending jobs and attachments.
3. [Configure the selected provider](/reference/communications#environment-defaults).
   For SMTP, set the authorized From address and TLS endpoint in both hosts.
   Supply SMTP credentials only to Jobs. For generated workbooks, configure
   the [MinIO connection](/architecture/attachments-and-notes#outbound-communications)
   and a private bucket in both hosts. Keep secrets outside version control.
4. Set `FEATURE_COMMUNICATIONS=true` in Compose. Run the MinIO initializer
   with the same settings and verify the private bucket before accepting traffic.
   Recreate the API and Jobs containers with the updated environment. For direct
   hosting, set `FeatureManagement:Communications` in both hosts and restart them.
   Reload the UI and verify **Communications Delivery** in Jobs and Watchdog.
   A healthy worker can have no provider configured. Exercise the configured
   scenario or notification with a controlled recipient and check history.
   Health checks never submit mail.
5. Verify backups and retention after the deployment. Restrict access to
   communication tables and bucket backups as they contain personal data.
   Disabling the feature leaves the data and pending work intact. Restore
   matching database and object versions together in disaster recovery.

## Diagnose a queue

Look at the **NGB Communications** dashboard when OTLP export is enabled.
Use maximum depth across replicas sharing a database. Compare oldest ready
age with the local rate limit and deferred retries. Jobs samples the queue
every 30 seconds. Recent **Failed** and **Unknown** outcomes degrade health
for 15 minutes. Their history follows the separate retention policy. Investigate
missing samples for more than two minutes, expired claims, missing queue entries
and overdue ready work. See [metrics and health thresholds](/reference/observability#communications)
and [delivery recovery](/architecture/communications#recovery).

On authentication rejection, correct credentials in the secret store and
restart every affected Jobs process. Preserve the logical provider and From
identity when rotating credentials. A changed provider or sender blocks
previous work until the original identity is available again. Monitor backlog
and disk usage while blocked. A process-local rate limit of 60 permits up to
120 starts per minute with two processes. Separate applications sharing an
SMTP account need a coordinated allocation.

## Add a scenario

Register a `CommunicationDefinition` for a specific object kind, type code
and channel. Pair its stable code with a scoped `ICommunicationScenario`.
Embed the JSON resource with matching `code` and a `message`. Follow
`ExternalChannelAttribute.For` for subject and HTML requirements. Email
requires a subject and an HTML shell with one <code v-pre>{{Message}}</code>
slot. Omit the HTML resource for other channels. Project only recipient-safe
data and recheck the contact when confirming.

For a workbook, register `ICommunicationWorkbook` with the same code and use
`IDocumentWorkbookService` with the authorized print template. For a report,
use `IExternalReportDownloadService` and remove internal fields and actions
from every output row.

The shared editor reads [record capabilities](/reference/communications#compose-and-confirm)
to decide which actions, fields and files to offer. A custom editor should
read the same response. Keep record codes, channel names and business rules
out of shared menu logic.

## Add a channel

SMTP is the built-in email transport. The generated starter includes these
registrations. For a custom host, keep the provider registration before the
API or worker registration.

**API host**

```csharp
builder.Services.AddNgbSmtp(builder.Configuration, worker: false);
builder.Services.AddNgbCommunicationsApi(builder.Configuration);
```

**Jobs host**

```csharp
builder.Services.AddNgbSmtp(builder.Configuration, worker: true);
builder.Services.AddNgbCommunicationWorker(builder.Configuration);
```

Both hosts use `AddNgbMinioCommunications` for private workbook storage.
When using a different transport, supply the corresponding provider and
sender through your application's registrations.

Each channel needs a matching `CommunicationProvider` in both hosts and
one scoped sender in Jobs. Set `ChannelLabel` for a custom
display name. Keep the channel identifier stable. All channels share
**Send Message**. The composer lists channels from the record's available scenarios.

| Channel | Jobs sender | Destination |
| --- | --- | --- |
| Email | `IEmailSender` | Mailbox. Only this channel can carry attachments. |
| SMS (`Sms`) | `ISmsSender` | Phone number |
| Push | `IPushNotificationSender` | Private device keys. A user can have multiple devices. |
| Messenger | `IMessengerSender` | One private destination per user, for example an application-supplied Slack integration |

For Work Center, declare `ExternalChannels` on the notification definition.
Email uses the platform account address. For each active non-email channel
used by these definitions, the API requires exactly one
`ICommunicationDestinationResolver`. Record scenarios resolve their own recipients.

Return a `CommunicationAttempt` with the provider outcome for each handoff.
Implement `ICommunicationDiagnosticCodes` on the sender to retain only fixed,
non-sensitive diagnostic codes. Test with a local provider fixture, including
uncertain handoffs and permission denials.

## Scenarios in the sample applications

These examples illustrate choices an application makes when it registers
a scenario. Each uses the same composer and delivery history.

| Application and record | Email scenario | Example of application-specific behavior |
| --- | --- | --- |
| Equipment Inspection · Inspection | **Send Inspection Report** | The AI Development Kit example includes the definition, embedded resources and a print workbook. |
| Property Management · Lease | **Tenant Statement** (`pm.tenant_statement`) | Choose a period and generate the XLSX before preview. The report requires View, Execute and Export. |
| Property Management · Lease | **Payment Reminder** (`pm.payment_reminder`) | The closing balance must be positive as of the current UTC day. `PropertyManagement:Currency` defaults to `USD`. |
| CRM · Quote | **Commercial Proposal** (`crm.commercial_proposal`) | The quote needs an amount and currency. A visible active contact supplies the address. Authorized users can add a manual recipient. The optional print XLSX requires Print. |

Both Lease scenarios resolve one primary tenant and require access to the
Party record and permission to execute the Tenant Statement report. Agency
Billing and Trade ship without registered business message scenarios.

CRM also illustrates a separate use of email. Sales representatives can
opt into **Lead qualified** and **Opportunity won** in Work Center preferences.
Those settings apply to notifications independently of sending from a Quote.
