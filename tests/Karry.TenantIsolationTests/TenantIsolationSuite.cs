using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Persistence;
using Karry.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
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
        AUser = await SeedUserAsync(A.Id, "Alphauser", "alpha.victim@iso-a.test", subject: null);
        await SeedUserAsync(B.Id, "Bravoadmin", "bravo.admin@iso-b.test", AttackerSubject);
        // Identity (P1.9): a custom role of A to read, change or delete.
        ARole = await SeedRoleAsync(A.Id, "Alpharole");
        // Organization (P1.11): a site of A to read, change, archive or restore.
        ASite = await SeedSiteAsync(A.Id, "Alphasite");
        await SeedShiftsAsync(A.Id, ASite);
        // Materials (P1.12): a material of A with a future density version (on AShiftDate) to change or remove.
        AMaterial = await SeedMaterialAsync(A.Id, "Alphamaterial");
        // Sales (P3.1): a customer of A with a credit limit, to read, change, block or unblock.
        ACustomer = await SeedCustomerAsync(A.Id, "Alphacustomer");
        // Sales (P3.1): a product of A and a future price list version of A's site, to change or withdraw.
        AProduct = await SeedProductAsync(A.Id, AMaterial, "Alphaproduct");
        APriceList = await SeedPriceListAsync(A.Id, ASite, AProduct);
        // Sales (P3.6): an open order of A's customer at A's site, to read, change, fulfil or cancel.
        AOrder = await SeedOrderAsync(A.Id, ASite, ACustomer, AProduct);
        // Weighbridge (P3.2): a hauler of A and its truck, to read, change, verify, archive or restore.
        AHauler = await SeedHaulerAsync(A.Id, "Alphahauler");
        ATruck = await SeedTruckAsync(A.Id, AHauler);
        // Fuel (P3.8): a tank of A on its site, to read, change, archive or restore.
        AStorage = await SeedStorageAsync(A.Id, ASite);
        await SeedCalibrationAsync(A.Id, AStorage);
        await SeedOpeningStockAsync(A.Id, AStorage);
        await SeedDipAsync(A.Id, ASite, AStorage);
        await SeedDeliveryAsync(A.Id, ASite, AStorage);
        await SeedDispenseAsync(A.Id, ASite, AStorage);
        AOtherUse = await SeedOtherUseAsync(A.Id, ASite, AStorage);
        ANumberBlock = await SeedNumberBlockAsync(A.Id, ASite);
        ATicket = await SeedTicketAsync(A.Id, ASite, ATruck);
        AReversal = await SeedReversalAsync(A.Id, ASite, ATicket);
        // Weighbridge (P3.6): A's site's day closed; only its desk reads it.
        AClose = await SeedCloseAsync(A.Id, ASite);
        // Assets (P1.13): a machine of A on its site, to read, change, move or dispose.
        AAsset = await SeedAssetAsync(A.Id, ASite, "Alphamachine");
        AMeter = await SeedMeterAsync(A.Id, AAsset);
        // Imports (P1.14): a validated import of A without errors (to read, commit or discard), with an issue and a preview row.
        AImport = await SeedImportAsync(A.Id);
        // Field tablets (P1.15): an enrolled tablet of A on its site, to list or revoke.
        ADevice = await SeedDeviceAsync(A.Id, ASite);
        // Support access (P1.16): a running break-glass session of a Karry operator on A, to list or end.
        ASupportSession = await SeedSupportSessionAsync(A.Id);
        // Signatures (P2.3): a stored signature envelope of A, whose verification B must not read.
        AEnvelope = await SeedEnvelopeAsync(A.Id, ADevice);
        // Shift entries (P2.4): a closed entry of A on its machine, whose list and versions B must not read.
        AEntry = await SeedShiftEntryAsync();
        // Pre-start checklists (P2.6): A's excavator checklist, whose item text B must never read.
        await SeedChecklistAsync(A.Id);
        // Safety holds (P2.6): an open hold on A's machine, which B must never release.
        AHold = await SeedHoldAsync(A.Id, ASite, AAsset);
        // Integrity flags (P2.7): an open flag of A on its site, whose key (Alphaflag) B must never read.
        AFlag = await SeedFlagAsync(A.Id, ASite);
        ACase = await SeedCaseAsync(A.Id, ASite);
        // Review items (P2.8): a pending item of A on its site, which B must never read, approve or reject.
        AReviewItem = await SeedReviewItemAsync(A.Id, ASite);
        // A notification of A (its link, /alpha-notice, is a marker too): B never reads or marks it.
        ANotification = await SeedNotificationAsync(A.Id);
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

    private async Task<SeededUser> SeedUserAsync(Guid tenant, string lastName, string email, string? subject)
    {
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

    private Task<Guid> SeedSiteAsync(Guid tenant, string name) => InsertAsync(
            """
            INSERT INTO organization.sites (id, tenant_id, code, name, type, address_line, city, country, location, time_zone, status, created_at, changed_at)
            VALUES ($1, $2, 'ALPHA-SITE', $3, 'Quarry', 'Route 1', 'Tunis', 'TN', ST_SetSRID(ST_MakePoint(10.0, 36.8), 4326), 'Africa/Tunis', 'Active', now(), now())
            """, tenant, name);

    private Task<Guid> SeedAssetAsync(Guid tenant, Guid site, string name) => InsertAsync(
            $$"""
            WITH asset AS (
              INSERT INTO assets.assets (id, tenant_id, code, name, type, make, model, plate, site_id, status, label_token, created_at, changed_at)
              VALUES ($1, $2, 'ALPHA-PEL', $3, 'excavator', 'Caterpillar', '336', 'ALPHA 0001', $4, 'Active', '{{ALabelToken}}', now(), now())
              RETURNING id, tenant_id, site_id)
            INSERT INTO assets.site_assignments (tenant_id, asset_id, site_id, "from") SELECT tenant_id, id, site_id, now() FROM asset
            """, tenant, name, site);

    private Task<Guid> SeedDeviceAsync(Guid tenant, Guid site) => InsertAsync(
            """
            INSERT INTO identity.devices (id, tenant_id, site_id, name, public_key_x, public_key_y, pin_key, status, enrolled_at)
            VALUES ($1, $2, $3, 'Alphatablet', $4, $4, $4, 'Active', now())
            """, tenant, site, new byte[32]);

    private Task<Guid> SeedSupportSessionAsync(Guid tenant) => InsertAsync(
            """
            INSERT INTO identity.support_sessions (id, tenant_id, mode, operator_subject, operator_name, reason, started_at, ends_at)
            VALUES ($1, $2, 'BreakGlass', 'op-alpha', 'Alphasupport', 'Alpha incident: the customer cannot be reached tonight', now(), now() + interval '1 hour')
            """, tenant);

    private Task<Guid> SeedEnvelopeAsync(Guid tenant, Guid device) => InsertAsync(
            """
            INSERT INTO audit.signature_envelopes (envelope_id, tenant_id, record_type, record_id, record_version, envelope_hash, canonical, device_id, device_signature, command_id, received_at)
            VALUES ($1, $2, 'alpha.envelope', gen_random_uuid(), 1, 'sha256:' || repeat('a', 64), '{"alpha":"envelope"}', $3, repeat('A', 86), gen_random_uuid(), now())
            """, tenant, device);

    private Task SeedChecklistAsync(Guid tenant) => ExecuteAsync(
            """
            INSERT INTO fieldops.checklist_templates (id, tenant_id, asset_type, version, required, items, published_at)
            VALUES (gen_random_uuid(), $1, $2, 1, true,
                '[{"code":"brakes","texts":{"fr":"Alphachecklist"},"critical":true,"photoOnNotOk":true}]', now())
            """, tenant, AChecklistType);

    private Task<Guid> SeedFlagAsync(Guid tenant, Guid site) => InsertAsync(
            """
            INSERT INTO integrity.flags (id, tenant_id, rule, severity, subject_type, subject_id, key, site_id, related, evidence, details, opened_at)
            VALUES ($1, $2, 'RULE-FO-01', 'high', 'meter', gen_random_uuid(), 'Alphaflag', $3, '[]', '[]', '{}', now())
            """, tenant, site);

    private Task<Guid> SeedCaseAsync(Guid tenant, Guid site) => InsertAsync(
            """
            INSERT INTO integrity.cases (id, tenant_id, site_id, title, opened_at)
            VALUES ($1, $2, $3, 'Alphacase', now())
            """, tenant, site);

    private Task<Guid> SeedNotificationAsync(Guid tenant) => InsertAsync(
            """
            INSERT INTO notifications.notifications (id, tenant_id, recipient_id, type, parameters, link, site_id, source_event_id, created_at)
            VALUES ($1, $2, gen_random_uuid(), 'review.rejected', '{}', '/alpha-notice', NULL, gen_random_uuid(), now())
            """, tenant);

    private Task<Guid> SeedReviewItemAsync(Guid tenant, Guid site) => InsertAsync(
            """
            INSERT INTO verification.review_items (id, tenant_id, record_type, record_id, record_version, record_hash, site_id, produced_by, asset_id,
              covered_from, covered_to, flags, status, created_at)
            VALUES ($1, $2, 'fieldops.shift_entry', gen_random_uuid(), 2, 'sha256:a1a1a1a1', $3, gen_random_uuid(), NULL, now(), NULL, '[]', 'pending', now())
            """, tenant, site);

    private Task<Guid> SeedHoldAsync(Guid tenant, Guid site, Guid asset) => InsertAsync(
            """
            INSERT INTO fieldops.safety_holds (id, tenant_id, asset_id, site_id, submission_id, items, opened_at, opened_by)
            VALUES ($1, $2, $3, $4, gen_random_uuid(), ARRAY['brakes'], now(), gen_random_uuid())
            """, tenant, asset, site);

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

    private Task<Guid> SeedImportAsync(Guid tenant) => InsertAsync(
            """
            WITH job AS (
              INSERT INTO imports.jobs (id, tenant_id, kind, file_name, size, sha256, requested_by, status, rows, errors, warnings, created, updated, unchanged, uploaded_at, changed_at)
              VALUES ($1, $2, 'assets', 'Alphaimport.xlsx', 4096, repeat('a', 64), 'admin-a', 'Validated', 1, 0, 1, 0, 0, 0, now(), now())
              RETURNING id, tenant_id),
            issue AS (
              INSERT INTO imports.issues (tenant_id, job_id, sequence, row, "column", cell, code, severity) SELECT tenant_id, id, 1, 1, 'colour', 'C1', 'imports.column_unknown', 'warning' FROM job)
            INSERT INTO imports.rows (tenant_id, job_id, row, key, action) SELECT tenant_id, id, 2, 'ALPHA-IMPORT', 'create' FROM job
            """, tenant);

    private async Task<Guid> SeedMeterAsync(Guid tenant, Guid asset)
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
        insert.Parameters.AddWithValue(tenant);
        insert.Parameters.AddWithValue(asset);
        await insert.ExecuteNonQueryAsync();

        // A meter event (P2.7), whose reason (Alphameterevent) B must never read.
        await using var meterEvent = new NpgsqlCommand(
            """
            INSERT INTO assets.meter_events (id, tenant_id, meter_id, asset_id, kind, occurred_at, value_before, value_after, reason, photos, recorded_at)
            VALUES (gen_random_uuid(), $2, $1, $3, 'Failed', '2026-01-02T00:00:00Z', NULL, NULL, 'Alphameterevent', ARRAY['sha256:' || repeat('a', 64)], now())
            """, connection);
        meterEvent.Parameters.AddWithValue(id);
        meterEvent.Parameters.AddWithValue(tenant);
        meterEvent.Parameters.AddWithValue(asset);
        await meterEvent.ExecuteNonQueryAsync();
        return id;
    }

    private Task<Guid> SeedCustomerAsync(Guid tenant, string name) => InsertAsync(
            """
            INSERT INTO sales.customers (id, tenant_id, code, legal_name, tax_id, addresses, contacts, payment_terms_days, basis,
                                         allowed_site_ids, credit_limit, status, created_at, changed_at)
            VALUES ($1, $2, 'ALPHA-CLI', $3, 'ALPHATAX42', '[]', '[{"Name":"Alphacontact","Role":null,"Phone":null,"Email":null}]', 30, 'Tonnes',
                    '[]', '777777.00 TND', 'Active', now(), now())
            """, tenant, name);

    private Task<Guid> SeedOrderAsync(Guid tenant, Guid site, Guid customer, Guid product) => InsertAsync(
            """
            INSERT INTO sales.orders (id, tenant_id, customer_id, site_id, product_id, quantity, unit, deliver_from, deliver_to, reference, status,
                                      created_at, changed_at)
            VALUES ($1, $2, $4, $3, $5, 4242.424, 't', DATE '2099-01-01', DATE '2099-01-31', 'Alphaorder', 'Open', now(), now())
            """, tenant, site, customer, product);

    private Task<Guid> SeedHaulerAsync(Guid tenant, string name) => InsertAsync(
            """
            INSERT INTO weighbridge.haulers (id, tenant_id, name, name_key, phone, status, created_at, changed_at)
            VALUES ($1, $2, $3, upper($3), '+216 99 424 242', 'Active', now(), now())
            """, tenant, name);

    /// <summary>Unverified, so verifying it is an attack too (it would close A's review flag).</summary>
    private Task<Guid> SeedTruckAsync(Guid tenant, Guid hauler) => InsertAsync(
            """
            INSERT INTO weighbridge.trucks (id, tenant_id, plate, plate_key, hauler_id, tare_kg, tare_on, tare_method, max_payload_kg, axles, status,
                                            created_at, changed_at)
            VALUES ($1, $2, 'ALPHA 4242', 'ALPHA4242', $3, 14243, DATE '2026-01-02', 'Weighed', 26000, '2+3', 'Unverified', now(), now())
            """, tenant, hauler);

    private Task<Guid> SeedStorageAsync(Guid tenant, Guid site) => InsertAsync(
            """
            INSERT INTO fuel.storages (id, tenant_id, site_id, code, kind, product, name, capacity_litres, status, created_at, changed_at)
            VALUES ($1, $2, $3, 'ALPHA-TANK', 'Tank', 'Diesel', 'Alphatank', 31313.13, 'Active', now(), now())
            """, tenant, site);

    private Task<Guid> SeedCalibrationAsync(Guid tenant, Guid storage) => InsertAsync(
            """
            INSERT INTO fuel.calibrations (id, tenant_id, storage_id, number, effective_from, points, created_at)
            VALUES ($1, $2, $3, 1, DATE '2026-01-02', '[["0","0"],["100","31217.31"]]', now())
            """, tenant, storage);

    private Task<Guid> SeedOpeningStockAsync(Guid tenant, Guid storage) => InsertAsync(
            """
            INSERT INTO fuel.opening_stocks (id, tenant_id, storage_id, number, measured_on, dip_cm, litres, calibration_number, recorded_by, recorded_at)
            VALUES ($1, $2, $3, 1, DATE '2026-01-03', 41.9, 13079.57, 1, 'alpha-keeper', now())
            """, tenant, storage);

    private Task<Guid> SeedDipAsync(Guid tenant, Guid site, Guid storage) => InsertAsync(
            """
            INSERT INTO fuel.dips (id, tenant_id, storage_id, site_id, dip_mm, at, photo, litres, calibration_number, flags, signer_id, device_id, envelope_id, command_id, record_hash, received_at)
            VALUES ($1, $2, $3, $4, 419, now(), 'sha256:' || repeat('a', 64), 27272.72, 1, '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:' || repeat('b', 64), now())
            """, tenant, storage, site);

    private Task<Guid> SeedDeliveryAsync(Guid tenant, Guid site, Guid storage) => InsertAsync(
            """
            INSERT INTO fuel.deliveries (id, tenant_id, storage_id, site_id, supplier, note_number, ordered_litres, delivered_litres, dip_before_mm, dip_after_mm, at, note_photo,
                                         flags, signer_id, device_id, envelope_id, command_id, record_hash, received_at)
            VALUES ($1, $2, $3, $4, 'Alphasupplier', 'ALPHA-BL-77', 35353.53, 34343.43, 100, 500, now(), 'sha256:' || repeat('a', 64),
                    '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:' || repeat('b', 64), now())
            """, tenant, storage, site);

    private Task<Guid> SeedDispenseAsync(Guid tenant, Guid site, Guid storage) => InsertAsync(
            """
            INSERT INTO fuel.dispenses (id, tenant_id, storage_id, site_id, asset_id, litres, totalizer_before, totalizer_after, at, totalizer_before_photo, totalizer_after_photo,
                                        flags, signer_id, receiver_id, device_id, envelope_id, receiver_envelope_id, command_id, record_hash, received_at)
            VALUES ($1, $2, $3, $4, gen_random_uuid(), 45454.54, 6161616.16, 6207070.70, now(), 'sha256:' || repeat('a', 64), 'sha256:' || repeat('b', 64),
                    '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:' || repeat('c', 64), now())
            """, tenant, storage, site);

    private async Task<Guid> SeedOtherUseAsync(Guid tenant, Guid site, Guid storage)
    {
        var id = await InsertAsync(
            """
            INSERT INTO fuel.other_uses (id, tenant_id, storage_id, site_id, kind, counterparty, litres, reason, totalizer_before, totalizer_after, photo_before, photo_after, at,
                                         flags, signer_id, device_id, envelope_id, command_id, record_hash, received_at)
            VALUES ($1, $2, $3, $4, 'Generator', 'Alphagenerator', 52525.25, 'Alphareason for the generator', 1, 2, 'sha256:' || repeat('a', 64), 'sha256:' || repeat('b', 64), now(),
                    '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:' || repeat('c', 64), now())
            """, tenant, storage, site);
        await ExecuteAsync(
            """
            INSERT INTO fuel.other_use_decisions (other_use_id, tenant_id, storage_id, site_id, verdict, note, decided_by, decided_at)
            VALUES ($1, $2, $3, $4, 'Declined', 'Alphadecline note', 'alpha-manager', now())
            """, [id, tenant, storage, site]);
        return id;
    }

    private Task<Guid> SeedNumberBlockAsync(Guid tenant, Guid site) => InsertAsync(
            """
            INSERT INTO weighbridge.number_blocks (id, tenant_id, site_id, device_id, first, last, next, status, reserved_at)
            VALUES ($1, $2, $3, gen_random_uuid(), 4201, 4250, 4201, 'Open', now())
            """, tenant, site);

    private Task<Guid> SeedTicketAsync(Guid tenant, Guid site, Guid truck) => InsertAsync(
            """
            INSERT INTO weighbridge.scale_tickets (id, tenant_id, site_id, device_id, number, weighmaster, direction, truck_id, product_id,
                first_kg, first_at, first_source, second_kg, second_at, second_source, net_kg, tonnes, priced_quantity, amount, sale, flags, envelope_id, command_id, issued_at)
            VALUES ($1, $2, $3, gen_random_uuid(), 4201, gen_random_uuid(), 'Outbound', $4, gen_random_uuid(),
                14242, now(), 'Manual', 38484, now(), 'Manual', 24242, 24.242, 24.242, 727.26,
                '{"basis":1,"price":{"priceListId":"00000000-0000-7000-8000-000000000001","unitPrice":30,"currency":"TND"}}', '[]', gen_random_uuid(), gen_random_uuid(), now())
            """, tenant, site, truck);

    private Task<Guid> SeedReversalAsync(Guid tenant, Guid site, Guid ticket) => InsertAsync(
            """
            INSERT INTO weighbridge.ticket_reversals (id, tenant_id, site_id, device_id, ticket_id, reason, weighmaster, envelope_id, command_id, record_hash,
                requested_at, status)
            VALUES ($1, $2, $3, gen_random_uuid(), $4, 'Alphareversal', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'sha256:a1a1a1a1', now(), 'Pending')
            """, tenant, site, ticket);

    private Task<Guid> SeedCloseAsync(Guid tenant, Guid site) => InsertAsync(
            """
            INSERT INTO weighbridge.daily_closes (id, tenant_id, site_id, day, from_at, to_at, totals, totals_hash, weighmaster, device_id, envelope_id,
                command_id, record_hash, closed_at)
            VALUES ($1, $2, $3, '2026-12-01', '2026-12-01T00:00:00Z', '2026-12-02T00:00:00Z',
                '{"tickets":1,"reversed":0,"netKg":24242,"products":[],"customers":[]}', 'sha256:a1close', gen_random_uuid(), gen_random_uuid(),
                gen_random_uuid(), gen_random_uuid(), 'sha256:a1close', now())
            """, tenant, site);

    private Task<Guid> SeedProductAsync(Guid tenant, Guid material, string name) => InsertAsync(
            """
            INSERT INTO sales.products (id, tenant_id, code, name, material_id, sale_unit, status, created_at, changed_at)
            VALUES ($1, $2, 'ALPHA-PRD', $3, $4, 'Tonnes', 'Active', now(), now())
            """, tenant, name, material);

    private Task<Guid> SeedPriceListAsync(Guid tenant, Guid site, Guid product) => InsertAsync(
            """
            INSERT INTO sales.price_lists (id, tenant_id, site_id, customer_id, currency, effective_from, lines, status, created_at, changed_at)
            VALUES ($1, $2, $3, NULL, 'TND', DATE '2099-01-01', $4::jsonb, 'Active', now(), now())
            """, tenant, site, $$"""[{"ProductId":"{{product}}","UnitPrice":6543.21}]""");

    private Task<Guid> SeedMaterialAsync(Guid tenant, string name) => InsertAsync(
            $$"""
            INSERT INTO materials.materials (id, tenant_id, code, name, kind, density_versions, status, created_at, changed_at)
            VALUES ($1, $2, 'ALPHA-MAT', $3, 'Product',
                    '[{"EffectiveFrom":"2026-01-01","Bank":null,"Loose":"1.5","Compacted":null,"Moisture":"0.02"},{"EffectiveFrom":"{{AShiftDate}}","Bank":null,"Loose":"1.6","Compacted":null,"Moisture":"0.02"}]',
                    'Active', now(), now())
            """, tenant, name);

    private async Task SeedShiftsAsync(Guid tenant, Guid site)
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
                    Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = tenant }, new() { Value = site } },
                },
                new NpgsqlBatchCommand(
                    $"""
                    INSERT INTO organization.non_working_days (id, tenant_id, site_id, date, kind, name, changed_at)
                    VALUES ($1, $2, $3, '{AShiftDate}', 'Closure', 'Alphaday', now())
                    """)
                {
                    Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = tenant }, new() { Value = site } },
                },
            },
        };
        await batch.ExecuteNonQueryAsync();
    }

    private async Task<string> SeedRoleAsync(Guid tenant, string name)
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
        insert.Parameters.AddWithValue(tenant);
        insert.Parameters.AddWithValue(code);
        insert.Parameters.AddWithValue(name);
        await insert.ExecuteNonQueryAsync();
        return code;
    }

    private sealed class Factory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Karry", connectionString);
            builder.UseSetting("RateLimits:Enabled", "false"); // one attacker calls every operation many times (limits: RateLimitTests)
            builder.ConfigureTestServices(services => services.TrustTestIssuer());
        }
    }
}

