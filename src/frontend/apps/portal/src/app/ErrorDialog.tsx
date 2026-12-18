import { useCallback, useMemo, useState, type ReactNode } from "react";
import { ApiError } from "@karry/api-client";
import { useAuth } from "@karry/auth";
import { useTranslation } from "@karry/i18n";
import { Button, Dialog, ErrorState } from "@karry/ui";
import { rememberReference } from "./lastReference";
import { ReportContext } from "./reportError";

/** Problems the person can act on get their own words; any other shows the generic text and the support reference. */
const explained = new Set([
  "auth.step_up_required",
  "auth.mfa_required",
  "billing.feature_not_in_plan",
  "billing.limit_reached",
  "billing.subscription_restricted",
  "billing.subscription_suspended",
  "billing.subscription_inactive",
  "billing.transition_invalid",
  "billing.reactivation_window_passed",
  "billing.subscription_closed",
  "billing.subscription_not_found",
  "billing.invoice_number_taken",
  "billing.invoice_already_paid",
  "billing.invoice_dates_invalid",
  "billing.invoice_amount_invalid",
  "billing.invoice_number_invalid",
  "billing.currency_unsupported",
  "billing.quantity_invalid",
  "billing.plan_unknown",
  "billing.period_invalid",
  "fuel.price_month_invalid",
  "tenancy.export_in_progress",
  "tenancy.export_unavailable",
  "tenancy.feedback_too_many",
  "fuel.price_invalid",
  "fuel.price_currency_invalid",
  "request.rate_limited",
  "request.too_large",
  "request.version_conflict",
  "server.unavailable",
  "tenant.host_mismatch",
  "tenant.legal_name_invalid",
  "tenant.colour_invalid",
  "tenant.colour_contrast",
  "tenant.language_unsupported",
  "tenant.currency_unsupported",
  "tenant.unit_system_invalid",
  "tenant.time_zone_unknown",
  "tenant.fiscal_month_invalid",
  "tenant.logo_too_large",
  "tenant.logo_type_unsupported",
  "tenant.slug_taken",
  "support.consent_invalid",
  "support.reason_required",
  "support.session_ended",
  "support.session_not_found",
  "support.session_invalid",
  "support.read_only",
  "support.tenant_not_found",
  "tenant.slug_invalid",
  "tenant.slug_reserved",
  "tenant.name_invalid",
  "identity.escalation",
  "identity.scope_exceeded",
  "identity.role_in_use",
  "identity.role_exists",
  "identity.cannot_change_own_roles",
  "identity.role_needs_account",
  "identity.role_name_invalid",
  "identity.pin_invalid",
  "identity.pin_too_simple",
  "identity.not_field_user",
  "identity.user_deactivated",
  "organization.site_code_invalid",
  "organization.site_code_taken",
  "organization.site_code_fixed",
  "organization.site_name_invalid",
  "organization.site_type_invalid",
  "organization.site_address_invalid",
  "organization.site_location_invalid",
  "organization.boundary_invalid",
  "organization.boundary_not_closed",
  "organization.boundary_self_intersecting",
  "organization.boundary_too_large",
  "organization.time_zone_unknown",
  "organization.currency_unsupported",
  "organization.site_archived",
  "organization.site_not_managed",
  "organization.shifts_invalid",
  "organization.shift_code_invalid",
  "organization.shift_code_duplicate",
  "organization.shift_name_invalid",
  "organization.shift_time_invalid",
  "organization.shift_days_invalid",
  "organization.shifts_overlap",
  "organization.day_kind_invalid",
  "organization.day_name_invalid",
  "organization.date_in_past",
  "organization.range_invalid",
  "maintenance.component_not_found",
  "maintenance.component_name_taken",
  "maintenance.component_archived",
  "maintenance.position_invalid",
  "maintenance.serial_invalid",
  "maintenance.reading_invalid",
  "maintenance.cost_invalid",
  "maintenance.time_in_future",
  "maintenance.reason_invalid",
  "maintenance.wear_invalid",
  "maintenance.removed_before_fitted",
  "maintenance.already_removed",
  "maintenance.reading_missing",
  "maintenance.reading_went_back",
  "maintenance.reading_unknown",
  "maintenance.machine_not_found",
  "maintenance.site_forbidden",
  "maintenance.installation_not_found",
  "maintenance.machine_disposed",
  "maintenance.part_unknown",
  "maintenance.part_not_for_machine",
  "maintenance.position_taken",
  "maintenance.alert_not_found",
  "maintenance.alert_action_invalid",
  "maintenance.alert_step_refused",
  "maintenance.order_reference_required",
  "maintenance.dismiss_reason_required",
  "maintenance.buffer_invalid",
  "maintenance.purchase_selection_invalid",
  "maintenance.workorder_not_found",
  "maintenance.workorder_machine_retired",
  "maintenance.workorder_part_unknown",
  "maintenance.workorder_type_invalid",
  "maintenance.workorder_number_busy",
  "maintenance.workorder_description_invalid",
  "maintenance.workorder_tasks_invalid",
  "maintenance.workorder_part_required",
  "maintenance.workorder_action_invalid",
  "maintenance.workorder_reason_required",
  "maintenance.workorder_plan_invalid",
  "maintenance.workorder_mechanic_not_allowed",
  "maintenance.plan_name_invalid",
  "maintenance.plan_scope_invalid",
  "maintenance.plan_archived",
  "maintenance.plan_tasks_invalid",
  "maintenance.plan_task_names_repeat",
  "maintenance.plan_replaces_invalid",
  "maintenance.plan_not_found",
  "maintenance.plan_forbidden",
  "maintenance.plan_changed",
  "maintenance.plan_baseline_invalid",
  "maintenance.due_window_invalid",
  "maintenance.workorder_report_invalid",
  "maintenance.workorder_step_refused",
  "maintenance.workorder_tasks_open",
  "maintenance.library_part_not_found",
  "maintenance.library_part_taken",
  "maintenance.name_invalid",
  "maintenance.category_invalid",
  "maintenance.asset_types_invalid",
  "maintenance.lives_invalid",
  "maintenance.criticality_invalid",
  "maintenance.supplier_invalid",
  "maintenance.lead_time_invalid",
  "maintenance.part_numbers_invalid",
  "maintenance.yes_no_invalid",
  "inventory.warehouse_name_invalid",
  "inventory.warehouse_kind_unknown",
  "inventory.site_not_found",
  "inventory.site_forbidden",
  "inventory.warehouse_name_taken",
  "inventory.warehouse_archived",
  "inventory.central_not_in_plan",
  "inventory.one_store_per_site",
  "inventory.keeper_dates_invalid",
  "inventory.keeper_overlaps",
  "inventory.keeper_unknown_user",
  "inventory.keeper_not_found",
  "inventory.item_not_found",
  "inventory.item_code_taken",
  "inventory.item_code_invalid",
  "inventory.item_name_invalid",
  "inventory.item_choice_unknown",
  "inventory.item_serial_needs_pieces",
  "inventory.item_part_numbers_invalid",
  "inventory.item_packs_invalid",
  "inventory.item_archived",
  "inventory.label_sheet_invalid",
  "inventory.item_stocked",
  "inventory.receipt_quantity_invalid",
  "inventory.receipt_price_invalid",
  "inventory.receipt_pack_unknown",
  "inventory.receipt_item_unusable",
  "inventory.receipt_lot_invalid",
  "inventory.receipt_serials_invalid",
  "inventory.receipt_serial_held",
  "inventory.opening_not_found",
  "inventory.opening_pending",
  "inventory.opening_not_pending",
  "inventory.opening_same_person",
  "inventory.opening_store_has_stock",
  "inventory.opening_reason_invalid",
  "inventory.opening_forbidden",
  "inventory.opening_one_store",
  "inventory.opening_changed",
  "inventory.receipt_supplier_invalid",
  "inventory.receipt_reference_invalid",
  "inventory.receipt_date_invalid",
  "inventory.receipt_note_invalid",
  "inventory.receipt_lines_invalid",
  "inventory.receipt_not_found",
  "inventory.stock_currency_changed",
  "inventory.stock_forbidden",
  "materials.code_invalid",
  "materials.material_code_taken",
  "materials.name_invalid",
  "materials.kind_invalid",
  "materials.density_required",
  "materials.density_invalid",
  "materials.moisture_invalid",
  "materials.swell_invalid",
  "materials.material_archived",
  "materials.date_in_past",
  "materials.density_version_not_found",
  "materials.last_density_version",
  "materials.no_density_version",
  "assets.code_invalid",
  "assets.asset_code_taken",
  "assets.name_invalid",
  "assets.type_invalid",
  "assets.text_too_long",
  "assets.year_invalid",
  "assets.acquired_on_invalid",
  "assets.site_invalid",
  "assets.site_forbidden",
  "assets.asset_disposed",
  "assets.photo_type_unsupported",
  "assets.photo_too_large",
  "assets.photos_unavailable",
  "assets.label_sheet_invalid",
  "assets.installed_on_invalid",
  "assets.reading_invalid",
  "assets.reading_decreased",
  "assets.reading_before_last",
  "assets.reading_in_future",
  "assets.meter_not_counting",
  "assets.meter_changed",
  "assets.meter_replacement_unavailable",
  "imports.file_type_unsupported",
  "imports.file_too_large",
  "imports.file_too_many_rows",
  "imports.file_active_content",
  "imports.file_unreadable",
  "imports.file_missing",
  "imports.file_name_invalid",
  "imports.kind_unknown",
  "imports.kind_forbidden",
  "imports.job_has_errors",
  "imports.job_not_validated",
  "imports.job_not_discardable",
  "imports.storage_unavailable",
  "audit.export_too_large",
  "audit.filter_invalid",
  "audit.range_invalid",
  "units.not_convertible",
  "units.density_missing",
  "units.quantity_invalid",
  "weighbridge.hauler_not_found",
  "weighbridge.hauler_name_taken",
  "weighbridge.hauler_name_invalid",
  "weighbridge.hauler_phone_invalid",
  "weighbridge.hauler_status_invalid",
  "weighbridge.truck_not_found",
  "weighbridge.truck_plate_taken",
  "weighbridge.truck_plate_invalid",
  "weighbridge.truck_hauler_unknown",
  "weighbridge.truck_status_invalid",
  "weighbridge.truck_tare_invalid",
  "weighbridge.truck_payload_invalid",
  "weighbridge.truck_axles_invalid",
  "weighbridge.block_not_found",
  "weighbridge.block_closed",
  "weighbridge.void_reason_invalid",
  "weighbridge.numbering_policy_invalid",
  "weighbridge.ticket_not_found",
  "weighbridge.reversal_own",
  "weighbridge.export_period_invalid",
  "documents.order_note_empty",
  "sales.order_closed",
  "sales.order_parties_fixed",
  "sales.order_customer_unknown",
  "sales.order_product_unknown",
  "sales.order_site_unknown",
  "sales.order_quantity_invalid",
  "sales.order_window_invalid",
  "sales.order_reason_invalid",
  "sales.order_tolerance_invalid",
  "weighbridge.reversal_decided",
  "weighbridge.reversal_not_found",
  "weighbridge.reversal_reason_invalid",
  "weighbridge.reversal_status_invalid",
]);

