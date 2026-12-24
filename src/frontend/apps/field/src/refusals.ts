/** Codes the operator gets an explanation for when the server refused a command; any other is shown with its code. */
export const refusalReasons: Record<string, string> = {
  "sync.blob_mismatch": "field.outbox.reason.blobMismatch",
  "sync.evidence_invalid": "field.outbox.reason.evidenceInvalid",
  "sync.signature_invalid": "field.outbox.reason.signatureInvalid",
  "sync.sequence_reused": "field.outbox.reason.sequenceReused",
  "weighbridge.order_unknown": "field.outbox.reason.orderUnknown",
  "weighbridge.order_mismatch": "field.outbox.reason.orderMismatch",
  "weighbridge.order_cancelled": "field.outbox.reason.orderCancelled",
  "weighbridge.close_totals_changed": "field.outbox.reason.closeTotalsChanged",
  "weighbridge.day_closed": "field.outbox.reason.dayClosed",
  "weighbridge.close_day_future": "field.outbox.reason.closeDayFuture",
  "weighbridge.close_invalid": "field.outbox.reason.closeInvalid",
  "inventory.issue_record_invalid": "field.outbox.reason.issueInvalid",
  "inventory.envelope_mismatch": "field.outbox.reason.issueInvalid",
  "inventory.issue_record_exists": "field.outbox.reason.issueExists",
  "inventory.store_unknown": "field.outbox.reason.storeUnknown",
};