public sealed record SeededUser(Guid Id, string LastName, string Email);

public sealed record SeededTenant(Guid Id, string Slug, string Name)
{
    /// <summary>Strings that must never appear in a response to another tenant.</summary>
    public IReadOnlyList<string> Markers => [Id.ToString(), Slug, Name];
}

/// <summary>
/// Automated tenant-isolation suite (US-P1-TEN-03, TC-P1-TEN-002): every operation of the API contract
/// (<c>src/backend/Karry.Host/openapi/v1.json</c>) is called with tenant B's token against tenant A's data. A new
/// endpoint is attacked automatically; an endpoint that legitimately works without a tenant must be listed in
/// <see cref="Exemptions"/> with a reason, and a route parameter needs an attack value in <see cref="AttackValue"/>.
/// </summary>
[Trait("Story", "US-P1-TEN-03")]
[Trait("TestCase", "TC-P1-TEN-002")]
public sealed partial class TenantIsolationSuite(IsolationHost host) : IClassFixture<IsolationHost>
{
    /// <summary>Operations without tenant data, reviewed one by one. Adding one is a security decision.</summary>
    private static readonly Dictionary<string, string> Exemptions = new(StringComparer.Ordinal)
    {
        ["ProvisionTenant"] = "Platform operator only (policy platform-operator); a tenant token is refused with 403.",
        ["ListPlans"] = "Plan catalogue: platform data, platform operators only; a tenant token is refused with 403.",
        ["GetPlanVersions"] = "Plan catalogue: platform data, platform operators only; a tenant token is refused with 403.",
        ["PublishPlan"] = "Plan catalogue: platform data, platform operators only; a tenant token is refused with 403.",
        ["GetTenantSubscription"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["ChangeTenantSubscription"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["ActOnTenantSubscription"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["ListTenantInvoices"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["RecordTenantInvoice"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["PayTenantInvoice"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["GetTenantBranding"] = "Public login branding: slug, name, colour and logo address of the company named in the URL, by design (threat model R-07).",
        ["GetTenantLogo"] = "Public login branding: the logo of the company named in the URL, by design (threat model R-07).",
    };

    private static readonly JsonElement Contract = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(PostgresServer.RepositoryRoot(), "src", "backend", "Karry.Host", "openapi", "v1.json"))).RootElement;

    public static TheoryData<string, string, string> Operations()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var path in Contract.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var id = operation.Value.TryGetProperty("operationId", out var value) ? value.GetString()! : string.Empty;
                data.Add(id, operation.Name.ToUpperInvariant(), path.Name);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task Another_tenant_never_reads_or_changes_tenant_A_data(string operationId, string method, string pathTemplate)
    {
        operationId.Should().NotBeEmpty($"{method} {pathTemplate} needs .WithName(...) so it can be reviewed and reported");
        if (Exemptions.ContainsKey(operationId))
        {
            return;
        }

        var before = await TenantRowCountsAsync(host.A.Id);
        var (path, targetsA) = Fill(pathTemplate);

        // The attacker just signed in: a step-up endpoint does not stop the attack at the door, its handler must refuse it.
        var response = await SendAsync(method, path, RecentAttacker());
        var body = await ReadBodyAsync(response);

        ((int)response.StatusCode).Should().BeLessThan(500, $"{operationId} must handle a foreign tenant cleanly");
        if (targetsA)
        {
            response.StatusCode.Should().BeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound],
                $"{operationId} addressed tenant A's resource with tenant B's token");
        }

        body.Should().NotContainAny([.. host.A.Markers, host.AUser.Id.ToString(), host.AUser.LastName, host.AUser.Email, host.ARole, "Alpharole", host.ASite.ToString(), "Alphasite", "ALPHA-SITE", "Alphashift", "Alphaday",
            host.AMaterial.ToString(), "Alphamaterial", "ALPHA-MAT", host.ACustomer.ToString(), "Alphacustomer", "ALPHA-CLI", "ALPHATAX42", "Alphacontact", "777777", host.AProduct.ToString(), "Alphaproduct", "ALPHA-PRD", host.APriceList.ToString(), "6543.21", host.AOrder.ToString(), "Alphaorder", "4242.424", host.AHauler.ToString(), "Alphahauler", "+216 99 424 242", host.ATruck.ToString(), host.AStorage.ToString(), "Alphatank", "ALPHA-TANK", "31313.13", "31217.31", "13079.57", "27272.72", "Alphasupplier", "ALPHA-BL-77", "35353.53", "34343.43", "45454.54", "6161616.16", "Alphagenerator", "52525.25", "Alphareason for the generator", "Alphadecline note", host.ANumberBlock.ToString(), host.ATicket.ToString(), host.AReversal.ToString(), "Alphareversal", "24242", "ALPHA 4242", "ALPHA4242", "14243", host.AAsset.ToString(), "Alphamachine", "ALPHA-PEL", "ALPHA 0001", host.AMeter.ToString(), "4242.5", IsolationHost.ALabelToken,
            host.AImport.ToString(), "Alphaimport.xlsx", "ALPHA-IMPORT", host.ADevice.ToString(), "Alphatablet",
            host.ASupportSession.ToString(), "Alphasupport", host.AEntry.ToString(), "Alphaentry", "4250.5", "Alphachecklist", host.AHold.ToString(), "Alphaflag", "Alphameterevent",
            host.AReviewItem.ToString(), "sha256:a1a1a1a1", host.AFlag.ToString(), host.ACase.ToString(), "Alphacase", host.ANotification.ToString(), "/alpha-notice"],
            $"{operationId} returned tenant A's data to tenant B");
        (await TenantRowCountsAsync(host.A.Id)).Should().Equal(before, $"{operationId} changed tenant A's rows");
    }

    [Fact]
    public void Every_exemption_names_an_existing_operation_and_gives_a_reason()
    {
        var operations = Operations().Select(row => row.Data.Item1).ToHashSet(StringComparer.Ordinal);
        foreach (var (operation, reason) in Exemptions)
        {
            operations.Should().Contain(operation, "a stale exemption hides nothing but suggests a review that did not happen");
            reason.Length.Should().BeGreaterThan(20);
        }
    }

    [Fact]
    public async Task Positive_control_tenant_A_sees_its_own_data_so_the_markers_are_detectable()
    {
        var response = await SendAsync("GET", "/api/v1/tenancy/current", TestTokens.ForTenant(host.A.Id));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().ContainAll(host.A.Markers);
    }

    [Fact]
    public async Task Positive_control_the_attacker_is_a_real_administrator_of_its_own_tenant()
    {
        var own = await SendAsync("GET", "/api/v1/identity/users", TestTokens.ForTenant(host.B.Id, IsolationHost.AttackerSubject));
        var victim = await SendAsync("GET", "/api/v1/identity/users", TestTokens.ForTenant(host.A.Id, "someone-of-a"));

        own.StatusCode.Should().Be(HttpStatusCode.OK, "user management really runs for the attacker");
        (await own.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("Bravoadmin").And.NotContain("Alphauser");
        victim.StatusCode.Should().Be(HttpStatusCode.Forbidden, "an unknown subject of A is no administrator");
    }

    [Fact]
    public async Task Positive_control_a_workbook_body_is_read_as_its_cells()
    {
        var response = await SendAsync("GET", "/api/v1/imports/templates/assets?language=en", TestTokens.ForTenant(host.B.Id, IsolationHost.AttackerSubject));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadBodyAsync(response)).Should().Contain("PEL-01", "the example cell is only visible once the workbook is unpacked");
    }

    [Fact]
    public async Task The_published_contract_is_the_one_the_suite_attacks()
    {
        var published = await host.Client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative), TestContext.Current.CancellationToken);
        var runtime = JsonDocument.Parse(published).RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).Order();