/** The error's code when the dialog has words for it (`explained`), else undefined: the generic message and a support reference. */
function explainedCode(error: unknown): string | undefined {
  return error instanceof ApiError && explained.has(error.code) ? error.code : undefined;
}

/**
 * The dialog's buttons: an account of another company signs out; a Karry operator without a second factor (ADR-0029 §5)
 * signs in again in the pop-up, then the action reloads; every error can be closed.
 */
function ErrorActions({ code, onSignInAgain, onClose }: { code: string | undefined; onSignInAgain: () => void; onClose: () => void }) {
  const { t } = useTranslation();
  const { signOut } = useAuth();
  return (
    <>
      {code === "tenant.host_mismatch" && <Button onClick={() => void signOut()}>{t("common.error.signOut")}</Button>}
      {code === "auth.mfa_required" && <Button onClick={onSignInAgain}>{t("common.error.signInAgain")}</Button>}
      <Button variant="secondary" onClick={onClose}>{t("common.close")}</Button>
    </>
  );
}

/**
 * One place where failed actions surface (US-P1-OPS-01 AC3): a dialog with the support reference, i.e. the
 * correlation ID the API returned. Errors without one (network down) show the same dialog without a reference.
 * An account of another company on this address (`tenant.host_mismatch`) gets a notice and a way to sign out.
 */
export function ErrorDialogProvider({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  const { stepUp } = useAuth();
  const [error, setError] = useState<unknown>(null);
  const [reload, setReload] = useState<(() => void) | undefined>();
  const code = explainedCode(error);
  const report = useCallback((reported: unknown, then?: () => void) => {
    rememberReference(reported instanceof ApiError ? reported.correlationId : undefined);
    setError(reported);
    setReload(() => then);
  }, []);
  const signInAgain = async () => {
    if (await stepUp()) {
      setError(null);
      reload?.();
    }
  };
  const value = useMemo(() => report, [report]);

  return (
    <ReportContext value={value}>
      {children}
      <Dialog
        open={error !== null}
        onOpenChange={(open) => { if (!open) setError(null); }}
        title={code === "tenant.host_mismatch" ? t("errors.tenant.host_mismatch.title") : t("common.error.title")}
        description={code ? t(`errors.${code}`) : t("common.error.body")}
        closeLabel={t("common.close")}
        footer={<ErrorActions code={code} onSignInAgain={() => void signInAgain()} onClose={() => { setError(null); }} />}
      >
        {!code && <ErrorState bare correlationId={error instanceof ApiError ? error.correlationId : undefined} />}
      </Dialog>
    </ReportContext>
  );
}
