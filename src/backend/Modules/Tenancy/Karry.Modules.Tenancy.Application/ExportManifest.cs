namespace Karry.Modules.Tenancy.Application;

/// <summary>
/// One table of the export: the columns that leave (space-separated, in file order) and those that never do (secrets,
/// hashes of codes, derived search keys). <c>tenant_id</c> is neither: it only filters.
/// </summary>
public sealed record ExportedTable(string Name, string Columns, string LeftOut = "")
{
    /// <summary>The column holding the company's ID; the company's own row is found by its <c>id</c>.</summary>
    public string TenantColumn { get; init; } = "tenant_id";
}

/// <summary>
/// What a company's export holds (US-P3-OPS-04, ADR-0050): every table with the company's data, column by column, in
/// one list, because what leaves is a security decision. A test fails on a table or a column that is neither listed nor
/// left out, so a migration cannot add one unnoticed.
/// </summary>
public static class ExportManifest
{
    private const string UnitPrice = "sales.prices.unit-price";
    private const string CreditLimit = "sales.customers.credit-limit";
    private const string PartCost = "maintenance.installations.cost";

    /// <summary>Tables that hold nothing of the company's own to take away, each with the reason.</summary>
    public static IReadOnlyDictionary<string, string> LeftOutTables { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["audit.ledger_heads"] = "The last number and hash of the ledger, which its entries already give.",
        ["identity.device_assertions"] = "Replay protection of tablet sign-ins; expires in minutes.",
        ["identity.device_enrollments"] = "One-time enrollment codes (hashes); the tablets themselves are exported.",
        ["imports.issues"] = "The check report of an uploaded file, replaced at each check.",
        ["imports.rows"] = "The preview of an uploaded file; what it created is exported.",
        ["notifications.push_pings"] = "The send queue of browser pushes.",
        ["platform.idempotency_records"] = "Stored answers to repeated requests; transient.",
        ["sync.device_clocks"] = "The last measured clock offset of each tablet.",
        ["sync.inbox"] = "The transport queue; the records its commands made are exported with their signatures.",
        ["tenancy.tenant_logos"] = "The company's own logo image, which it uploaded.",
        ["weighbridge.site_ticket_counters"] = "The next ticket number of each site.",
    };

    /// <summary>
    /// Columns written only for a requester who may read these sensitive fields (ADR-0022). Free text that can carry
    /// the values, such as ledger entries and tablet commands, needs them too.
    /// </summary>
    public static IReadOnlyDictionary<string, string[]> Restricted { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["sales.customers.credit_limit"] = [CreditLimit],
        ["maintenance.installations.cost"] = [PartCost],
        ["sales.price_lists.lines"] = [UnitPrice],
        ["weighbridge.scale_tickets.amount"] = [UnitPrice],
        ["weighbridge.scale_tickets.sale"] = [UnitPrice],
        ["audit.ledger_entries.payload"] = [UnitPrice, CreditLimit, PartCost],
        ["sync.unhandled_commands.body"] = [UnitPrice, CreditLimit],
        ["sync.waiting_commands.body"] = [UnitPrice, CreditLimit],
    };