        runtime.Should().Equal(Contract.GetProperty("paths").EnumerateObject().Select(p => p.Name).Order(),
            "openapi/v1.json is regenerated by the build; commit it");
    }

    /// <summary>Tenant B's attacker, signed in just now (any step-up is satisfied).</summary>
    private string RecentAttacker() =>
        TestTokens.Create(IsolationHost.AttackerSubject,
            (Karry.BuildingBlocks.Tenancy.TenantResolutionMiddleware.TenantClaim, host.B.Id.ToString()),
            (Karry.BuildingBlocks.Authorization.PermissionMiddleware.AuthTimeClaim,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Route values that point at tenant A's resources; a new parameter must be added here (and seeded).</summary>
    private (string Path, bool TargetsA) Fill(string template)
    {
        var path = template;
        var targetsA = false;
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(template, "{([^}:]+)[^}]*}"))
        {
            var value = AttackValue(match.Groups[1].Value, template)
                ?? throw new InvalidOperationException($"No attack value for route parameter '{match.Groups[1].Value}' in {template}: add one pointing at tenant A's data.");
            path = path.Replace(match.Value, Uri.EscapeDataString(value), StringComparison.Ordinal);
            targetsA |= !CatalogueParameters.Contains(match.Groups[1].Value);
        }

        return (path, targetsA);
    }

    /// <summary>
    /// Parameters that name a catalogue entry shared by every tenant (an import kind), not a resource of A: B gets its own
    /// answer (200), and the body check below still proves none of A's values are in it.
    /// </summary>
    private static readonly HashSet<string> CatalogueParameters = new(StringComparer.Ordinal) { "kind", "assetType", "rule", "recordType", "noticeType", "channel" };

    /// <summary>The body as text; a workbook (a zip) is unpacked so the marker check sees its cells and lists.</summary>
    [System.Text.RegularExpressions.GeneratedRegex("\"traceId\":\"[0-9a-f-]*\"")]
    private static partial System.Text.RegularExpressions.Regex TraceId();

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        if (bytes is not [0x50, 0x4B, ..])
        {
            // A problem's trace ID is random hex: it can contain a short numeric marker (14243) by chance; it is never data.
            return TraceId().Replace(System.Text.Encoding.UTF8.GetString(bytes), "\"traceId\":\"\"");
        }

        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes), System.IO.Compression.ZipArchiveMode.Read);
        var text = new System.Text.StringBuilder();
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            text.Append(await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
        }

        return text.ToString();
    }

    /// <summary>A's value for a route parameter: a route-specific one first, then A's record of that name; null for a parameter the suite does not attack.</summary>
    private string? AttackValue(string parameter, string template) =>
        RouteValues().FirstOrDefault(r => r.Parameter == parameter && template.Contains(r.Route, StringComparison.Ordinal)).Value
        ?? RecordValues().GetValueOrDefault(parameter);

    /// <summary>Values that depend on the route, first match wins.</summary>
    private (string Parameter, string Route, string Value)[] RouteValues() =>
    [
        ("id", "/api/v1/identity/users/", host.AUser.Id.ToString()),
        ("id", "/api/v1/identity/devices/", host.ADevice.ToString()),
        ("id", "/support", host.ASupportSession.ToString()),
        ("effectiveFrom", "/api/v1/organization/sites/", IsolationHost.AShiftDate),
        ("date", "/api/v1/organization/sites/", IsolationHost.AShiftDate),
        // A record type of the catalogue: B reads and publishes its own policy of it, never A's (ReviewPoliciesTests).
        ("recordType", "/api/v1/verification/", "fieldops.shift_entry"),
        // A rule of the catalogue: B reads and sets its own settings of it, never A's (RuleSettingsApiTests checks A's stay).
        ("rule", "/api/v1/integrity/", "RULE-FO-04"),
        // A notice type and channel of the catalogue: B sets its own rule switch and its own person's choice, never A's.
        ("noticeType", "/api/v1/notifications/", "asset.unsafe"),
        ("channel", "/api/v1/notifications/", "push"),
        // A template lists the caller's own values (e.g. site codes): B gets its own, never A's (see CatalogueParameters).
        ("kind", "/api/v1/imports/", "assets"),
        ("effectiveFrom", "/api/v1/materials/", IsolationHost.AShiftDate),
        ("code", "/api/v1/identity/roles/", host.ARole),
        ("key", "/api/v1/flags/", "portal.usage-banner"), // a real flag, so the change would apply
    ];

    /// <summary>A's records by parameter name, for any route.</summary>
    private Dictionary<string, string> RecordValues() => new(StringComparer.Ordinal)
    {
        ["siteId"] = host.ASite.ToString(),
        ["materialId"] = host.AMaterial.ToString(),
        ["customerId"] = host.ACustomer.ToString(),
        ["productId"] = host.AProduct.ToString(),
        ["priceListId"] = host.APriceList.ToString(),
        ["orderId"] = host.AOrder.ToString(),
        ["haulerId"] = host.AHauler.ToString(),
        ["truckId"] = host.ATruck.ToString(),
        ["storageId"] = host.AStorage.ToString(),
        ["otherUseId"] = host.AOtherUse.ToString(),
        ["blockId"] = host.ANumberBlock.ToString(),
        ["ticketId"] = host.ATicket.ToString(),
        ["reversalId"] = host.AReversal.ToString(),
        ["closeId"] = host.AClose.ToString(),
        ["assetId"] = host.AAsset.ToString(),
        ["meterId"] = host.AMeter.ToString(),
        ["importId"] = host.AImport.ToString(),
        ["envelopeId"] = host.AEnvelope.ToString(),
        ["entryId"] = host.AEntry.ToString(),
        ["holdId"] = host.AHold.ToString(),
        ["itemId"] = host.AReviewItem.ToString(),
        ["notificationId"] = host.ANotification.ToString(),
        ["flagId"] = host.AFlag.ToString(),
        ["caseId"] = host.ACase.ToString(),
        // A meter event photo of A (the seeded event names it): B never reads it.
        ["sha256"] = new string('a', 64),
        // A catalogue value, as an import kind: B gets its own checklist of that type, never A's.
        ["assetType"] = IsolationHost.AChecklistType,
        ["label"] = "KRY1:" + IsolationHost.ALabelToken,
        ["id"] = host.A.Id.ToString(),
        ["tenantId"] = host.A.Id.ToString(),
        ["slug"] = host.A.Slug,
    };

    /// <summary>The photo and evidence routes take an image, not JSON.</summary>
    private static bool IsImageUpload(string method, string path) =>
        method is "PUT" ? path.EndsWith("/photo", StringComparison.Ordinal) : method is "POST" && path.EndsWith("/evidence", StringComparison.Ordinal);

    private async Task<HttpResponseMessage> SendAsync(string method, string path, string token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        if (IsImageUpload(method, path))
        {
            // A real image, so only the asset check can refuse it (the photo routes accept images, not JSON).
            request.Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0]);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        }
        else if (method is "POST" or "PUT" or "PATCH")
        {
            request.Content = new StringContent($$"""{"tenantId":"{{host.A.Id}}"}""", Encoding.UTF8, "application/json");
        }

        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Rows of tenant A in every table that has a tenant_id column (read as administrator, past RLS).</summary>
    private async Task<IReadOnlyList<string>> TenantRowCountsAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            """
            SELECT format('%I.%I', table_schema, table_name) FROM information_schema.columns
            WHERE column_name = 'tenant_id' AND data_type = 'uuid'
              AND table_schema NOT IN ('pg_catalog', 'information_schema') AND table_schema NOT LIKE '\_timescaledb%'
            ORDER BY 1
            """, connection))
        await using (var reader = await list.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                tables.Add(reader.GetString(0));
            }
        }

        var counts = new List<string>();
        foreach (var table in tables)
        {
            // Table names come from the catalog, quoted by format(%I).
            await using var count = new NpgsqlCommand($"SELECT count(*) FROM {table} WHERE tenant_id = @tenant", connection);
            count.Parameters.AddWithValue("tenant", tenant);
            counts.Add($"{table}={await count.ExecuteScalarAsync(TestContext.Current.CancellationToken)}");
        }

        return counts;
    }
}
