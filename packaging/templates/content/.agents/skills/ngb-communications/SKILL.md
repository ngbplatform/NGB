---
name: ngb-communications
description: Configure outbound NGB notifications and business messages, channel selection, recipients, print attachments, delivery history, explicit resend and provider integration.
---

Read [Communications](../../../ai/vendor/references/communications.md) and [Security](../../../ai/vendor/references/security.md).
Identify the source, authorized recipient relationship, display fields, output
and confirmation required by the user. Keep manual addresses separately authorized.

1. Register a definition, embedded JSON and a scoped scenario. Include an HTML
   shell only when the channel requires it. Contribute a workbook only for
   an authorized print or report projection on a channel that supports files.
2. Compose the same logical provider in API and Jobs. Keep credentials in Jobs.
   For Work Center, preserve In-App behavior and opt in per definition.
3. Use the shared Send Message action and the scenario metadata returned for
   the current record. Use the history response for record type options.
   Keep private destinations on the server. Preserve the existing confirmation,
   outbox and resend flow.
4. Exercise both administrator paths, ordinary roles, revoked permissions,
   modified previews, duplicate requests, failed handoff, recovery and unchanged
   XLSX bytes. Use isolated storage and a local SMTP fixture.
5. Run the application's build and test profiles and check the coverage reports
   for 100% of backend and frontend code, including negative cases. Missing
   artifacts or an empty test plan leave the change unverified.
