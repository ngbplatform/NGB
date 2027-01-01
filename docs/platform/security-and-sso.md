---
title: Security and SSO
description: Security and SSO overview for NGB local and demo environments.
---

# Security and SSO

<div class="doc-badge-row">
  <span class="doc-badge doc-badge--verified">Verified</span>
  <span class="doc-badge doc-badge--inferred">Inferred</span>
</div>

NGB integrates Keycloak with the API and interactive hosts. Each deployment
configures its own realm, clients, issuer and redirect URLs. Application
permissions are evaluated separately from sign-in.

## Example local topology

The Property Management example uses `docker-compose.pm.yml`, `.env.pm` and
`NGB.PropertyManagement.Api/Program.cs` to configure these components.

- one realm for the local demo environment;
- separate clients for API, web, background jobs, watchdog, and tester;
- the API host configured against a Keycloak issuer;
- the web client configured with Keycloak realm, client id, and redirect URLs.

## Platform responsibility versus vertical responsibility

The platform is responsible for:

- SSO integration shape;
- auth middleware wiring in hosts;
- shared conventions around issuer/client configuration.

The vertical solution remains responsible for:

- which business capabilities are exposed;
- role naming and authorization policy specifics;
- domain-level permission checks.

## Practical local-development notes

For local development, keep these aligned:

- Keycloak realm name;
- client ids for each host;
- issuer URL used by the API host;
- redirect/logout URLs used by the web client.

## Related pages

- [Run Locally](/start-here/run-locally)
- [Manual local runbook](/start-here/manual-local-runbook)
- [Configuration reference](/reference/configuration-reference)
