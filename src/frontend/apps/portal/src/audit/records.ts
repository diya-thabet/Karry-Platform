/**
 * The kinds of record the trail names (the API's audit subjects), each with a name in every language (W-10).
 * `tools/ci/test_audit_record_names.py` keeps this list and the server's in step.
 */
export const recordTypes = [
  "asset",
  "audit_export",
  "checklist_template",
  "company",
  "component_type",
  "customer",
  "daily_close",
  "device",
  "device_enrollment",
  "document",
  "envelope",
  "feedback",
  "flag",
  "fuel_price",
  "fuel_storage",
  "hauler",
  "import",
  "installation",
  "integrity_case",
  "integrity_flag",
  "integrity_rule_setting",
  "invoice",
  "maintenance_settings",
  "material",
  "notice_rule",
  "number_block",
  "numbering",
  "plan",
  "price_list",
  "procurement_alert",
  "product",
  "review_batch",
  "review_item",
  "review_policy",
  "role",
  "sales_order",
  "sales_settings",
  "scale_ticket",
  "site",
  "subscription",
  "support_consent",
  "support_session",
  "tenant_export",
  "ticket_reversal",
  "truck",
  "user",
  "work_order",
  "preventive_plan",
] as const;

/** A kind of record in the reader's words; one the app does not know yet shows as the server names it. */
export function recordName(t: (key: string, options: { defaultValue: string }) => string, type: string): string {
  return t(`portal.audit.record.${type}`, { defaultValue: type });
}
