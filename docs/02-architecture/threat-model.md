---
title: "Threat Model v1 (STRIDE)"
area: architecture
tags: [security, threat-model, stride, tenancy, sync, signatures, ledger, fraud]
source: "Phase 0 WP-P0-18"
status: draft
last_updated: 2026-11-24
---

# Threat Model v1 (STRIDE)

> [Docs index](../README.md) › [02-architecture](README.md)

Scope: the **trust layer** (field capture, signatures, verification, ledger), **offline sync**, and **multi-tenancy**. These are the components whose failure would destroy Karry's core promise. Updated at every phase exit and whenever these components change ([llm_guidelines.md §10.1](../00-llm/llm_guidelines.md#101-baseline)).

## 1. System under analysis

```mermaid
flowchart LR
    subgraph Site["Quarry site (untrusted network)"]
      OP["Field user on shared tablet"]
      PWA["Field PWA<br/>IndexedDB outbox + device key"]
      EDGE["Edge agent<br/>(weighbridge)"]
    end
    subgraph Cloud["Karry cloud"]
      API["API + Sync endpoint"]
      DB[("PostgreSQL<br/>RLS + ledger")]
      KMS["KMS<br/>(server signing key)"]
      OBJ[("Object storage<br/>photos + WORM anchors")]
      KC["Keycloak"]
    end
    ADM["Tenant admin / controller / executive"]
    OPS["Karry platform operator"]

    OP --> PWA -->|"TB1: internet (TLS)"| API
    EDGE -->|"TB1: mTLS"| API
    ADM -->|"TB1: TLS + OIDC"| API
    API -->|"TB2: tenant context"| DB
    API --> KMS
    API --> OBJ
    PWA -.OIDC.-> KC
    OPS -->|"TB3: privileged access"| API
```

Trust boundaries: **TB1** device/user ↔ cloud; **TB2** application ↔ database (tenant isolation); **TB3** Karry staff ↔ customer data.

## 2. Actors & motivations

| Actor | Motivation | Capability |
|---|---|---|
| Dishonest operator | Inflate hours, hide idle time, steal fuel | Physical access to tablet & machine, knows PINs of colleagues |
| Colluding operator + controller | Approve falsified entries together | Both roles' permissions |
| Dishonest weighmaster | Under-weigh trucks for kickbacks, delete tickets | Weighbridge PC, indicator |
| Dishonest storekeeper | Steal parts/lubricants, hide variance | Store tablet, stock movements |
| Malicious or curious tenant user | Read another company's data (competitor intelligence) | Valid account in their own tenant |
| External attacker | Data theft, ransomware, account takeover | Internet access, stolen credentials |
| Insider with DB access (customer or Karry) | Rewrite history to cover fraud | Database/infra credentials |
| Prompt injector | Make the AI copilot leak data or mislead | Free-text fields (remarks, comments) |

## 3. Top threats (STRIDE), mitigations and verification

