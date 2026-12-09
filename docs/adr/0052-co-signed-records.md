---
title: "ADR-0052: Records Signed by Two People on One Tablet"
area: adr
tags: [adr, phase-3, p3-9, trust, signatures, fuel, dispense]
source: "US-P3-FUEL-03 AC4 (dual signatures, attendant and receiver, on the same device); ADR-0033 (signature envelope v1); ADR-0034 §5 (signed commands)"
status: proposed
last_updated: 2026-12-09
---

# ADR-0052: Records signed by two people on one tablet

> [Docs index](../README.md) › [ADRs](README.md) · [P3.9 slice plan](../04-phases/phase-03-weighbridge-fuel-pilot/p3.9-plan.md) · [ADR-0046](0046-fuel-storages-and-stock.md)

- **Status:** Proposed (2026-12-09, P3.9 slice 5)
- **Related:** [ADR-0033](0033-signature-envelopes-and-server-keys.md), [ADR-0034](0034-shift-entries.md), [ADR-0031](0031-sync-command-processing.md) §3

## Context

A refuel is signed by the attendant who dispensed and by the person who received the fuel, both unlocked on the same tablet
(US-P3-FUEL-03 AC4). Until now a signed command carries one envelope. The question is how a second signature joins the
same record without a second record, a second command, or a change to how Trust stores envelopes.

## Decision

1. **One record, two envelopes.** The command payload is `{record, envelope, deviceSignature, coSignature: {envelope,
   deviceSignature}, evidence?, captures?, clock?}`. Both envelopes name the record's type, ID and version and hold the
   hash of its RFC 8785 form (the same hash), each with its own signer, `envelopeId` and device signature.
2. **Trust stores each envelope as it stores any.** The envelope table already allows many envelopes per record (its index
   on tenant, record type and record ID is not unique); the handler records the two in the upload's transaction, so both
   are in the ledger or neither is. No change to Trust's schema or recorder.
3. **Strict reading, opt in.** `SignedPayloads.ReadCoSigned` reads the co-signed shape; `SignedPayloads.Read` still refuses a
   `coSignature` member, so no existing command carries one unread. `coSignature` has exactly the two members; either
   envelope naming another record or hash is `EnvelopeMismatch`.
4. **The second person is a fact, not a gate.** A signed field fact is never refused for a business reason (ADR-0031 §3). The
   handler stores the record with flags when the receiver may not sign on the site, or is the attendant; it refuses for good
   only a payload of the wrong shape, an envelope bound to another record, or an envelope Trust refuses.
5. **Same device.** Both envelopes are signed by the tablet that sent the command (Trust checks each device signature and that
   the envelope names the sending device), as the user story asks.

## Consequences

- The one place that reads payloads grows by one optional member and one method; handlers of one signature are unchanged.
- A third signer is not supported; it would be another ADR.
- The portal shows both signers from the record's two envelopes.
- Accepted limits (P3.9 security review): the tablet's one key signs both envelopes, so what tells the two people apart is
  the signer each envelope names, which the second person proves on the tablet with their own PIN (the server's, or the
  tablet's own check within the offline window). A tablet handed to someone else after the receiver's unlock is trusted to be
  in the two people's hands; the attendant as receiver, or a person who may not sign, is flagged, never refused.

## Alternatives considered

- **Two commands, linked by record ID:** two uploads can arrive apart or one can be lost; a record signed once and never
  countersigned would need a state machine. Rejected.
- **A list of signatures in one envelope:** changes the envelope v1 format and its vectors in two languages. Rejected.
