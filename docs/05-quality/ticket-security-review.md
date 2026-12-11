---
title: "Security Review: Ticket Immutability and the Reversal Workflow"
area: quality
tags: [security, weighbridge, tickets, reversal, immutability, p3-16]
source: "P3.16a, 2026-12-11"
status: live
last_updated: 2026-12-11
---

# Security review: tickets and reversals

> [Docs index](../README.md) › [05-quality](README.md) · [Security testing](security-testing.md) · [ADR-0044](../adr/0044-scale-ticket.md) · [ADR-0051](../adr/0051-reversals-delivery-notes-orders-daily-close.md)

A weighbridge ticket is a commercial and legal record: it is what a customer is invoiced from. This review lists what must
hold for it, and the test that proves each claim. A claim with no test is not claimed. Reviewed on the state of `main` on
2026-12-11; it is repeated when the ticket or reversal model changes.

## 1. What must hold

| # | Claim | Proof |
|---|---|---|
| T1 | A stored ticket never changes and is never deleted, not even by the application's own database role (a trigger refuses `UPDATE`, `DELETE`, `TRUNCATE`) | `TicketIssuingTests.In_the_database_a_ticket_never_changes_or_goes` |
| T2 | A ticket's record is the one the weighmaster signed: a record changed after signing, or of another shape, is refused and nothing is written | `TicketIssuingTests.A_record_changed_after_signing_or_of_another_shape_is_refused_and_nothing_is_written` |
| T3 | A command sent twice stores one ticket; another record claiming the same ticket ID is refused | `TicketIssuingTests.A_command_sent_again_stores_nothing_new_and_another_record_with_the_same_ticket_is_refused` |
| T4 | The price is the server's, frozen at issue: a later price list does not change an issued ticket; the record carries no price | `TicketIssuingTests.The_ticket_keeps_the_price_it_was_issued_at_when_a_new_price_follows` |
| T5 | A number is taken from the desk's own block, in order, once; a number the desk does not hold, or a provisional one under `online_only`, is refused | `TicketIssuingTests.A_number_the_desk_does_not_hold_or_a_provisional_number_under_online_only_is_refused`, `NumberingModelTests`, `NumberingApiTests` (the blocks and counters are also protected in the database) |
| T6 | Numbers of one site stay unique and without a gap when every desk sends at once | `WeighbridgePeakTests` (TC-P3-OPS-005) |
| T7 | A signer who may not sign on the site, a blocked customer without an override, an order over its limit: kept flagged for review, or refused for good as the rule says | `TicketIssuingTests.A_ticket_signed_by_someone_who_may_not_sign_on_the_site_is_kept_flagged_for_review`, `A_blocked_customer_gets_a_ticket_only_on_an_override_which_the_ticket_carries_flagged`, `TicketIssuingTests.Orders` |
| T8 | A correction is whole and made once per reversal: it names the original and its effective reversal; the database refuses a half-filled correction or a second one | `TicketIssuingTests.Corrections` (`The_database_keeps_a_correction_whole_and_one_per_reversal`) |
| R1 | A reversal is pending until a controller countersigns it, and is decided once | `A_reversal_is_pending_until_a_controller_countersigns_it_and_is_decided_once`, `What_the_desk_signed_never_changes_and_a_reversal_is_never_deleted` (the trigger lets only the decision be written, once) |
| R2 | Neither weighmaster involved (the one who issued the ticket, the one who asked for the reversal) may decide on it | `Neither_weighmaster_involved_decides_on_a_reversal` (TC-P3-WB-021) |
| R3 | A decision needs the permission, a recent sign-in, the site, and the version the controller read | `A_decision_needs_the_permission_a_recent_sign_in_the_site_and_the_version_read` |
| R4 | The desk reverses only a known ticket of its own site, once at a time, with a reason | `The_desk_reverses_only_a_known_ticket_of_its_site_once_at_a_time_and_with_a_reason` |
| R5 | A declined reversal leaves the ticket standing and reversible again | `A_declined_reversal_leaves_the_ticket_standing_and_reversible_again` |
| R6 | A desk is sent only its own site's reversals; a field tablet gets none | `TicketIssuingTests.ReversalsSync` |
| R7 | The decision's effect on the books is read by other modules from the reversal, never copied | `Other_modules_read_whether_a_ticket_is_reversed_and_whether_its_customer_signed` |
| X1 | One company never reads or changes another's tickets or reversals (row-level security, forced) | `Karry.TenantIsolationTests`: tickets and reversals are seeded for company A and probed as B |
| X2 | Every signed ticket is in the audit ledger in the transaction that stores it, and every ledger verifies after a load | `tests/load/verify-ledgers.sh` (nightly) |

## 2. Findings

No defect was found in this review. Two points to keep in view:

1. **A weighmaster who is also the only controller of a site cannot decide on their own reversal** (R2). That is the
   intended rule, and a one-person site must therefore name a second person to countersign: the onboarding playbook
   (P3.16b) says so.
2. **The ticket record carries no price** (T4): a price correction is a new price list from a date, never an edit.
   A ticket issued at a wrong price is reversed and corrected like any other (T8).

## 3. Not covered here

The weighbridge desk's screens (accessibility, translation) are in their own sub-phase tests; the public pages and the
API's scan by OWASP ZAP are in [security testing](security-testing.md) §3 (no anonymous page has been added to the
portal since the verification page, and the OpenAPI scan covers every endpoint of the contract).
