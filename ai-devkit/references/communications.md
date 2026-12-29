# Outbound communications

Target NGB 3.7.0. Inspect the [provider contracts](contracts/NGB.Platform.Communications.json),
[SMTP adapter](contracts/NGB.Platform.Communications.Smtp.json),
[services](contracts/NGB.Platform.Application.Abstractions.json) and
[runtime](contracts/NGB.Platform.Runtime.json).

## Deployment

Apply platform migrations before enabling the API and Background Jobs together.
The starter sets FEATURE_COMMUNICATIONS=false. Supply a dedicated private
MINIO_COMMUNICATIONS_BUCKET, COMMUNICATIONS_SMTP_HOST, port, security mode,
COMMUNICATIONS_EMAIL_FROM_ADDRESS and credentials through private configuration.
Choose StartTls or SslOnConnect. Allow anonymous delivery only when the server
requires it and both credentials are absent. Register AddNgbSmtp before
AddNgbCommunicationsApi and AddNgbCommunicationWorker in the respective hosts.
Configure AddNgbMinioCommunications in both hosts. The API only needs credential
presence indicators. Never log request bodies, destinations, snapshots or secrets.

The built-in transport is SMTP. SMS, Push and Messenger need an application
provider, a typed sender in Jobs and a destination resolver for user delivery.
Keep one provider per channel and one send attempt per call. Support multiple
device keys for Push and a single destination per user for Messenger.
An active non-email channel declared by Work Center requires exactly one
ICommunicationDestinationResolver at API startup. Only Email supports files.
Use ICommunicationQueue from Application.Abstractions for trusted automatic
notifications with authorized recipients. Reuse the same source, event key
and channel for retries. Use ICommunicationService for confirmed business
messages and resends.

Inbound mail, PDF generation, scheduled report delivery and automatic discovery
of arbitrary Email fields are outside this feature.

## Business scenarios

Register CommunicationDefinition with a stable code, object kind, type code,
channel and resource owner. Embed a JSON resource with code, subject, message
and htmlResource. Use a reviewed shell with one {{Message}} slot. Register a
scoped ICommunicationScenario with the same code. Project only recipient-safe
values. Resolve the relationship under current permissions and lock the contact
on confirmation. Use ICommunicationWorkbook with IDocumentWorkbookService for
a posted document or IExternalReportDownloadService for a filtered report.
Exclude internal notes, arbitrary payload and action metadata from all outputs.

Require view and send_communication per object type. Grant
send_communication_to_custom_recipient separately. Keep print, export and
attachment read permissions independent. History needs system.communications.view
and view_communications on the source. Additional scopes are view_all and
view_system. Manual resend requires resend, fresh source and recipient checks,
a preview and explicit confirmation. Warn about possible duplicate receipt
after Unknown. The saved body and committed files remain immutable.

## Compatibility and operations

Keep NotificationChannel and the legacy preferences endpoint In-App only.
Use NotificationDeliveryChannel and the optional delivery preferences gateway
for multiple channels. Set ExternalChannels on each eligible Work Center
definition. No default business email is inferred. Preserve custom 3.6.0
WorkCenterGateway implementations and exercise both endpoints during upgrade.

Expect Accepted only after provider confirmation. An uncertain handoff becomes
terminal Unknown. Authentication rejection pauses delivery until operator
reconfiguration and worker restart. Changing the provider or sender leaves
pending work blocked until that identity is restored. Queue entries have no
expiry and no cancellation action. Retention affects terminal history only.
Monitor Communications Delivery and the NGB Communications dashboard, then
exercise a local TLS fixture, rollback, concurrent duplicates, stale claims,
storage failure and access revocation. Verify MIME and XLSX content directly.
Record 100% backend and frontend coverage for application code in the acceptance report.
