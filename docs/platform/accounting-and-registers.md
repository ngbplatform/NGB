---
title: "Accounting and Registers"
description: "Accounting, operational registers, and reference registers as specialized business engines."
---

# Accounting and Registers

<div class="doc-status-row">
  <span class="doc-badge doc-badge-verified">Verified module boundaries</span>
  <span class="doc-badge doc-badge-inferred">Engine-role interpretation</span>
  <span class="doc-badge doc-badge-template">Extension guidance</span>
</div>

> Companion source maps:
> - [Accounting source map](/platform/accounting-source-map)
> - [Operational Registers source map](/platform/operational-registers-source-map)
> - [Reference Registers source map](/platform/reference-registers-source-map)

## Verified anchors

- `NGB.Accounting/NGB.Accounting.csproj`
- `NGB.OperationalRegisters/NGB.OperationalRegisters.csproj`
- `NGB.ReferenceRegisters/NGB.ReferenceRegisters.csproj`
- `NGB.Definitions/NGB.Definitions.csproj`
- `NGB.Runtime/NGB.Runtime.csproj`

## Working model

The platform provides separate accounting, operational register and reference register engines. Applications select the effects each business operation produces.

### Accounting
The accounting module represents ledger/posting semantics and durable accounting effects.

### Operational Registers
Operational registers model operational state and movement history such as stock, balances, quantities, and mutual settlements.

### Reference Registers
Reference registers model effective reference-style state such as prices, rates, or other time-sensitive business reference values.

## Why this split is good

This architecture allows a document to produce several different categories of effects without collapsing all business state into a single ledger.

That is especially important in platforms where:

- accounting truth
- operational truth
- reference/effective truth

must coexist but should not be confused.

## Where to define effects

Use application definitions to describe the effects a document produces.
Runtime coordinates their execution through the shared engines. For example,
a sale can affect the ledger and inventory, while a price update can change
the effective price in a reference register.

## Best companion guides

- [Add a Document with Accounting and Registers](/guides/add-document-with-accounting-and-registers)
- [Developer Workflows](/guides/developer-workflows)
