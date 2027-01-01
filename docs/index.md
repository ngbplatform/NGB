# NGB Platform Documentation

<div class="doc-lead">
NGB Platform helps .NET developers build business applications on PostgreSQL. If you already know the process you want to automate, start with the <strong>AI Development Kit</strong>.
</div>

## Build your first vertical with the AI Development Kit {#ai-development-kit}

What does someone in your business need to do, and what makes the work complete?
For an equipment inspection, a technician can save a draft in the field, but needs
to select a machine and record a result before posting it. With the AI Development
Kit, you can give that rule to Codex or Claude Code in your own application.
The starter includes the API, Vue UI and sign-in. The Kit provides the SDK
examples and test commands you need to check the result.

**[Create your application and build your first workflow](/guides/ai-development-kit)**

<YouTubeVideo video-id="fEMJHnQRSz8" title="From Business Requirements to a Real App" />

Already have an NGB application? [Verify your application](/guides/ai-development-kit-verification)
or [find your upgrade path](/architecture/external-app-upgrades#compatibility-and-supported-transitions).

## Explore the platform {#start-here}

- [Platform overview](/start-here/overview)
- [Repository structure](/start-here/repository-structure)
- [Run locally](/start-here/run-locally)
- [Outbound communications](/guides/communications)
- [Observability & Diagnostics](/architecture/observability) and [finding a document action in Grafana](/guides/observability#find-a-document-action)
- [Create and upgrade an external application](/architecture/external-app-upgrades)
- [Extend an external application](/guides/extend-external-application)
- [Document Actions and Work Center](/guides/document-actions-and-work-center)
- [Print templates, Excel report layouts and Where used](/guides/output-templates-and-where-used)
- [Manual local runbook](/start-here/manual-local-runbook)
- [Host composition](/start-here/host-composition)
- [Reading path](/start-here/reading-path)

## MCP Server and AI Assistant

MCP exposes the hosting application's authorized business reads as the current user. It runs in the existing API process and is enabled with `FeatureManagement:Mcp`.

AI Assistant adds the shared conversation panel and a replaceable model provider
over those reads. It requires both the MCP and AI Assistant feature flags.

- [Enable MCP and connect a client](/guides/mcp-server)
- [Tools, limits and continuation](/guides/mcp-server#tools)
- [Architecture and project boundaries](/guides/mcp-server#architecture)
- [Enable AI Assistant and configure a provider](/guides/ai-assistant)
- [Assistant troubleshooting and package compatibility](/guides/ai-assistant#troubleshooting)

## Migration guides

- [Supported application upgrades](/architecture/external-app-upgrades#compatibility-and-supported-transitions)
- [Migration 2.0.0 → 3.0.0](/guides/migrating-to-3.0) — Host composition, packages and reporting clients
- [Migration 1.3.1 → 2.0.0](/guides/migrating-to-2.0) — Document Actions and Work Center

## Short-form architecture and ecosystem guides

- [NGB Platform Architecture Brief](/architecture/architecture-brief)
- [NGB for ERP and Accounting Software Ecosystem Teams](/ecosystem/erp-accounting-software-teams)
- [Integration and Extension Opportunities](/ecosystem/integration-and-extension-opportunities)
- [Evaluation Guide](/ecosystem/evaluation-guide)

## Core architecture and execution

- [Architecture overview](/architecture/overview)
- [Platform projects and adapter ownership](/reference/platform-projects)
- [Layering rules](/reference/layering-rules)
- [Layering and dependencies](/architecture/layering-and-dependencies)
- [Runtime request flow](/architecture/runtime-request-flow)
- [HTTP to Runtime to PostgreSQL execution map](/architecture/http-runtime-postgres-execution-map)

## Dense source-anchored chapters

- [Topic chapters index](/platform/topic-chapters-index)
- [Document subsystem](/platform/document-subsystem-dense-source-map)
- [Reporting subsystem](/platform/reporting-subsystem-dense-source-map)
- [Ops and tooling](/platform/ops-tooling-dense-source-map)
- [Runtime execution core](/platform/runtime-execution-core-dense-source-map)

## Reference

- [Documentation map](/reference/documentation-map)
- [Configuration reference](/reference/configuration-reference)
