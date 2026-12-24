using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Storage;
using Karry.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.TenantIsolationTests;

/// <summary>
/// The real host (all modules) on a database prepared like an environment, with two tenants: A holds the data under
/// attack, B is the attacker.
/// </summary>
public sealed class IsolationHost : IAsyncLifetime
{
    private PostgresServer? server;
    private Factory? factory;

    public KarryDatabase Database { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public SeededTenant A { get; private set; } = null!;

    public SeededTenant B { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        server = await PostgresServer.StartAsync();
        Database = await server.NewKarryDatabaseAsync();
        factory = new Factory(Database.App);
        await MigrationRunner.MigrateAsync(factory.Services, Database.Owner, CancellationToken.None);
        Client = factory.CreateClient();

        A = await ProvisionAsync("iso-carriere-a", "Isolation Carrière Alpha");
        B = await ProvisionAsync("iso-carriere-b", "Isolation Carrière Bravo");

        // Module data of tenant A is seeded here as modules add tenant-owned resources (P1.6+).
        // Identity (P1.8): a user of A to steal, and B's attacker is an active Tenant Admin of B, so user-management
        // endpoints really run (and must stay inside B) instead of stopping at "admin required".
        AUser = await SeedUserAsync(new(A.Id, "Alphauser", "alpha.victim@iso-a.test", Subject: null));
        await SeedUserAsync(new(B.Id, "Bravoadmin", "bravo.admin@iso-b.test", AttackerSubject));
        // Identity (P1.9): a custom role of A to read, change or delete.
        ARole = await SeedRoleAsync();
        // Organization (P1.11): a site of A to read, change, archive or restore.
        ASite = await SeedSiteAsync();
        await SeedShiftsAsync();
        // Materials (P1.12): a material of A with a future density version (on AShiftDate) to change or remove.
        AMaterial = await SeedMaterialAsync();
        // Maintenance (P4.1): a part of A's catalogue, to read, change, archive or restore.
        AComponentType = await SeedComponentTypeAsync();
        // Inventory (P5.1): a store of A on its site, to read, change, archive or restore.
        await SeedInventoryAsync();
        // Sales (P3.1): a customer of A with a credit limit, to read, change, block or unblock.
        ACustomer = await SeedCustomerAsync();
        // Sales (P3.1): a product of A and a future price list version of A's site, to change or withdraw.
        AProduct = await SeedProductAsync();
        APriceList = await SeedPriceListAsync();
        // Sales (P3.6): an open order of A's customer at A's site, to read, change, fulfil or cancel.
        AOrder = await SeedOrderAsync();
        // Weighbridge (P3.2): a hauler of A and its truck, to read, change, verify, archive or restore.
        AHauler = await SeedHaulerAsync();
        ATruck = await SeedTruckAsync();
        // Fuel (P3.8): a tank of A on its site, to read, change, archive or restore.
        AStorage = await SeedStorageAsync();
        await SeedCalibrationAsync();
        await SeedOpeningStockAsync();
        await SeedFuelPriceAsync();
        await SeedDipAsync();
        await SeedDeliveryAsync();
        await SeedDispenseAsync();
        AOtherUse = await SeedOtherUseAsync();
        ANumberBlock = await SeedNumberBlockAsync();
        ATicket = await SeedTicketAsync();
        AReversal = await SeedReversalAsync();
        // Weighbridge (P3.6): A's site's day closed; only its desk reads it.
        AClose = await SeedCloseAsync();
        // Assets (P1.13): a machine of A on its site, to read, change, move or dispose.
        AAsset = await SeedAssetAsync();
        AMeter = await SeedMeterAsync();
        // Maintenance (P4.2): a part fitted on A's machine, to read or remove.
        AInstallation = await SeedInstallationAsync();
        AAlert = await SeedAlertAsync();
        AWorkOrder = await SeedWorkOrderAsync();
        await SeedPartIssueAsync();
        APlan = await SeedPlanAsync();
        ADowntime = await SeedDowntimeAsync();
        // Imports (P1.14): a validated import of A without errors (to read, commit or discard), with an issue and a preview row.
        AImport = await SeedImportAsync();
        // Field tablets (P1.15): an enrolled tablet of A on its site, to list or revoke.
        ADevice = await SeedDeviceAsync();
        // Support access (P1.16): a running break-glass session of a Karry operator on A, to list or end.
        ASupportSession = await SeedSupportSessionAsync();
        // Signatures (P2.3): a stored signature envelope of A, whose verification B must not read.
        AEnvelope = await SeedEnvelopeAsync();
        AReport = await SeedMonthlyReportAsync();
        await SeedPhoneMessageAsync();
        AExport = await SeedExportAsync();
        await SeedUserAsync(new(A.Id, "Alphaadmin", "alpha.admin@iso-a.test", AdminSubjectOfA));
        // Shift entries (P2.4): a closed entry of A on its machine, whose list and versions B must not read.
        AEntry = await SeedShiftEntryAsync();
        // Pre-start checklists (P2.6): A's excavator checklist, whose item text B must never read.
        await SeedChecklistAsync();
        // Safety holds (P2.6): an open hold on A's machine, which B must never release.
        AHold = await SeedHoldAsync();
        // Integrity flags (P2.7): an open flag of A on its site, whose key (Alphaflag) B must never read.
        AFlag = await SeedFlagAsync();
        ACase = await SeedCaseAsync();
        // Review items (P2.8): a pending item of A on its site, which B must never read, approve or reject.
        AReviewItem = await SeedReviewItemAsync();
        // A notification of A (its link, /alpha-notice, is a marker too): B never reads or marks it.
        ANotification = await SeedNotificationAsync();
    }

    /// <summary>ID of an open continuity gap of tenant A (its key, <c>Alphaflag</c>, is a marker too): B never settles it.</summary>
    public Guid AFlag { get; private set; }

    public Guid ACase { get; private set; }

    /// <summary>ID of a pending review item of tenant A (its record hash, <c>sha256:a1…</c>, is a marker too).</summary>
    public Guid AReviewItem { get; private set; }

    /// <summary>ID of a notification of a person of tenant A.</summary>
    public Guid ANotification { get; private set; }

    /// <summary>ID of an open safety hold on tenant A's machine.</summary>
    public Guid AHold { get; private set; }

    /// <summary>The asset type of tenant A's checklist (B asks for the same type: it must get its own, never A's).</summary>
    public const string AChecklistType = "excavator";

    /// <summary>ID of a shift entry of tenant A (its remarks, <c>Alphaentry</c>, and end value, 4250.5, are markers too).</summary>
    public Guid AEntry { get; private set; }

    /// <summary>ID of a signature envelope of tenant A (its record type, <c>alpha.envelope</c>, is a marker too).</summary>
    public Guid AEnvelope { get; private set; }

    public Guid AReport { get; private set; }

    /// <summary>ID of a support session on tenant A (its operator name, <c>Alphasupport</c>, is a marker too).</summary>
    public Guid ASupportSession { get; private set; }

    /// <summary>ID of tenant A's tablet (its name, <c>Alphatablet</c>, is a marker too).</summary>
    public Guid ADevice { get; private set; }

    /// <summary>ID of tenant A's import (its file, <c>Alphaimport.xlsx</c>, and its row key, <c>ALPHA-IMPORT</c>, are markers too).</summary>
    public Guid AImport { get; private set; }

    /// <summary>ID of tenant A's hour meter on its asset, with one reading (value 4242.5, a marker too).</summary>
    public Guid AMeter { get; private set; }

    /// <summary>ID of tenant A's asset (its name, <c>Alphamachine</c>, code, <c>ALPHA-PEL</c>, and plate, <c>ALPHA 0001</c>, are markers too).</summary>
    public Guid AAsset { get; private set; }

    /// <summary>The token on tenant A's asset label (<c>KRY1:</c> + token, scanned in B, must be unknown: TC-P1-AST-001).</summary>
    public const string ALabelToken = "ALPHALABELTQKENAAAAAAAAAAA";

    /// <summary>ID of tenant A's material (its name, <c>Alphamaterial</c>, and code, <c>ALPHA-MAT</c>, are markers too).</summary>
    public Guid AMaterial { get; private set; }

    public Guid AComponentType { get; private set; }

    public Guid AWarehouse { get; private set; }

    public Guid AKeeperDuty { get; private set; }

    public Guid AStockItem { get; private set; }

    public Guid AReceipt { get; private set; }

    public Guid AIssue { get; private set; }

    public Guid AReturn { get; private set; }

    public Guid AWornParts { get; private set; }

    public Guid AnAdjustment { get; private set; }

    /// <summary>An issue signed on a tablet that waits for a person.</summary>
    public Guid ASignedIssue { get; private set; }

    /// <summary>A delivery signed on a tablet that waits for its prices.</summary>
    public Guid ASignedDelivery { get; private set; }

    public Guid ATransfer { get; private set; }

    public Guid AOpening { get; private set; }

    public Guid ABin { get; private set; }

    public Guid AInstallation { get; private set; }

    public Guid AAlert { get; private set; }

    public Guid AWorkOrder { get; private set; }

    public Guid APlan { get; private set; }

    public Guid ADowntime { get; private set; }

    public Guid ACustomer { get; private set; }

    public Guid AProduct { get; private set; }

    public Guid APriceList { get; private set; }

    /// <summary>An open order of A (reference <c>Alphaorder</c>, 4 242.424 t).</summary>
    public Guid AOrder { get; private set; }

    public Guid AHauler { get; private set; }

    public Guid ATruck { get; private set; }

    public Guid AStorage { get; private set; }

    public Guid AOtherUse { get; private set; }

    /// <summary>An open block of A's ticket numbers, so voiding it is an attack too.</summary>
    public Guid ANumberBlock { get; private set; }

    /// <summary>A scale ticket of A (net 24 242 kg).</summary>
    public Guid ATicket { get; private set; }

    /// <summary>A pending reversal of A's ticket (reason <c>Alphareversal</c>), to read, countersign or decline.</summary>
    public Guid AReversal { get; private set; }

    /// <summary>A daily close of A (P3.6 slice 9): its PDF is never B's.</summary>
    public Guid AClose { get; private set; }

    /// <summary>Date of tenant A's future pattern version and non-working day (their names, <c>Alphashift</c> and <c>Alphaday</c>, are markers).</summary>
    public const string AShiftDate = "2099-01-01";

    /// <summary>ID of tenant A's site (its name, <c>Alphasite</c>, is a marker too).</summary>
    public Guid ASite { get; private set; }

    /// <summary>Code of tenant A's custom role (its name, <c>Alpharole</c>, is a marker too).</summary>
    public string ARole { get; private set; } = null!;

    public const string AttackerSubject = "attacker-b";

    public SeededUser AUser { get; private set; } = null!;

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (factory is not null)
        {
            await factory.DisposeAsync();
        }

        if (server is not null)
        {
            await server.DisposeAsync();
        }
    }

