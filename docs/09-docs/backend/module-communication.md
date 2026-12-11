---
title: "Backend: how modules talk to each other"
area: architecture
tags: [tutorial, backend, modules, contracts, events, dependencies]
source: "src/backend/Modules project references"
status: draft
last_updated: 2026-12-11
---

# How modules talk to each other

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

There are three patterns. Choose by **when** the other thing must happen.

```mermaid
flowchart TD
    q["Module A needs module B"] --> w{"Does A need the answer now?"}
    w -- "yes" --> c["Direct call through B.Contracts interface"]
    w -- "no, it can happen later" --> e["Domain event through the outbox"]
```

## Way 1: a Contracts interface (now)

Module B publishes a small interface in `B.Contracts`. B's Infrastructure implements it. Module A injects it.

```mermaid
flowchart LR
    sales["Sales use case"] --> i["IMaterialDirectory: Materials.Contracts"]
    i -. "implemented by" .-> impl["Materials.Infrastructure"]
    impl --> db[("schema materials")]
```

A gets exactly what the interface offers, nothing more. This is how most cross-module work happens in Karry today.

| Interface (examples) | Owner | Answers the question |
|---|---|---|
| `ITenantDirectory` | Tenancy | which companies exist? |
| `ISiteDirectory`, `IShiftCalendar` | Organization | which sites? which shift is now? |
| `IAssetDirectory`, `IMeterDirectory` | Assets | which machines and meters? |
| `IMaterialDirectory`, `IDensityBook` | Materials | which material, what density on a date? |
| `IPriceBook`, `ISalesDirectory` | Sales | what price, which customer? |
| `ITicketFacts`, `IDayCloseFacts` | Weighbridge | facts for documents |
| `IEnvelopeRecorder`, `IDigestSigner` | Trust | record or sign |
| `IReviewIntake` | Verification | please review this record |
| `IIntegrityFlags` | Integrity | raise or close a flag |
| `INotices` | Notifications | tell these people |

## Way 2: a domain event (later)

The module that changed something raises an event. Interested code reacts after the commit, in the workers. See [the outbox](saving-data.md#delivering-events-the-outbox-dispatcher).

Today most events are consumed **inside the same module** or only recorded in the audit ledger. For example, Imports reacts to `ImportUploaded` to validate the file, and Verification reacts to `ReviewItemRejected` to notify someone.

## Way 3: an event, then a "fan-out" to other modules

Sometimes the owner of an event wants **other modules** to react, later. The owner's outbox subscriber calls an interface, and other modules implement it.

```mermaid
flowchart LR
    t["Tenancy: company provisioned"] --> o["outbox"]
    o --> f["TenantProvisionedFanOut"]
    f --> k["Identity: set up Keycloak"]
    f --> bi["Billing: start the trial"]
    m["Assets: meter event"] --> o2["outbox"]
    o2 --> f2["MeterEventFanOut"]
    f2 --> fo["FieldOps: check meter continuity, which can raise Integrity flags"]
```

| Interface | Owner | Implemented by |
|---|---|---|
| `ITenantProvisionedHandler` | Tenancy | Identity, Billing |
| `IMeterEventSubscriber` | Assets | FieldOps |

**When "something never happens" here**, the broken code may be in the *other* module's handler, and that handler must be registered in `Karry.Workers`.

## Who depends on whom

An arrow means "uses the Contracts of". Tenancy is left out of the arrows because almost everyone uses it.

```mermaid
flowchart LR
    Assets --> Organization
    Documents --> Weighbridge
    Documents --> Sales
    Documents --> FieldOps
    Documents --> Trust
    FieldOps --> Assets
    FieldOps --> Integrity
    FieldOps --> Verification
    FieldOps --> Notifications
    Fuel --> Assets
    Fuel --> FieldOps
    Fuel --> Integrity
    Weighbridge --> Sales
    Weighbridge --> Materials
    Weighbridge --> Verification
    Sales --> Materials
    Sales --> Weighbridge
    Verification --> Integrity
    Verification --> Notifications
    Integrity --> Notifications
    Notifications --> Identity
    Trust --> Identity
```

This is a **simplified** view. For the exact list of one module, open its `.csproj` files and read the `ProjectReference` lines.

Some arrows go both ways (Sales and Weighbridge). That is allowed because each side only sees the other's `Contracts`, never its code.

## Rules when you add a link

1. Add the method to the owner's `Contracts`, and keep it small.
2. Implement it in the owner's `Infrastructure`.
3. Register it in the owner's infrastructure registration.
4. If the workers run code that uses it, **register it in `Karry.Workers` too**. This is a common mistake. Start the workers in Development to check.
5. Run the tests of **every** host that loads the changed module.
