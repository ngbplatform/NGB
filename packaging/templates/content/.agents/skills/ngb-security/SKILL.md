---
name: ngb-security
description: Configure NGB Keycloak identity, registered permissions, administrator roles, feature flags and matching API/UI access checks.
---

Use for an authorized identity/access change or permission-sensitive feature.
Do not change business permissions to make an MCP or Assistant scenario pass.

For demo generation, provision a readable invented identity, active platform user
and role assignment for every employee role, including Administrator. This is a
Kit responsibility, not a required addition to the business specification. Follow
[demo identity and acceptance rules](../../../ai/vendor/references/application-generation.md#demo-identities).

1. Read [security contracts](../../../ai/vendor/references/security.md). Identify the existing
   authorized service, capability keys, record scope and optional feature flag.
2. Register new permission definitions through the public contract and preserve
   explicit administrator role codes. Display names never determine administration.
3. Enforce backend access and align navigation/action availability with it.
   Keep inactive-user and feature checks independent of administrator capability.
4. Test anonymous, limited user, active linked administrator, trusted `ngb-admin`
   without a platform record, inactive user and disabled feature where applicable.
   Exercise the protected operation for both administrator identities. An active
   bootstrap administrator has `IsBootstrapAdmin = true` and an empty `Permissions` list.
   For [browser test users](../../../ai/vendor/references/testing.md#test-identities) created
   through `POST /api/security/users`, supply nonempty `firstName` and `lastName`.
   A `displayName` alone can leave sign-in waiting for Keycloak profile completion.
   Use a separate context per actor and that actor's `signIn` headers for
   [direct API requests](../../../ai/vendor/references/testing.md#authenticated-playwright-requests).
   Distinguish unauthenticated requests (401) from missing permissions (403).
   Check the returned `access` data and fetch capability metadata with the
   same actor's headers before `page.goto`. Verify the editor controls separately.
5. Run `node infrastructure/ngb.mjs test --profile integration` and
   `node infrastructure/ngb.mjs test --profile e2e` against disposable identity/storage.

Done: existing administrators can use new capabilities without manual grants,
unauthorized calls fail at the backend, and UI results match the access contract.

For Where used, verify target View and ViewWhereUsed and source View with an ordinary reader and an administrator. Search and paged results must follow the same visibility as the editor. See [document and catalog references](../../../ai/vendor/references/documents.md).