| ID | STRIDE | Threat | Mitigation | Verified by |
|---|---|---|---|---|
| T-01 | Spoofing | Operator submits entries under a colleague's identity (shared tablet, known PIN) | Per-user PIN with lockout; auto-lock; photo of meter in-app only; signature per entry; anomaly rules on unusual user/asset pairs | US-P1-OFF-04, US-P2-FO-01, RULE-FO-05; **verified P1.15** for the PIN: server lockout after 5 wrong PINs and only the site's active field users (`DeviceApiTests`), offline window of 72 h (TC-P1-OFF-003); per-entry signatures and anomaly rules in Phase 2; **P2.4:** the operator of a shift entry is the signed envelope's signer, never a record field, and the envelope must name the record it carries (`ShiftEntryHandlersTests`, `ShiftEntriesSyncTests`); signer not yet checked against Identity (R-13); **P2.5:** the unlocked operator is shown on every screen of the tablet flows and signs through the session, drafts are per operator (`StartShift.test.tsx`, `drafts.test.ts`; [ADR-0034 §10](../adr/0034-shift-entries.md#10-security-review-p25-tablet-flows-2026-11-18)) |
| T-02 | Spoofing | Unenrolled or cloned device submits data | Device enrollment with non-extractable ECDSA key; server verifies every command signature; revocation | US-P1-OFF-02, US-P2-SIG-02, TC-P0-KEY-001/004, TC-P0-SIG-001/003; **verified P1.15**: single-use 15-minute enrolment codes, also when tablets race for one (TC-P1-OFF-002, hardening plan H-C2), every request signed, clock- and replay-checked (`DeviceApiTests`), non-extractable key and re-enrolment (TC-P1-OFF-008); **verified P2.3** for signatures: an envelope must name the sending tablet and verify with its enrolled key, and a revoked tablet's envelope is refused even with a valid signature (`EnvelopeRecorderTests`, TC-P2-SIG-002, TC-P2-SIG-003) |
| T-03 | Tampering | Payload modified between signing and server (malware, proxy) | Signature over RFC 8785 canonical payload; hash check; reject on mismatch | TC-P0-KEY-004, TC-P0-SIG-003, TC-P2-SIG-002; **verified P1.15** for uploads: a command changed after signing, or signed by another tablet, is rejected (`SyncBatchesTests`); **verified P2.2** for evidence (ADR-0032): the photo's SHA-256 is in the signed payload, the store refuses a `PUT` whose bytes or checksum header differ (`PresignedChecksumTests`), the server `HEAD`s each blob before handling and rejects a mismatch for good with a security event and alert `KarrySyncBlobMismatch` (TC-P2-SYNC-005, `SyncBlobsTests`), Object Lock keeps every version (`EvidenceStoreTests`); **verified P2.3** for signed records (ADR-0033 §7): envelope v1 over RFC 8785 binds the payload, evidence and handwriting hashes; one changed character fails on tablet and server (shared vectors, `SignatureEnvelopesTests`) and the verification names the broken check (`EnvelopeVerificationTests`, TC-P2-SIG-002, TC-P2-SIG-008) |
| T-04 | Tampering | Backdated entries (device clock changed) | Server receive time + device time; clock-offset measurement per sync; CLOCK_SKEW flag | US-P2-OFF-05, RULE-FO-03; **verified P2.7**: the offset the tablet measured travels beside each signed fact, a skew beyond the company's threshold or a fact dated after its arrival is flagged, an offline delay is not (`ClockSkewTests`, `ShiftEntryHandlersTests`, TC-P2-INT-003) |
| T-05 | Tampering | Replay of an old valid batch to duplicate fuel/tickets | Idempotency by `commandId`; per-device monotonic sequence; gap detection | TC-P0-OFF-005, TC-P2-SYNC-001/003; **verified P1.15**: duplicates recognised by command ID, gaps and reused numbers rejected, the same batch sent many times at once stored once (`SyncBatchesTests`, hardening plan H-C3); **P2.2**: evidence is content-addressed, so a replayed upload stores nothing new and a rejected-for-good command keeps its place in the sequence instead of blocking it (`SyncBlobsTests`, `SyncBatchesTests`); **verified P2.12a**: a stored command ID sent again with another payload, signed anew by the tablet, is a duplicate and the first command stays ([security review](../04-phases/phase-02-field-operations/p2.12a-security-review.md)) |
| T-06 | Tampering | DB insider edits or deletes signed records / ledger rows | Append-only tables with triggers; app role INSERT/SELECT only; hash chain; WORM anchoring; verifier | US-P1-AUD-01..03, ADR-0008, TC-P1-AUD-002/003; **P1.6**: triggers + revoked privileges + hash chain verified (TC-P1-AUD-001/002/003/006); WORM anchoring of chain heads with signed documents and oldest-version rule (TC-P1-AUD-004, rewritten-chain test); **P2.3**: envelopes, countersignatures and published server keys append-only (TC-P2-SIG-007); changes made by a superuser with triggers off are caught by the envelope verification (`EnvelopeVerificationTests`) |
| T-07 | Repudiation | Controller denies having approved / corrected an entry | Controller signature on every action; before/after diff in ledger; SoD | US-P2-VER-02..04, ADR-0006; **P2.3**: field signatures bind person, tablet key, handwriting and server time (ledger at once, countersignature within minutes; `CountersignTests`, TC-P2-SIG-001); **verified P2.8**: every review action, correction (field before → after, both hashes), bulk batch, auto-approval (policy version and publisher) and gap settlement is an append-only row and a ledger entry under the authenticated person ([ADR-0037 §9](../adr/0037-verification-engine.md#9-security-review-p28-close-out-2026-11-24), `DemoStepFourTests`) |
| T-08 | Repudiation | Weighmaster denies issuing a ticket / claims edit | Tickets immutable; reversal requires countersignature; indicator-sourced weights signed by edge agent | US-P3-WB-01/02, US-P6-EDG-02; **verified P3.4**: a ticket is the weighmaster's signed record (device key, payload hash), `UPDATE`/`DELETE` refused and revoked, a signer who may not sign on the site flagged for review ([ADR-0044 §7](../adr/0044-scale-ticket.md#7-security-review-p34-2026-12-02)) |
| T-09 | Information disclosure | Cross-tenant data read via API, export, report, notification, AI | RLS (forced, `nullif` policy, transaction-local tenant) + EF filters + isolation test suite on every endpoint | ADR-0004, TC-P0-RLS-001..010, US-P1-TEN-03; **verified P1.5**: TC-P1-TEN-001/002/003/004/009 (suite on every API operation, required check `tenant-isolation`); **P2.2**: evidence keys are built by the server from the signed tablet's tenant and device, never from the request, and a URL signed for one key stores nothing under another (TC-P2-SYNC-012, `SyncBlobsTests`); **P2.10**: notices resolved per company and scope at delivery, RLS on every Notifications table, own notices, choices and subscriptions only, tablets alerted for their own site only ([ADR-0039 security review](../adr/0039-notifications.md#security-review-p210-close-out-2026-11-26), TC-P2-NOT-002) |
| T-10 | Information disclosure | Field roles see margins, prices, wages | Field-level masking in API serialization, exports, PDFs, AI tools | US-P1-IAM-07, CC-03; **verified P1.9** for API and exports: masking in the JSON contract (`maskedFields`), `SensitiveExport` for files, masking suite TC-P1-IAM-005 generated from OpenAPI `x-karry-sensitive` (required check `authorization`); PDFs and AI tools reuse the same decision when they arrive (P1.18 documents, Phase 8 copilot, T-15); **P2.4:** shift entries reviewed, no sensitive field (no money), nothing to mask (ADR-0034 §9); **P2.10**: notices keep only the identifiers and codes their rule names (TC-P2-NOT-004); digests are counts and links; a push carries nothing |
| T-11 | Information disclosure | Tenant context leaks across pooled connections | Transaction-local setting only (`SET LOCAL` per command or transaction); session-level SET forbidden | TC-P0-RLS-005/006; P1.5 framework: pooled-session reuse test with `No Reset On Close` in `TenantIsolationTests` (mutation "session-level SET" caught) |
| T-12 | Denial of service | Sync flood from a compromised device or shift-change burst | Rate limits per address, tablet, person, anonymous address and company (P1.18a, [API standards](api-standards.md#implemented-conventions-p13-karrybuildingblocksapi-idempotency), `RateLimitTests`); batch size limits; queue back-pressure; load tests ([k6 suite](../05-quality/load-testing.md): 500 signed tablets, 0 errors) | US-P2-OFF-03, k6 shift-change test |
| T-13 | Elevation of privilege | User grants themselves admin rights; controller approves own entries | Privileged permission changes require step-up auth and are ledgered; SoD enforced in domain | US-P1-IAM-05, US-P2-VER-02; **verified P1.9** for roles: no change of one's own roles, no grant beyond one's sites or rights (`identity.escalation`, `identity.scope_exceeded`), step-up (RFC 9470, 5 min) on privileged role and assignment changes, ledger before/after, Keycloak MFA follows the roles (TC-P1-IAM-009, allow/deny matrix; mutation checks caught); SoD on approvals in Phase 2; **verified P2.8**: SoD on the server at action time through the office ↔ field account link (producer, drivers of the asset, corrector ≠ second approver, settler ≠ gap's operators ≠ approver), privileged second approval, policies and settlements with a recent sign-in (TC-P2-VER-001, 003, 009; [ADR-0037 §9](../adr/0037-verification-engine.md#9-security-review-p28-close-out-2026-11-24)); residual R-15 |
| T-14 | Elevation of privilege | Karry support staff browse customer data | Consent-based, time-boxed, audited support access in tenant ledger; break-glass alerts | US-P1-OPS-03; **verified P1.16** ([ADR-0029](../adr/0029-operator-console-support-access-audit-viewer.md#security-review-2026-10-29-p116-close-out)): operator MFA checked by the API (`amr`), single-use 30-minute consent codes (refusals logged, event 2206), break-glass reason + page alert + e-mail to Tenant Admins, read-only masked `support` access for one company and one hour, every request in the company's ledger (TC-P1-OPS-004 API and E2E, mutation-checked) |
| T-15 | Info disclosure / Tampering | Prompt injection via remarks makes the copilot reveal masked data or mislead | Tools enforce RBAC/masking; user text delimited as data; no write tools; red-team set | ADR-0013, US-P8-AI-11, TC-P8-AI-004 |
| T-16 | Tampering | Weight spoofing at the indicator / edge PC | mTLS client certs, signed readings, stability window, ANPR match, physical seals procedure | US-P6-EDG-02, US-P9-EDG-01 |
| T-17 | Information disclosure | Lost/stolen tablet exposes cached data | Device revocation, auto-lock, short offline session, minimal cached scope; quarantine of revoked device uploads | US-P1-OFF-02/04; **verified P1.15**: revocation, uploads of a revoked tablet quarantined (TC-P1-OFF-005, `SyncBatchesTests`); **P2.2**: the tablet frees a photo's bytes 7 days after every command naming it is confirmed (thumbnail kept), never before (TC-P2-SYNC-011 unit level, `@karry/offline` outbox tests); **P2.5**: drafts (values and a meter photo) are purged 24 h after their last change at every unlock (`drafts.test.ts`) |
| T-18 | Information disclosure | Personal data (e-mail, names, phone, tokens, client IP) leaks into traces or logs and from there to the observability backend or vendor | Span attribute **allow-list** processor before every exporter; no `url.*`, user agent or client address; request-start logs and log scopes not exported; route templates instead of paths; SQL text parameterized | TC-P1-OPS-003 (mutation-checked); frontend errors (P1.7): SDK data collection off, scrubber, hashed tenant (observability tests); **P2.10**: e-mail and push deliveries keep the person's ID, never the address or endpoint; failures logged as codes and status codes only |

## 4. Residual risks & open items

| Item | Risk | Plan |
|---|---|---|
| R-01 | Browser storage can be cleared, losing device key and unsynced data | Re-enrollment flow; server alert on re-enrollment with sequence gaps (Phase 1/2) |
| R-02 | IndexedDB on a stolen unlocked tablet is readable | Evaluate app-level encryption of cached reference data with a PIN-derived key (Phase 2 spike) |
| R-03 | Legal weight of signatures differs by country | WP-P0-06 legal memo; QTSP integration for specific documents if required |
| R-04 | Collusion across several roles | Statistical anomaly detection independent of approvals; telematics cross-check (Phase 9) |
| R-16 | Whoever holds a document's QR (or a photo of it) reads its company, site, shift, issue time and hashes for as long as the envelope exists: a token cannot be revoked yet, and the per-address limit on anonymous checks is counted per API instance (ADR-0040 security review) | No person's name and no company ID in the answer, 128-bit token kept hashed, one "not found" for every miss; revocation, a shared limit and the `verify.` domain come with the deployment |
| R-15 | Separation of duties sees a controller who also drives only when the company links their office account to their field account (ADR-0037 §4): an unlinked controller could approve, correct or settle their own field work | The link is set by a Tenant Admin with a recent sign-in and ledgered; the users page shows it; P2.9's console warns when a site's reviewer has no link while a field account with the same name exists (built: `GET /identity/me/field-account`, the review queue's banner); RULE-FO-11 and the ledger keep any settlement visible |
| R-12 | The server signing key's OpenBao unseal key and root token live in a volume (`baokeys`) on the same host, locally and on premises, so root or the `docker` group on that host could sign as the server | The API's token can only sign with `karry-server` and read public keys; KMS-held key or OpenBao auto-unseal in the environments (P1.17); for on-premises installs, an unseal key held off the host (manual unseal after each restart: `start.sh` would then wait sealed) or auto-unseal is decided with the on-premises package; meanwhile restrict root and the `docker` group on that host |
| R-14 | **Mitigated in P2.7 (2026-11-20).** Was: a required pre-start checklist was enforced by the tablet only, and a tablet learns of another tablet's hold only at its next pull. Now RULE-FO-10 (security rule, always on) flags every start without its operator's checklist of the machine in the hour before where the type's version in force requires one, and a late checklist closes it (`ChecklistSubmissionHandlersTests`); a start on a held machine stays flagged `ASSET_UNSAFE`. Residual: the hold reaches other tablets at their next pull | P2.10: the site's managers are notified when a hold opens |
| R-13 | **Mitigated in P2.7 (2026-11-20).** Was: the server did not check that a shift entry's signer is an active field user of the site, so a tampered app on an enrolled tablet could sign as anyone. Now RULE-FO-09 (security rule, always on) flags every signed start and end whose signer the site's tablets would not unlock for (`FieldSignersTests`, `ShiftEntryHandlersTests`). Residual: roles are judged as they are when the fact arrives, not as they were when it was signed; the fact is flagged, never refused | Controllers review RULE-FO-09 flags (P2.8 console); the PIN lockout and per-entry signatures stay |
| R-11 | Self-service password reset trusts the person's mailbox | Privileged accounts must also pass their second factor (H-I6); reset links live 5 minutes and are single use; Keycloak's mail relay credentials only in the vault (P1.17) |
| R-10 | The `karry-identity` service-account secret can manage users, organizations and clients of the realm (needed for invitations, deactivation and per-tenant redirect URIs) | Secret only in the vault (P1.17), never in config outside local; least-privilege role list pinned by `RealmConfigurationTests`; admin events on in Keycloak |
| R-09 | An invitation link is forwarded or intercepted before the invitee uses it | Single use, 7 days, token only in the URL fragment, hash-only storage; the invitee chooses the password; privileged roles must also enrol a second factor; resend rotates (P1.9 UI) |
| R-08 | The anchor signing key is a software key until KMS (P1.17); locally it lives in `~/.karry/` (mode 600) | KMS-held key in the environments (P1.17); key id in every anchor allows rotation (`TrustedPublicKeys`) |
| R-07 | The anonymous branding endpoints `GET /api/v1/tenancy/public/{slug}` and `…/{slug}/logo` confirm whether a company uses Karry (slug enumeration) | By design (login page branding); return only slug, name, colour and logo; the logo is PNG, JPEG or WebP recognised by its content (SVG refused: it can carry script), at most 256 KB, served with `nosniff` and `Content-Security-Policy: default-src 'none'` (P1.11); rate limiting per IP in P1.18 |
| R-06 | A change reaches `main` without green checks (no server-side branch protection on a private repo without a paid plan) | `tools/ci/merge_guard.py` as the only merge path (unit-tested), CODEOWNERS, owner approval for sensitive areas; revisit when the team grows |
| R-05 | Supply-chain compromise of dependencies or actions | Lockfiles (NuGet locked mode, pnpm frozen), actions pinned by SHA, CI tools installed with SHA-256 checks, npm packages ≥ 7 days old with trust no-downgrade and no exotic sources, gitleaks/Trivy/Semgrep on every PR, SBOM and signed images (P1.17) |

## 5. Review log

| Date | Phase | Change | By |
|---|---|---|---|
| 2026-11-26 | P2.12a | Security review of sync and signatures: every attack of the Phase 2 list is a CI test (TC-P2-SIG-002…005, TC-P2-SYNC-001/008/012, TC-P2-VER-003); one test added (a re-signed replay under a stored command ID); an off-curve enrolment key now refused on Windows too (finding S-4); R-16 unchanged ([review](../04-phases/phase-02-field-operations/p2.12a-security-review.md)) | Software architect |
| 2026-11-26 | P2.11 | Documents and public verification (ADR-0040 accepted, security review in its "Security review" section): T-09 and T-10 extended to the shift report and its public check; enumeration (TC-P2-SIG-005), token leakage, tampering (TC-P2-DOC-002) and the `/verify` page policy reviewed; new residual risk R-16 (a QR holder reads the document's metadata, no revocation yet) | Software architect |
| 2026-11-20 | P2.7 | Integrity flags close-out (ADR-0036 accepted, security review in its "Security review" section): T-01, T-03, T-04, T-05, T-06 extended to flags and rule settings; R-13 and R-14 mitigated; no new residual risk | Software architect |
| 2026-11-20 | P2.7 | RULE-FO-10 (ADR-0036 slice 7d): R-14 mitigated, a start without its operator's recent required checklist is flagged on the server | Software architect |
| 2026-11-20 | P2.7 | RULE-FO-09 (ADR-0036 slice 7c): R-13 mitigated, signers checked against Identity's field users of the site on every signed start and end | Software architect |
| 2026-11-18 | P2.5 | Tablet flows (ADR-0034 §10): T-01 (operator shown on every screen, drafts per operator, the meter photo only from the app camera), T-03 (the photo's hash in the signed record and envelope), T-17 (drafts purged after 24 h at unlock) | Software architect |
| 2026-11-09 | P2.4 | Shift entries (ADR-0034 accepted, security review in its §9): T-01 extended (operator = envelope signer, envelope bound to its record), T-10 reviewed (nothing to mask); new residual risk R-13 (signer not yet checked against Identity) | Software architect |
| 2026-11-09 | P2.3 | Signature envelopes (ADR-0033 accepted, security review in its §7): T-02, T-03, T-06 and T-07 extended to envelopes, countersignatures and published server keys; a revoked tablet's envelope is now refused by the recorder too; new residual risk R-12 (server key custody before KMS) | Software architect |
| 2026-11-09 | P2.2 | Evidence blobs (ADR-0032 accepted, security review in its §8): T-03, T-05, T-09 and T-17 extended to photos uploaded by pre-signed `PUT` with a signed checksum, checked by `HEAD` before handling, retained under Object Lock and purged on the tablet only after confirmation | Software architect |
| 2026-11-09 | P1.18a | Threat traceability (hardening plan H-W3): every threat whose "Verified by" names Phase 1 work must cite a `TC-P1-…` case or a `` `…Tests` `` class that exists in test code (`tools/ci/threat_traceability.py`, CI job `tooling`). The first run found 5 claims without evidence (T-01, T-02, T-11, T-17 and a too-narrow search for T-09); T-01, T-02, T-03, T-05, T-11 and T-17 now cite their Phase 1 tests, including the H-C2 enrolment race and the H-C3 upload races | Software architect |
| 2026-11-03 | P1.18a | Web security (slice 4): security headers on every API answer and a page policy for both apps (E2E guard fails on any violation), nightly ZAP baseline; `style-src 'unsafe-inline'` accepted after measuring ([security testing](../05-quality/security-testing.md)) | Software architect |
| 2026-11-03 | P1.18a | Authentication audit (hardening plan slice 3): the forgotten-password flow now asks privileged users for their second factor and never removes it (R-11, H-I6); the API accepts a person's token at most 30 s past expiry and only RS256 (was 5 minutes, any algorithm the key allowed) | Software architect |
| 2026-10-29 | P1.16 | T-14 verified: support access by consent code or alerted break-glass, read-only and masked, one hour, ledgered; operator MFA enforced by Keycloak and the API; refused codes logged (security review in ADR-0029) | Software architect |
| 2026-10-23 | P1.6 | T-06: append-only ledger enforced by triggers and privileges, written in the business transaction, tampering detected at the exact sequence | Software architect |
| 2026-10-23 | P1.5 | T-09 and T-11 verified against the real framework: RLS + EF filter + save check + token-only tenant source + tenant address check; migration linter; isolation suite on every API operation as required CI check (TC-P1-TEN-001…004, 009); R-07 added | Software architect |
| 2026-10-23 | P1.4 | T-18 added (telemetry data leaks) and mitigated | Software architect |
| 2026-10-22 | P1.2–P1.3 | R-05 mitigations implemented; R-06 added (no server-side branch protection); error responses verified not to leak internals (TC-P1-PLT-021) | Software architect |
| 2026-10-21 | P0 | v1 created; tenancy threats validated by spike WP-P0-12, device/signature threats by WP-P0-10/11 | Software architect |