    private async Task<SeededTenant> ProvisionAsync(string slug, string name)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenancy/tenants") { Content = JsonContent.Create(new { slug, name }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForPlatformOperator());
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        var response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        return new SeededTenant(id, slug, name);
    }

    /// <summary>Runs one seeding statement as the database owner (row-level security does not apply), with its positional parameters.</summary>
    private async Task ExecuteAsync(string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(Database.Admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters)
        {
            command.Parameters.AddWithValue(parameter);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts one seeded record whose new ID is the statement's first parameter (<c>$1</c>) and returns that ID.</summary>
    private async Task<Guid> InsertAsync(string sql, params object[] parameters)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(sql, [id, .. parameters]);
        return id;
    }

    private async Task<SeededUser> SeedUserAsync(UserSeed user)
    {
        var (tenant, lastName, email, subject) = user;
        var id = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(Database.Admin);
        await connection.OpenAsync();
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO identity.users (id, tenant_id, kind, status, first_name, last_name, email, subject, roles, created_at)
            VALUES ($1, $2, 'Office', 'Active', 'Isolation', $3, $4, $5, '[{"role":"tenant-admin","siteId":null}]', now())
            """, connection);
        insert.Parameters.AddWithValue(id);
        insert.Parameters.AddWithValue(tenant);
        insert.Parameters.AddWithValue(lastName);
        insert.Parameters.AddWithValue(email);
        insert.Parameters.AddWithValue((object?)subject ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync();
        return new SeededUser(id, lastName, email);
    }

    private Task<Guid> SeedSiteAsync() => InsertAsync(
            """
            INSERT INTO organization.sites (id, tenant_id, code, name, type, address_line, city, country, location, time_zone, status, created_at, changed_at)
            VALUES ($1, $2, 'ALPHA-SITE', $3, 'Quarry', 'Route 1', 'Tunis', 'TN', ST_SetSRID(ST_MakePoint(10.0, 36.8), 4326), 'Africa/Tunis', 'Active', now(), now())
            """, A.Id, "Alphasite");

    private Task<Guid> SeedAssetAsync() => InsertAsync(
            $$"""
            WITH asset AS (
              INSERT INTO assets.assets (id, tenant_id, code, name, type, make, model, plate, site_id, status, label_token, created_at, changed_at)
              VALUES ($1, $2, 'ALPHA-PEL', $3, 'excavator', 'Caterpillar', '336', 'ALPHA 0001', $4, 'Active', '{{ALabelToken}}', now(), now())
              RETURNING id, tenant_id, site_id)
            INSERT INTO assets.site_assignments (tenant_id, asset_id, site_id, "from") SELECT tenant_id, id, site_id, now() FROM asset
            """, A.Id, "Alphamachine", ASite);

    private Task<Guid> SeedDeviceAsync() => InsertAsync(
            """
            INSERT INTO identity.devices (id, tenant_id, site_id, name, public_key_x, public_key_y, pin_key, status, enrolled_at)
            VALUES ($1, $2, $3, 'Alphatablet', $4, $4, $4, 'Active', now())
            """, A.Id, ASite, new byte[32]);

    private Task<Guid> SeedSupportSessionAsync() => InsertAsync(
            """
            INSERT INTO identity.support_sessions (id, tenant_id, mode, operator_subject, operator_name, reason, started_at, ends_at)
            VALUES ($1, $2, 'BreakGlass', 'op-alpha', 'Alphasupport', 'Alpha incident: the customer cannot be reached tonight', now(), now() + interval '1 hour')
            """, A.Id);

    private Task<Guid> SeedMonthlyReportAsync() => InsertAsync(
            """
            INSERT INTO documents.monthly_reports (envelope_id, tenant_id, month, pdf, made_at)
            VALUES ($1, $2, DATE '2026-01-01', 'A6c706861', now())
            """, A.Id);

    private Task<Guid> SeedPhoneMessageAsync() => InsertAsync(
            """
            INSERT INTO notifications.message_deliveries (id, tenant_id, recipient_id, channel, key, text, status, attempts, next_attempt_at, created_at)
            VALUES ($1, $2, gen_random_uuid(), 'sms', 'alpha-message', 'Alpha message text', 'Sent', 1, now(), now())
            """, A.Id);

    private Task<Guid> SeedExportAsync() => InsertAsync(
            """
            INSERT INTO tenancy.exports (id, tenant_id, requested_at, hidden_fields, ready_at, expires_at, size, sha256)
            VALUES ($1, $2, now() - interval '2 hours', '{}', now() - interval '2 hours', now() + interval '6 days', 1, 'alpha-export')
            """, A.Id);

    /// <summary>A real administrator of tenant A, for what only A may do with its own data.</summary>
    public const string AdminSubjectOfA = "admin-a";

    public IServiceProvider Services => factory!.Services;

    /// <summary>The same server with some services replaced, for one test.</summary>
    public WebApplicationFactory<Program> With(Action<IServiceCollection> replace) =>
        factory!.WithWebHostBuilder(builder => builder.ConfigureTestServices(replace));

    /// <summary>The ID of a ready export of A, to download from outside.</summary>
    public Guid AExport { get; private set; }

    private Task<Guid> SeedEnvelopeAsync() => InsertAsync(
            """
            INSERT INTO audit.signature_envelopes (envelope_id, tenant_id, record_type, record_id, record_version, envelope_hash, canonical, device_id, device_signature, command_id, received_at)
            VALUES ($1, $2, 'alpha.envelope', gen_random_uuid(), 1, 'sha256:' || repeat('a', 64), '{"alpha":"envelope"}', $3, repeat('A', 86), gen_random_uuid(), now())
            """, A.Id, ADevice);

    private Task SeedChecklistAsync() => ExecuteAsync(
            """
            INSERT INTO fieldops.checklist_templates (id, tenant_id, asset_type, version, required, items, published_at)
            VALUES (gen_random_uuid(), $1, $2, 1, true,
                '[{"code":"brakes","texts":{"fr":"Alphachecklist"},"critical":true,"photoOnNotOk":true}]', now())
            """, A.Id, AChecklistType);

    private Task<Guid> SeedFlagAsync() => InsertAsync(
            """
            INSERT INTO integrity.flags (id, tenant_id, rule, severity, subject_type, subject_id, key, site_id, related, evidence, details, opened_at)
            VALUES ($1, $2, 'RULE-FO-01', 'high', 'meter', gen_random_uuid(), 'Alphaflag', $3, '[]', '[]', '{}', now())
            """, A.Id, ASite);

    private Task<Guid> SeedCaseAsync() => InsertAsync(
            """
            INSERT INTO integrity.cases (id, tenant_id, site_id, title, opened_at)
            VALUES ($1, $2, $3, 'Alphacase', now())
            """, A.Id, ASite);

    private Task<Guid> SeedNotificationAsync() => InsertAsync(
            """
            INSERT INTO notifications.notifications (id, tenant_id, recipient_id, type, parameters, link, site_id, source_event_id, created_at)
            VALUES ($1, $2, gen_random_uuid(), 'review.rejected', '{}', '/alpha-notice', NULL, gen_random_uuid(), now())
            """, A.Id);

    private Task<Guid> SeedReviewItemAsync() => InsertAsync(
            """
            INSERT INTO verification.review_items (id, tenant_id, record_type, record_id, record_version, record_hash, site_id, produced_by, asset_id,
              covered_from, covered_to, flags, status, created_at)
            VALUES ($1, $2, 'fieldops.shift_entry', gen_random_uuid(), 2, 'sha256:a1a1a1a1', $3, gen_random_uuid(), NULL, now(), NULL, '[]', 'pending', now())
            """, A.Id, ASite);

    private Task<Guid> SeedHoldAsync() => InsertAsync(
            """
            INSERT INTO fieldops.safety_holds (id, tenant_id, asset_id, site_id, submission_id, items, opened_at, opened_by)
            VALUES ($1, $2, $3, $4, gen_random_uuid(), ARRAY['brakes'], now(), gen_random_uuid())
            """, A.Id, AAsset, ASite);

    /// <summary>A's ended shift entry (its open and closed versions) on A's site, machine, meter, envelope and tablet.</summary>
    private async Task<Guid> SeedShiftEntryAsync()
    {
        var id = Guid.CreateVersion7();
        foreach (var version in new[] { 1, 2 })
        {
            await ExecuteAsync(
                """
                INSERT INTO fieldops.shift_entries (tenant_id, root_id, version, status, site_id, asset_id, meter_id, meter_kind, operator_id, segment_no,
                    started_at, start_value, fuel_start_percent, start_photo, ended_at, end_value, fuel_end_percent, end_photo, stoppages, remarks, estimated, flags,
                    envelope_id, command_id, device_id, received_at)
                VALUES ($1, $2, $3, CASE WHEN $3 = 1 THEN 'Open' ELSE 'Closed' END, $4, $5, $6, 'hours', gen_random_uuid(), 1,
                    now() - interval '8 hours', 4242.5, 80, 'sha256:' || repeat('a', 64),
                    CASE WHEN $3 = 2 THEN now() END, CASE WHEN $3 = 2 THEN 4250.5 END, CASE WHEN $3 = 2 THEN 40 END, CASE WHEN $3 = 2 THEN 'sha256:' || repeat('b', 64) END,
                    '[]', 'Alphaentry', false, '{}', $7, gen_random_uuid(), $8, now())
                """, A.Id, id, version, ASite, AAsset, AMeter, AEnvelope, ADevice);
        }

        return id;
    }

    private Task<Guid> SeedImportAsync() => InsertAsync(
            """
            WITH job AS (
              INSERT INTO imports.jobs (id, tenant_id, kind, file_name, size, sha256, requested_by, status, rows, errors, warnings, created, updated, unchanged, uploaded_at, changed_at)
              VALUES ($1, $2, 'assets', 'Alphaimport.xlsx', 4096, repeat('a', 64), 'admin-a', 'Validated', 1, 0, 1, 0, 0, 0, now(), now())
              RETURNING id, tenant_id),
            issue AS (
              INSERT INTO imports.issues (tenant_id, job_id, sequence, row, "column", cell, code, severity) SELECT tenant_id, id, 1, 1, 'colour', 'C1', 'imports.column_unknown', 'warning' FROM job)
            INSERT INTO imports.rows (tenant_id, job_id, row, key, action) SELECT tenant_id, id, 2, 'ALPHA-IMPORT', 'create' FROM job
            """, A.Id);

    private async Task<Guid> SeedMeterAsync()
    {
        var id = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(Database.Admin);
        await connection.OpenAsync();
        await using var insert = new NpgsqlCommand(
            """
            WITH meter AS (
              INSERT INTO assets.meters (id, tenant_id, asset_id, kind, initial_reading, installed_on, status, "offset", last_value, last_read_at, created_at, changed_at)
              VALUES ($1, $2, $3, 'Hours', 4242.5, '2026-01-01', 'Ok', 0, 4242.5, '2026-01-01T00:00:00Z', now(), now())
              RETURNING id, tenant_id)
            INSERT INTO assets.meter_readings (id, tenant_id, meter_id, value, read_at, recorded_at)
            SELECT gen_random_uuid(), tenant_id, id, 4242.5, '2026-01-01T00:00:00Z', now() FROM meter
            """, connection);
        insert.Parameters.AddWithValue(id);
        insert.Parameters.AddWithValue(A.Id);
        insert.Parameters.AddWithValue(AAsset);
        await insert.ExecuteNonQueryAsync();

        // A meter event (P2.7), whose reason (Alphameterevent) B must never read.
        await using var meterEvent = new NpgsqlCommand(
            """
            INSERT INTO assets.meter_events (id, tenant_id, meter_id, asset_id, kind, occurred_at, value_before, value_after, reason, photos, recorded_at)
            VALUES (gen_random_uuid(), $2, $1, $3, 'Failed', '2026-01-02T00:00:00Z', NULL, NULL, 'Alphameterevent', ARRAY['sha256:' || repeat('a', 64)], now())
            """, connection);
        meterEvent.Parameters.AddWithValue(id);
        meterEvent.Parameters.AddWithValue(A.Id);
        meterEvent.Parameters.AddWithValue(AAsset);
        await meterEvent.ExecuteNonQueryAsync();
        return id;
    }

    private Task<Guid> SeedCustomerAsync() => InsertAsync(
            """
            INSERT INTO sales.customers (id, tenant_id, code, legal_name, tax_id, addresses, contacts, payment_terms_days, basis,
                                         allowed_site_ids, credit_limit, status, created_at, changed_at)
            VALUES ($1, $2, 'ALPHA-CLI', $3, 'ALPHATAX42', '[]', '[{"Name":"Alphacontact","Role":null,"Phone":null,"Email":null}]', 30, 'Tonnes',
                    '[]', '777777.00 TND', 'Active', now(), now())
            """, A.Id, "Alphacustomer");

    private Task<Guid> SeedOrderAsync() => InsertAsync(
            """
            INSERT INTO sales.orders (id, tenant_id, customer_id, site_id, product_id, quantity, unit, deliver_from, deliver_to, reference, status,
                                      created_at, changed_at)
            VALUES ($1, $2, $4, $3, $5, 4242.424, 't', DATE '2099-01-01', DATE '2099-01-31', 'Alphaorder', 'Open', now(), now())
            """, A.Id, ASite, ACustomer, AProduct);

    private Task<Guid> SeedHaulerAsync() => InsertAsync(
            """
            INSERT INTO weighbridge.haulers (id, tenant_id, name, name_key, phone, status, created_at, changed_at)
            VALUES ($1, $2, $3, upper($3), '+216 99 424 242', 'Active', now(), now())
            """, A.Id, "Alphahauler");

    /// <summary>Unverified, so verifying it is an attack too (it would close A's review flag).</summary>
    private Task<Guid> SeedTruckAsync() => InsertAsync(
            """
            INSERT INTO weighbridge.trucks (id, tenant_id, plate, plate_key, hauler_id, tare_kg, tare_on, tare_method, max_payload_kg, axles, status,
                                            created_at, changed_at)
            VALUES ($1, $2, 'ALPHA 4242', 'ALPHA4242', $3, 14243, DATE '2026-01-02', 'Weighed', 26000, '2+3', 'Unverified', now(), now())
            """, A.Id, AHauler);

    private Task<Guid> SeedStorageAsync() => InsertAsync(
            """
            INSERT INTO fuel.storages (id, tenant_id, site_id, code, kind, product, name, capacity_litres, status, created_at, changed_at)
            VALUES ($1, $2, $3, 'ALPHA-TANK', 'Tank', 'Diesel', 'Alphatank', 31313.13, 'Active', now(), now())
            """, A.Id, ASite);

    private Task<Guid> SeedCalibrationAsync() => InsertAsync(
            """
            INSERT INTO fuel.calibrations (id, tenant_id, storage_id, number, effective_from, points, created_at)
            VALUES ($1, $2, $3, 1, DATE '2026-01-02', '[["0","0"],["100","31217.31"]]', now())
            """, A.Id, AStorage);

    private Task<Guid> SeedOpeningStockAsync() => InsertAsync(
            """
            INSERT INTO fuel.opening_stocks (id, tenant_id, storage_id, number, measured_on, dip_cm, litres, calibration_number, recorded_by, recorded_at)
            VALUES ($1, $2, $3, 1, DATE '2026-01-03', 41.9, 13079.57, 1, 'alpha-keeper', now())
            """, A.Id, AStorage);

    private Task<Guid> SeedFuelPriceAsync() => InsertAsync(
            """
            INSERT INTO fuel.prices (id, tenant_id, month, price_per_litre, currency, set_at, set_by)
            VALUES ($1, $2, DATE '2026-01-01', 1.5, 'EUR', now(), 'alpha-admin')
            """, A.Id);

    private Task<Guid> SeedDipAsync() => InsertAsync(
            """
            INSERT INTO fuel.dips (id, tenant_id, storage_id, site_id, dip_mm, at, photo, litres, calibration_number, flags, signer_id, device_id, envelope_id, command_id, record_hash, received_at)
            VALUES ($1, $2, $3, $4, 419, now(), 'sha256:' || repeat('a', 64), 27272.72, 1, '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:' || repeat('b', 64), now())
            """, A.Id, AStorage, ASite);

    private Task<Guid> SeedDeliveryAsync() => InsertAsync(
            """
            INSERT INTO fuel.deliveries (id, tenant_id, storage_id, site_id, supplier, note_number, ordered_litres, delivered_litres, dip_before_mm, dip_after_mm, at, note_photo,
                                         flags, signer_id, device_id, envelope_id, command_id, record_hash, received_at)
            VALUES ($1, $2, $3, $4, 'Alphasupplier', 'ALPHA-BL-77', 35353.53, 34343.43, 100, 500, now(), 'sha256:' || repeat('a', 64),
                    '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:' || repeat('b', 64), now())
            """, A.Id, AStorage, ASite);

    private Task<Guid> SeedDispenseAsync() => InsertAsync(
            """
            INSERT INTO fuel.dispenses (id, tenant_id, storage_id, site_id, asset_id, litres, totalizer_before, totalizer_after, at, totalizer_before_photo, totalizer_after_photo,
                                        flags, signer_id, receiver_id, device_id, envelope_id, receiver_envelope_id, command_id, record_hash, received_at)
            VALUES ($1, $2, $3, $4, gen_random_uuid(), 45454.54, 6161616.16, 6207070.70, now(), 'sha256:' || repeat('a', 64), 'sha256:' || repeat('b', 64),
                    '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:' || repeat('c', 64), now())
            """, A.Id, AStorage, ASite);

    private async Task<Guid> SeedOtherUseAsync()
    {
        var id = await InsertAsync(
            """
            INSERT INTO fuel.other_uses (id, tenant_id, storage_id, site_id, kind, counterparty, litres, reason, totalizer_before, totalizer_after, photo_before, photo_after, at,
                                         flags, signer_id, device_id, envelope_id, command_id, record_hash, received_at)
            VALUES ($1, $2, $3, $4, 'Generator', 'Alphagenerator', 52525.25, 'Alphareason for the generator', 1, 2, 'sha256:' || repeat('a', 64), 'sha256:' || repeat('b', 64), now(),
                    '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:' || repeat('c', 64), now())
            """, A.Id, AStorage, ASite);
        await ExecuteAsync(
            """
            INSERT INTO fuel.other_use_decisions (other_use_id, tenant_id, storage_id, site_id, verdict, note, decided_by, decided_at)
            VALUES ($1, $2, $3, $4, 'Declined', 'Alphadecline note', 'alpha-manager', now())
            """, [id, A.Id, AStorage, ASite]);
        return id;
    }

    private Task<Guid> SeedNumberBlockAsync() => InsertAsync(
            """
            INSERT INTO weighbridge.number_blocks (id, tenant_id, site_id, device_id, first, last, next, status, reserved_at)
            VALUES ($1, $2, $3, gen_random_uuid(), 4201, 4250, 4201, 'Open', now())
            """, A.Id, ASite);

    private Task<Guid> SeedTicketAsync() => InsertAsync(
            """
            INSERT INTO weighbridge.scale_tickets (id, tenant_id, site_id, device_id, number, weighmaster, direction, truck_id, product_id,
                first_kg, first_at, first_source, second_kg, second_at, second_source, net_kg, tonnes, priced_quantity, amount, sale, flags, envelope_id, command_id, issued_at)
            VALUES ($1, $2, $3, gen_random_uuid(), 4201, gen_random_uuid(), 'Outbound', $4, gen_random_uuid(),
                14242, now(), 'Manual', 38484, now(), 'Manual', 24242, 24.242, 24.242, 727.26,
                '{"basis":1,"price":{"priceListId":"00000000-0000-7000-8000-000000000001","unitPrice":30,"currency":"TND"}}', '[]', gen_random_uuid(), gen_random_uuid(), now())
            """, A.Id, ASite, ATruck);

    private Task<Guid> SeedReversalAsync() => InsertAsync(
            """
            INSERT INTO weighbridge.ticket_reversals (id, tenant_id, site_id, device_id, ticket_id, reason, weighmaster, envelope_id, command_id, record_hash,
                requested_at, status)
            VALUES ($1, $2, $3, gen_random_uuid(), $4, 'Alphareversal', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:a1a1a1a1', now(), 'Pending')
            """, A.Id, ASite, ATicket);

    private Task<Guid> SeedCloseAsync() => InsertAsync(
            """
            INSERT INTO weighbridge.daily_closes (id, tenant_id, site_id, day, from_at, to_at, totals, totals_hash, weighmaster, device_id, envelope_id,
                command_id, record_hash, closed_at)
            VALUES ($1, $2, $3, '2026-12-01', '2026-12-01T00:00:00Z', '2026-12-02T00:00:00Z',
                '{"tickets":1,"reversed":0,"netKg":24242,"products":[],"customers":[]}', 'sha256:a1close', gen_random_uuid(), gen_random_uuid(),
                gen_random_uuid(), gen_random_uuid(), 'sha256:a1close', now())
            """, A.Id, ASite);

    private Task<Guid> SeedProductAsync() => InsertAsync(
            """
            INSERT INTO sales.products (id, tenant_id, code, name, material_id, sale_unit, status, created_at, changed_at)
            VALUES ($1, $2, 'ALPHA-PRD', $3, $4, 'Tonnes', 'Active', now(), now())
            """, A.Id, "Alphaproduct", AMaterial);

    private Task<Guid> SeedPriceListAsync() => InsertAsync(
            """
            INSERT INTO sales.price_lists (id, tenant_id, site_id, customer_id, currency, effective_from, lines, status, created_at, changed_at)
            VALUES ($1, $2, $3, NULL, 'TND', DATE '2099-01-01', $4::jsonb, 'Active', now(), now())
            """, A.Id, ASite, $$"""[{"ProductId":"{{AProduct}}","UnitPrice":6543.21}]""");

    private Task<Guid> SeedMaterialAsync() => InsertAsync(
            $$"""
            INSERT INTO materials.materials (id, tenant_id, code, name, kind, density_versions, status, created_at, changed_at)
            VALUES ($1, $2, 'ALPHA-MAT', $3, 'Product',
                    '[{"EffectiveFrom":"2026-01-01","Bank":null,"Loose":"1.5","Compacted":null,"Moisture":"0.02"},{"EffectiveFrom":"{{AShiftDate}}","Bank":null,"Loose":"1.6","Compacted":null,"Moisture":"0.02"}]',
                    'Active', now(), now())
            """, A.Id, "Alphamaterial");

    private Task<Guid> SeedWarehouseAsync() => InsertAsync(
            """
            INSERT INTO inventory.warehouses (id, tenant_id, site_id, name, name_key, kind, status, created_at, changed_at)
            VALUES ($1, $2, $3, 'Alphastore', 'ALPHASTORE', 'Site', 'Active', now(), now())
            """, A.Id, ASite);

    private Task<Guid> SeedKeeperAsync() => InsertAsync(
            """
            INSERT INTO inventory.warehouse_keepers (id, tenant_id, warehouse_id, user_id, from_day)
            VALUES ($1, $2, $3, gen_random_uuid(), current_date)
            """, A.Id, AWarehouse);

    private Task<Guid> SeedStockItemAsync() => InsertAsync(
            """
            INSERT INTO inventory.items (id, tenant_id, code, sheet, is_archived, created_at, changed_at)
            VALUES ($1, $2, 'ALPHA-ITEM', $3::jsonb, false, now(), now())
            """, A.Id, """{"Code":"ALPHA-ITEM","Name":"Alphaitem","Category":"filter","Unit":"pcs","Tracking":"none","Criticality":"B","PartNumbers":[],"Packs":[]}""");

    private Task<Guid> SeedReceiptAsync() => InsertAsync(
            """
            INSERT INTO inventory.goods_receipts (id, tenant_id, warehouse_id, year, sequence, currency, header, lines, posted_at, posted_by)
            VALUES ($1, $2, $3, 2026, 1, 'TND', '{"Supplier":"Alphagoodssupplier","Reference":"ALPHA-BL","ReceivedOn":"2026-01-05","Note":null}', '[]', now(), 'alpha-keeper')
            """, A.Id, AWarehouse);

    private Task<Guid> SeedIssueAsync() => InsertAsync(
            """
            INSERT INTO inventory.stock_issues (id, tenant_id, warehouse_id, work_order_id, asset_id, reason, currency, lines, issued_at, issued_by)
            VALUES ($1, $2, $3, gen_random_uuid(), gen_random_uuid(), 'ALPHA-ISSUE-REASON', 'TND', '[]', now(), 'alpha-issuer')
            """, A.Id, AWarehouse);

    private Task<Guid> SeedReturnAsync() => InsertAsync(
            """
            INSERT INTO inventory.stock_returns (id, tenant_id, warehouse_id, issue_id, currency, lines, returned_at, returned_by)
            VALUES ($1, $2, $3, $4, 'TND', '[]', now(), 'alpha-returner')
            """, A.Id, AWarehouse, AIssue);

    private Task<Guid> SeedWornPartsAsync() => InsertAsync(
            """
            INSERT INTO inventory.worn_parts (id, tenant_id, warehouse_id, work_order_id, asset_id, note, currency, lines, taken_at, taken_by)
            VALUES ($1, $2, $3, gen_random_uuid(), gen_random_uuid(), 'ALPHA-WORN-NOTE', 'TND', '[]', now(), 'alpha-worn-taker')
            """, A.Id, AWarehouse);

    private Task<Guid> SeedBinMoveAsync() => InsertAsync(
            """
            INSERT INTO inventory.bin_moves (id, tenant_id, warehouse_id, lines, moved_at, moved_by)
            VALUES ($1, $2, $3, '[]', now(), 'alpha-bin-mover')
            """, A.Id, AWarehouse);

    private Task<Guid> SeedAdjustmentAsync() => InsertAsync(
            """
            INSERT INTO inventory.stock_adjustments (id, tenant_id, warehouse_id, reason, currency, lines, status, submitted_at, submitted_by)
            VALUES ($1, $2, $3, 'ALPHA-ADJUST-REASON', 'TND', '[]', 1, now(), 'alpha-adjuster')
            """, A.Id, AWarehouse);

    private async Task<Guid> SeedUnpostedIssueAsync()
    {
        var issue = await InsertAsync(
            """
            INSERT INTO inventory.signed_issues (id, tenant_id, warehouse_id, asset_id, reason, lines, signed_at, received_at, issuer_id, receiver_id, issuer_envelope_id, receiver_envelope_id, site_id, device_id, command_id, record_hash, flags)
            VALUES ($1, $2, $3, gen_random_uuid(), 'ALPHA-SIGNED-REASON', '[]', now(), now(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), $4, gen_random_uuid(), gen_random_uuid(), 'sha256:a1', '[]')
            """, A.Id, AWarehouse, ASite);
        await ExecuteAsync(
            """
            INSERT INTO inventory.unposted_issues (id, tenant_id, warehouse_id, code, status, opened_at, corrections, closed_for)
            VALUES ($1, $2, $3, 'inventory.stock_short', 1, now(), '[]', 'ALPHA-CLOSED-FOR')
            """, issue, A.Id, AWarehouse);
        return issue;
    }

    private async Task SeedInventoryAsync()
    {
        AWarehouse = await SeedWarehouseAsync();
        AKeeperDuty = await SeedKeeperAsync();
        AStockItem = await SeedStockItemAsync();
        AReceipt = await SeedReceiptAsync();
        AIssue = await SeedIssueAsync();
        AReturn = await SeedReturnAsync();
        AWornParts = await SeedWornPartsAsync();
        AnAdjustment = await SeedAdjustmentAsync();
        await SeedBinMoveAsync();
        ASignedIssue = await SeedUnpostedIssueAsync();
        ASignedDelivery = await SeedSignedDeliveryAsync();
        ATransfer = await SeedTransferAsync();
        await SeedStockAsync();
        await SeedBatchesAsync();
    }

    /// <summary>A piece on the road from the store.</summary>
    private async Task<Guid> SeedTransferAsync()
    {
        var transfer = await InsertAsync(
            """
            INSERT INTO inventory.stock_transfers (id, tenant_id, from_id, to_id, year, sequence, header, currency, lines, status, prepared_at, prepared_by, dispatched_at, dispatched_by)
            VALUES ($1, $2, $3, gen_random_uuid(), 2026, 1, '{"Carrier":"ALPHA-CARRIER","Vehicle":null,"Driver":"ALPHA-DRIVER","Note":null,"ExpectedOn":"2026-01-05"}', 'TND', '[]', 3, now(), 'alpha-sender', now(), 'alpha-sender')
            """, A.Id, AWarehouse);
        await InsertAsync(
            """
            INSERT INTO inventory.transit_entries (id, tenant_id, transfer_id, line, item_id, quantity, unit, value, currency, serial, posted_at)
            VALUES ($1, $2, $3, 0, $4, 1, 'pcs', 9, 'TND', 'ALPHA-ON-ROAD', now())
            """, A.Id, transfer, AStockItem);
        return transfer;
    }

    private async Task<Guid> SeedSignedDeliveryAsync()
    {
        var delivery = await InsertAsync(
            """
            INSERT INTO inventory.signed_deliveries (id, tenant_id, warehouse_id, supplier, reference, note, lines, signed_at, received_at, signer_id, envelope_id, site_id, device_id, command_id, record_hash, flags)
            VALUES ($1, $2, $3, 'ALPHA-DELIVERY-SUPPLIER', 'ALPHA-DELIVERY-PAPER', 'ALPHA-DELIVERY-NOTE', '[]', now(), now(), gen_random_uuid(), gen_random_uuid(), $4, gen_random_uuid(), gen_random_uuid(), 'sha256:a2', '[]')
            """, A.Id, AWarehouse, ASite);
        await ExecuteAsync(
            """
            INSERT INTO inventory.waiting_deliveries (id, tenant_id, warehouse_id, status, opened_at, closed_for)
            VALUES ($1, $2, $3, 1, now(), 'ALPHA-DELIVERY-CLOSED-FOR')
            """, delivery, A.Id, AWarehouse);
        return delivery;
    }

    private async Task SeedStockAsync()
    {
        await InsertAsync(
            """
            INSERT INTO inventory.stock_balances (id, tenant_id, warehouse_id, item_id, unit, currency, quantity, value)
            VALUES ($1, $2, $3, $4, 'pcs', 'TND', 7, 63)
            """, A.Id, AWarehouse, AStockItem);
        await InsertAsync(
            """
            INSERT INTO inventory.stock_entries (id, tenant_id, warehouse_id, item_id, quantity, unit, value, currency, document_kind, document_id, posted_at)
            VALUES ($1, $2, $3, $4, 7, 'pcs', 63, 'TND', 'receipt', gen_random_uuid(), now())
            """, A.Id, AWarehouse, AStockItem);
    }

    private async Task SeedBatchesAsync()
    {
        ABin = await InsertAsync(
            """
            INSERT INTO inventory.bins (id, tenant_id, warehouse_id, code, name, status)
            VALUES ($1, $2, $3, 'ALPHA-BIN', 'Alphabinname', 1)
            """, A.Id, AWarehouse);
        await InsertAsync(
            """
            INSERT INTO inventory.stock_placements (id, tenant_id, warehouse_id, item_id, bin_id, lot, quantity)
            VALUES ($1, $2, $3, $4, $5, '', 7)
            """, A.Id, AWarehouse, AStockItem, ABin);
        AOpening = await InsertAsync(
            """
            INSERT INTO inventory.opening_balances (id, tenant_id, warehouse_id, currency, lines, status, submitted_at, submitted_by, reason)
            VALUES ($1, $2, $3, 'TND', '[]', 3, now(), 'alpha-opener', 'ALPHA-OPENING-REASON')
            """, A.Id, AWarehouse);
        await InsertAsync(
            """
            INSERT INTO inventory.stock_lots (id, tenant_id, warehouse_id, item_id, lot, quantity)
            VALUES ($1, $2, $3, $4, 'ALPHA-LOT', 7)
            """, A.Id, AWarehouse, AStockItem);
        await InsertAsync(
            """
            INSERT INTO inventory.stock_serials (id, tenant_id, item_id, serial, warehouse_id)
            VALUES ($1, $2, $3, 'ALPHA-STOCKSERIAL', $4)
            """, A.Id, AStockItem, AWarehouse);
    }

    private Task<Guid> SeedComponentTypeAsync() => InsertAsync(
            """
            INSERT INTO maintenance.component_types (id, tenant_id, name_key, sheet, status, created_at, changed_at)
            VALUES ($1, $2, 'ALPHAPART', $3::jsonb, 'Active', now(), now())
            """, A.Id, """{"Name":"Alphapart","Category":"filter","AssetTypes":["excavator"],"Lives":[{"Unit":"hours","Amount":250}],"Criticality":"B","Supplier":"Alphamaker","PartNumbers":[],"AbrasionSensitive":false,"Unconfirmed":false}""");

    private Task<Guid> SeedInstallationAsync() => InsertAsync(
            """
            INSERT INTO maintenance.installations (id, tenant_id, asset_id, position_key, part, cost)
            VALUES ($1, $2, $3, 'ALPHAPOSITION', $4::jsonb, '{"Amount":9191.91,"Currency":"TND"}')
            """, A.Id, AAsset,
            $$"""{"AssetId":"{{AAsset}}","ComponentTypeId":"{{AComponentType}}","PartName":"Alphapart","Position":"Alphaposition","SerialNumber":"ALPHA-SERIAL","InstalledAt":"2026-01-01T00:00:00+00:00","Readings":[],"RatedLives":[{"Unit":"hours","Amount":250}],"Estimated":false}""");

    private async Task<Guid> SeedAlertAsync()
    {
        await InsertAsync("INSERT INTO maintenance.settings (id, tenant_id, buffer_days) VALUES ($2, $2, $3) RETURNING $1", A.Id, 341);
        return await InsertAsync(
            """
            INSERT INTO maintenance.procurement_alerts (id, tenant_id, installation_id, site_id, status, figures, in_stock, raised_at)
            VALUES ($1, $2, $3, $4, 'Open', $5::jsonb, false, now())
            """, A.Id, AInstallation, ASite,
            $$"""{"AssetId":"{{AAsset}}","AssetCode":"ALPHA","SiteId":"{{ASite}}","PartName":"Alphapart","Position":"Alphaposition","DaysLeft":4242,"Unit":"hours","Estimated":false,"LeadTimeDays":30,"BufferDays":7,"OrderBy":"2026-01-01","Supplier":"Alphasupplier","PartNumbers":["ALPHA-PN"],"Formula":"rul-1"}""");
    }

    private async Task<Guid> SeedPlanAsync() => await InsertAsync(
        """
        INSERT INTO maintenance.preventive_plans (id, tenant_id, name, asset_type, asset_id, site_id, tasks, is_archived, created_at)
        VALUES ($1, $2, 'Alphaplanname', NULL, $3, $4, '[]'::jsonb, false, now())
        """, A.Id, AAsset, ASite);

    private async Task<Guid> SeedDowntimeAsync() => await InsertAsync(
        """
        INSERT INTO maintenance.downtime_events (id, tenant_id, asset_id, site_id, started_at, cause, source, placed, note)
        VALUES ($1, $2, $3, $4, now() - interval '5 hours', 'mechanical', 'manual', false, 'Alphadowntimenote')
        """, A.Id, AAsset, ASite);

    private Task<Guid> SeedPartIssueAsync() => InsertAsync(
            """
            INSERT INTO maintenance.part_issues (id, tenant_id, work_order_id, asset_id, currency, amount, issued_at)
            VALUES ($1, $2, $3, gen_random_uuid(), 'TND', 4747.47, now())
            """, A.Id, AWorkOrder);

    private async Task<Guid> SeedWorkOrderAsync() => await InsertAsync(
        """
        INSERT INTO maintenance.work_orders
            (id, tenant_id, year, sequence, site_id, asset_id, asset_code, type, priority, status, description, downtime_required, tasks, labour, parts, requested_by, requested_at)
        VALUES ($1, $2, 2026, 9191, $3, $4, 'ALPHA', 'Corrective', 'Normal', 'Requested', 'Alphaleakdescription', false, '[]'::jsonb, '[]'::jsonb, '[]'::jsonb, 'alpha', now())
        """, A.Id, ASite, AAsset);

    private async Task SeedShiftsAsync()
    {
        await using var connection = new NpgsqlConnection(Database.Admin);
        await connection.OpenAsync();
        await using var batch = new NpgsqlBatch(connection)
        {
            BatchCommands =
            {
                new NpgsqlBatchCommand(
                    $$"""
                    INSERT INTO organization.shift_patterns (id, tenant_id, site_id, effective_from, shifts, created_at, changed_at)
                    VALUES ($1, $2, $3, '{{AShiftDate}}', '[{"Code":"ALPHA","Name":"Alphashift","Start":"06:00","End":"18:00","Days":["mon"]}]', now(), now())
                    """)
                {
                    Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = A.Id }, new() { Value = ASite } },
                },
                new NpgsqlBatchCommand(
                    $"""
                    INSERT INTO organization.non_working_days (id, tenant_id, site_id, date, kind, name, changed_at)
                    VALUES ($1, $2, $3, '{AShiftDate}', 'Closure', 'Alphaday', now())
                    """)
                {
                    Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = A.Id }, new() { Value = ASite } },
                },
            },
        };
        await batch.ExecuteNonQueryAsync();
    }

    private async Task<string> SeedRoleAsync()
    {
        var id = Guid.CreateVersion7();
        var code = $"custom-{id:N}";
        await using var connection = new NpgsqlConnection(Database.Admin);
        await connection.OpenAsync();
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO identity.roles (id, tenant_id, code, name, office, permissions, field_levels, created_at, updated_at)
            VALUES ($1, $2, $3, $4, true, '["identity.users.read"]', '{}', now(), now())
            """, connection);
        insert.Parameters.AddWithValue(id);
        insert.Parameters.AddWithValue(A.Id);
        insert.Parameters.AddWithValue(code);
        insert.Parameters.AddWithValue("Alpharole");
        await insert.ExecuteNonQueryAsync();
        return code;
    }

    private string[] SecretsOfA() =>
    [
        .. A.Markers, AUser.Id.ToString(), AUser.LastName, AUser.Email, ARole, "Alpharole", ASite.ToString(), "Alphasite", "ALPHA-SITE", "Alphashift",
        "Alphaday", AMaterial.ToString(), "Alphamaterial", "ALPHA-MAT", ACustomer.ToString(), "Alphacustomer", "ALPHA-CLI", "ALPHATAX42",
        "Alphacontact", "777777", AProduct.ToString(), "Alphaproduct", "ALPHA-PRD", APriceList.ToString(), "6543.21", AOrder.ToString(), "Alphaorder",
        "4242.424", AHauler.ToString(), "Alphahauler", "+216 99 424 242", ATruck.ToString(), AStorage.ToString(), "Alphatank", "ALPHA-TANK", "31313.13",
        "31217.31", "13079.57", "27272.72", "Alphasupplier", "ALPHA-BL-77", "35353.53", "34343.43", "45454.54", "6161616.16", "Alphagenerator",
        "52525.25", "Alphareason for the generator", "Alphadecline note", ANumberBlock.ToString(), ATicket.ToString(), AReversal.ToString(),
        "Alphareversal", "24242", "ALPHA 4242", "ALPHA4242", "14243", AAsset.ToString(), "Alphamachine", "ALPHA-PEL", "ALPHA 0001", AMeter.ToString(),
        "4242.5", ALabelToken, AImport.ToString(), "Alphaimport.xlsx", "ALPHA-IMPORT", ADevice.ToString(), "Alphatablet", ASupportSession.ToString(),
        "Alphasupport", AEntry.ToString(), "Alphaentry", "4250.5", "Alphachecklist", AHold.ToString(), "Alphaflag", "Alphameterevent",
        AReviewItem.ToString(), "sha256:a1a1a1a1", AFlag.ToString(), ACase.ToString(), "Alphacase", ANotification.ToString(), "/alpha-notice", AComponentType.ToString(), "Alphapart", AWarehouse.ToString(), "Alphastore", AStockItem.ToString(), "Alphaitem", "ALPHA-ITEM", AReceipt.ToString(), AIssue.ToString(), AReturn.ToString(), "alpha-returner", AWornParts.ToString(), "ALPHA-WORN-NOTE", "alpha-worn-taker", "alpha-bin-mover", ASignedIssue.ToString(), "ALPHA-SIGNED-REASON", "ALPHA-CLOSED-FOR", ASignedDelivery.ToString(), "ALPHA-DELIVERY-SUPPLIER", "ALPHA-DELIVERY-PAPER", "ALPHA-DELIVERY-NOTE", "ALPHA-DELIVERY-CLOSED-FOR", ATransfer.ToString(), "ALPHA-CARRIER", "ALPHA-DRIVER", "ALPHA-ON-ROAD", "alpha-sender", AnAdjustment.ToString(), "ALPHA-ADJUST-REASON", "alpha-adjuster", "ALPHA-ISSUE-REASON", "Alphagoodssupplier", "ALPHA-BL", "ALPHA-LOT", "ALPHA-STOCKSERIAL", AOpening.ToString(), "ALPHA-OPENING-REASON", ABin.ToString(), "ALPHA-BIN", "Alphabinname", "Alphamaker", AInstallation.ToString(), AAlert.ToString(), AWorkOrder.ToString(), ADowntime.ToString(), "Alphadowntimenote", "Alphaleakdescription", "4747.47", "Alphasupplier", "ALPHA-PN", "Alphaposition", "ALPHA-SERIAL", "9191.91",
    ];

    private sealed record UserSeed(Guid Tenant, string LastName, string Email, string? Subject);

    /// <summary>Everything of tenant A that must never reach tenant B: its IDs, names, codes and figures.</summary>
    public IReadOnlyList<string> Secrets => SecretsOfA();

    private sealed class Factory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Karry", connectionString);
            builder.UseSetting("RateLimits:Enabled", "false"); // one attacker calls every operation many times (limits: RateLimitTests)
            builder.ConfigureTestServices(services =>
            {
                services.TrustTestIssuer();
                services.AddSingleton<IObjectStore, InMemoryObjectStore>(); // exports and photos run without a storage server
            });
        }
    }
}

public sealed record SeededUser(Guid Id, string LastName, string Email);

public sealed record SeededTenant(Guid Id, string Slug, string Name)
{
    /// <summary>Strings that must never appear in a response to another tenant.</summary>
    public IReadOnlyList<string> Markers => [Id.ToString(), Slug, Name];
}