    public static IReadOnlyList<ExportedTable> Tables { get; } =
    [
        new("tenancy.tenants", "id slug name legal_name status created_at currency language time_zone unit_system fiscal_year_start_month primary_colour logo_sha256 settings_changed_at demo_expires_at") { TenantColumn = "id" },
        new("tenancy.exports", "id requested_by requested_at hidden_fields ready_at expires_at size sha256 file_deleted_at"),
        new("tenancy.feedback", "id message sent_by reply_to page reference app_version device sent_at delivered_at"),
        new("assets.assets", "id code name type make model serial_number plate year acquired_on site_id status created_at changed_at disposed_at photo_bytes photo_content_type photo_sha256 fuel_tank_litres", "label_token search_text"),
        new("assets.meters", "id asset_id kind initial_reading installed_on status offset last_value last_read_at created_at changed_at"),
        new("assets.meter_events", "id meter_id asset_id kind occurred_at value_before value_after reason photos recorded_at recorded_by"),
        new("assets.meter_readings", "id meter_id value read_at recorded_at recorded_by"),
        new("assets.site_assignments", "id site_id from asset_id"),
        new("audit.anchors", "seq entry_hash anchored_at object_key key_id"),
        new("audit.envelope_countersignatures", "envelope_id key_id signature signed_at"),
        new("audit.exports", "id exported_at exported_by filters rows up_to_sequence"),
        new("audit.ledger_entries", "seq event_id event_type occurred_at recorded_at payload payload_hash prev_hash entry_hash"),
        new("audit.ledger_subjects", "seq actor entity_type entity_id site_id"),
        new("audit.signature_envelopes", "envelope_id record_type record_id record_version envelope_hash canonical device_id device_signature command_id received_at recorded_at ledger_event_id"),
        new("audit.verifications", "id verified_at verified_by valid entries_checked first_broken_sequence problem head_hash anchors_checked"),
        new("billing.subscriptions", "id terms status status_since trial_ends_at unpaid_since created_at"),
        new("billing.invoices", "id subscription_id number amount currency issued_on due_on paid_on recorded_at"),
        new("billing.usage_snapshots", "metric day value limit taken_at"),
        new("billing.upgrade_requests", "id feature requested_by requested_at closed_at"),
        new("documents.envelopes", "id type site_id shift_date shift_code reference subject_id content_hash pdf_hash issued_by issued_at signature signature_key_id signed_at", "token_hash"),
        new("documents.monthly_reports", "envelope_id month made_at", "pdf"),
        new("fieldops.checklist_templates", "id asset_type version required items published_at published_by"),
        new("fieldops.checklist_submissions", "root_id template_id asset_type template_version asset_id site_id operator_id submitted_at answers critical_items envelope_id command_id device_id received_at"),
        new("fieldops.safety_holds", "id asset_id site_id submission_id items opened_at opened_by"),
        new("fieldops.safety_hold_releases", "id asset_id released_at released_by reason"),
        new("fieldops.shift_entries", "root_id version status site_id asset_id meter_id meter_kind operator_id segment_no previous_root_id shift_date shift_code shift_starts_at shift_ends_at started_at start_value start_latitude start_longitude start_accuracy_m fuel_start_percent start_photo ended_at end_value end_latitude end_longitude end_accuracy_m fuel_end_percent end_photo stoppages remarks estimated flags corrected_by correction_reason envelope_id command_id device_id received_at"),
        new("flags.tenant_flags", "id key subject value changed_at"),
        new("fuel.storages", "id site_id code kind product name capacity_litres meter_serial status created_at changed_at"),
        new("fuel.calibrations", "id storage_id number effective_from points created_at"),
        new("fuel.opening_stocks", "id storage_id number measured_on dip_cm litres calibration_number reason recorded_by recorded_at"),
        new("fuel.prices", "id month price_per_litre currency set_at set_by"),
        new("fuel.deliveries", "id storage_id site_id supplier note_number ordered_litres delivered_litres dip_before_mm dip_after_mm temperature_c at note_photo meter_photo litres_before litres_after measured_litres calibration_number flags signer_id device_id envelope_id command_id record_hash received_at"),
        new("fuel.dips", "id storage_id site_id dip_mm at photo litres calibration_number flags signer_id device_id envelope_id command_id record_hash received_at"),
        new("fuel.dispenses", "id storage_id site_id asset_id litres totalizer_before totalizer_after meter_id meter_reading at totalizer_before_photo totalizer_after_photo meter_photo flags signer_id receiver_id device_id envelope_id receiver_envelope_id command_id record_hash received_at"),
        new("fuel.other_uses", "id storage_id site_id kind counterparty litres reason totalizer_before totalizer_after photo_before photo_after at flags signer_id device_id envelope_id command_id record_hash received_at"),
        new("fuel.other_use_decisions", "other_use_id storage_id site_id verdict note decided_by decided_at"),
        new("identity.users", "id kind status first_name last_name email phone employee_id subject roles linked_field_user_id created_at changed_at deactivated_at", "pin_hash pin_failures pin_locked_until"),
        new("identity.roles", "id code name description based_on office permissions field_levels created_at updated_at"),
        new("identity.default_role_settings", "id role field_levels"),
        new("identity.devices", "id site_id name model platform app_version role status public_key_x public_key_y enrolled_at last_seen_at revoked_at revoked_by", "pin_key"),
        new("identity.invitations", "id user_id channel created_at expires_at accepted_at revoked_at", "token_hash"),
        new("identity.sign_in_failures", "id user_id reason ip_address occurred_at"),
        new("identity.support_consents", "id created_at expires_at created_by used_at", "code_hash"),
        new("identity.support_sessions", "id mode operator_subject operator_name reason consent_id started_at ends_at ended_at ended_by"),
        new("imports.jobs", "id kind file_name size sha256 requested_by status commit_requested_by scanner rows errors warnings created updated unchanged uploaded_at changed_at file_deleted_at"),
        new("integrity.flags", "id rule severity subject_type subject_id key site_id related evidence details opened_at closed_at close_reason closed_by fraud_suspected_at settlement_reason settlement_comment settlement_proposed_at settlement_proposed_by case_id"),
        new("integrity.cases", "id site_id title assignee opened_at opened_by resolved_at resolved_by resolution resolution_comment"),
        new("integrity.case_comments", "id case_id at by text"),
        new("integrity.rule_settings", "id rule enabled thresholds changed_at changed_by"),
        new("inventory.goods_receipts", "id warehouse_id year sequence currency header lines opening_id signed_delivery_id posted_at posted_by"),
        new("inventory.stock_issues", "id warehouse_id work_order_id asset_id reason currency lines issued_at issued_by signed_issue_id"),
        new("inventory.signed_issues", "id warehouse_id work_order_id asset_id reason lines signed_at received_at issuer_id receiver_id issuer_envelope_id receiver_envelope_id site_id device_id command_id record_hash flags"),
        new("inventory.unposted_issues", "id warehouse_id code status opened_at settled_at settled_by corrections closed_for"),
        new("inventory.signed_deliveries", "id warehouse_id supplier reference note lines signed_at received_at signer_id envelope_id site_id device_id command_id record_hash flags"),
        new("inventory.waiting_deliveries", "id warehouse_id status opened_at settled_at settled_by receipt_id closed_for"),
        new("inventory.stock_returns", "id warehouse_id issue_id currency lines returned_at returned_by"),
        new("inventory.worn_parts", "id warehouse_id work_order_id asset_id note currency lines taken_at taken_by"),
        new("inventory.bin_moves", "id warehouse_id lines moved_at moved_by"),
        new("inventory.stock_adjustments", "id warehouse_id reason currency lines status submitted_at submitted_by decided_at decided_by rejected_for"),
        new("inventory.stock_transfers", "id from_id to_id year sequence header currency lines status prepared_at prepared_by cancelled_at cancelled_by dispatched_at dispatched_by received_at received_by arrival settlements"),
        new("inventory.transit_entries", "id transfer_id line item_id quantity unit value currency lot serial posted_at"),
        new("inventory.items", "id code sheet is_archived stocked_since created_at changed_at"),
        new("inventory.stock_balances", "id warehouse_id item_id unit currency quantity value"),
        new("inventory.stock_entries", "id warehouse_id item_id quantity unit value currency document_kind document_id posted_at lot serial bin_id"),
        new("inventory.opening_balances", "id warehouse_id currency lines status submitted_at submitted_by decided_at decided_by reason receipt_id"),
        new("inventory.bins", "id warehouse_id code name status"),
        new("inventory.stock_placements", "id warehouse_id item_id bin_id lot quantity"),
        new("inventory.stock_lots", "id warehouse_id item_id lot quantity"),
        new("inventory.stock_serials", "id item_id serial warehouse_id bin_id"),
        new("inventory.warehouse_keepers", "id warehouse_id user_id from_day to_day"),
        new("inventory.warehouses", "id site_id name kind status created_at changed_at", "name_key"),
        new("maintenance.component_types", "id name_key sheet library_key status created_at changed_at archived_at"),
        new("maintenance.installations", "id asset_id position_key part cost removal removed_at"),
        new("maintenance.plan_baselines", "id plan_task_id asset_id since"),
        new("maintenance.field_reports", "id work_order_id site_id signer_id device_id envelope_id command_id received_at record applied flags"),
        new("maintenance.part_issues", "id work_order_id asset_id currency amount issued_at"),
        new("maintenance.downtime_events", "id asset_id site_id started_at ended_at cause source work_order_id placed note"),
        new("maintenance.preventive_plans", "id name asset_type asset_id site_id tasks is_archived created_at"),
        new("maintenance.procurement_alerts", "id installation_id site_id status figures order_reference dismiss_reason in_stock raised_at escalated_at"),
        new("maintenance.settings", "id buffer_days due_soon_days due_soon_share_percent"),
        new("maintenance.work_orders", "id site_id asset_id asset_code year sequence type priority status description downtime_required machine_stopped photos replacement plan tasks labour parts costs reason requested_by requested_at plan_task_id completed_at cancelled_at changed_at stopped_at started_at"),
        new("materials.materials", "id code name kind density_versions status created_at changed_at archived_at"),
        new("notifications.notifications", "id recipient_id type parameters link site_id source_event_id created_at read_at"),
        new("notifications.preferences", "user_id type channel enabled changed_at"),
        new("notifications.rule_settings", "id type enabled changed_at changed_by"),
        new("notifications.push_subscriptions", "id owner owner_id site_id created_at", "endpoint"),
        new("notifications.email_deliveries", "id recipient_id kind subject status attempts last_error created_at sent_at next_attempt_at", "key text"),
        new("notifications.message_deliveries", "id recipient_id channel text status attempts last_error created_at sent_at next_attempt_at", "key"),
        new("organization.sites", "id code name type address_line city region postal_code country location boundary time_zone currency status created_at changed_at archived_at"),
        new("organization.shift_patterns", "id site_id effective_from shifts created_at changed_at"),
        new("organization.shift_instances", "id site_id date shift_code shift_name starts_at ends_at time_zone"),
        new("organization.non_working_days", "id site_id date kind name changed_at"),
        new("sales.customers", "id code legal_name tax_id addresses contacts payment_terms_days basis allowed_site_ids credit_limit status blocked_reason created_at changed_at"),
        new("sales.products", "id code name material_id sale_unit status created_at changed_at"),
        new("sales.price_lists", "id site_id customer_id currency effective_from lines status created_at changed_at"),
        new("sales.orders", "id customer_id site_id product_id quantity unit deliver_from deliver_to reference status cancel_reason created_at changed_at"),
        new("sales.settings", "id order_tolerance_percent"),
        new("sync.command_evidence", "device_id command_id sha256 size content_type recorded_at"),
        new("sync.processed_commands", "device_id command_id outcome code record_id flags handled_at"),
        new("sync.unhandled_commands", "id device_id sequence type device_time reason received_at body signature"),
        new("sync.waiting_commands", "id device_id sequence type device_time received_at clock_offset_ms body signature"),
        new("verification.review_items", "id record_type record_id record_version record_hash site_id produced_by asset_id covered_from covered_to flags risk status created_at due_at escalated_at policy_version corrected_by"),
        new("verification.review_actions", "id item_id kind actor reason_code comment record_hash at batch_id"),
        new("verification.review_batches", "id actor at item_ids record_hashes"),
        new("verification.review_policies", "id record_type version effective_from auto_approve four_eyes_hours four_eyes_share sla_hours escalate_to published_at published_by"),
        new("weighbridge.haulers", "id name phone status created_at changed_at", "name_key"),
        new("weighbridge.trucks", "id plate hauler_id tare_kg tare_on tare_method max_payload_kg axles status created_at changed_at", "plate_key"),
        new("weighbridge.numbering_settings", "id policy stored_tare_allowed changed_at"),
        new("weighbridge.number_blocks", "id site_id device_id first last next status reserved_at closed_at"),
        new("weighbridge.scale_tickets", "id site_id device_id number provisional_number weighmaster direction truck_id driver customer_id product_id order_id first_kg first_at first_source first_photo second_kg second_at second_source second_photo net_kg tonnes cubic_metres_loose priced_quantity amount sale flags override_by override_reason issued_at command_id envelope_id customer_signature corrects_reversal_id corrects_ticket_id"),
        new("weighbridge.ticket_reversals", "id site_id device_id ticket_id reason weighmaster envelope_id command_id record_hash requested_at status decided_by decided_at decline_reason"),
        new("weighbridge.daily_closes", "id site_id day from_at to_at totals totals_hash weighmaster device_id envelope_id command_id record_hash closed_at"),
    ];

    /// <summary>The tables as written for a requester who cannot read <paramref name="hiddenFields"/>.</summary>
    public static IReadOnlyList<ExportedTable> For(IReadOnlyCollection<string> hiddenFields)
    {
        ArgumentNullException.ThrowIfNull(hiddenFields);
        return [.. Tables.Select(table => table with
        {
            Columns = string.Join(' ', table.Columns.Split(' ').Where(column => !Hidden($"{table.Name}.{column}", hiddenFields))),
        })];
    }

    private static bool Hidden(string column, IReadOnlyCollection<string> hiddenFields) =>
        Restricted.TryGetValue(column, out var fields) && fields.Any(hiddenFields.Contains);
}
