using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Host.IntegrationTests;

/// <summary>The companies the host starts with, stored as the modules store them.</summary>
public partial class SyncHost
{
    /// <summary>The PBKDF2 hash a field user's PIN is stored as (few iterations: fast tests, same format).</summary>
    public static string PinHash(byte[] salt) =>
        $"pbkdf2-sha256$1000${Convert.ToBase64String(salt)}${Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(Pin, salt, 1000, HashAlgorithmName.SHA256, 32))}";

    /// <summary>A new seeded company (a test that changes data uses its own).</summary>
    public async Task<Company> CompanyAsync(string prefix)
    {
        var slug = $"{prefix}-{Guid.NewGuid():N}"[..20];
        var provisioned = await SendAsync(HttpMethod.Post, "/api/v1/tenancy/tenants", TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        provisioned.EnsureSuccessStatusCode();
        var id = (await provisioned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var company = new Company(id, slug, $"admin-{slug}", Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await SeedPeopleAsync(company);
        await SeedSitesAsync(company);
        await SeedMachinesAsync(company);
        await SeedMaterialAsync(company);
        return company;
    }

    /// <summary>The Tenant Admin, and three operators: of North, of every site, of South.</summary>
    private async Task SeedPeopleAsync(Company company)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        await ExecuteAsync(
            """
            INSERT INTO identity.users (id, tenant_id, kind, status, first_name, last_name, email, subject, roles, created_at)
            VALUES (gen_random_uuid(), $1, 'Office', 'Active', 'Admin', 'Sync', $2, $3, '[{"role":"tenant-admin","siteId":null}]', now());
            """, company.Id, $"{company.AdminSubject}@sync.test", company.AdminSubject);
        foreach (var (user, employeeId, roles, pin) in new[]
        {
            (company.Operator, "OP-1", $$"""[{"role":"operator","siteId":"{{company.North}}"}]""", true),
            (company.Roaming, "OP-2", """[{"role":"operator","siteId":null}]""", false),
            (company.Elsewhere, "OP-3", $$"""[{"role":"operator","siteId":"{{company.South}}"}]""", true),
        })
        {
            await ExecuteAsync(
                """
                INSERT INTO identity.users (id, tenant_id, kind, status, first_name, last_name, employee_id, pin_hash, roles, created_at)
                VALUES ($1, $2, 'Field', 'Active', 'Opérateur', $3, $3, $4, $5::jsonb, now())
                """, user, company.Id, employeeId, pin ? PinHash(salt) : DBNull.Value, roles);
        }
    }

    /// <summary>North and South, with a shift pattern on North and days off on both.</summary>
    private async Task SeedSitesAsync(Company company)
    {
        foreach (var (site, code) in new[] { (company.North, "NORD"), (company.South, "SUD") })
        {
            await ExecuteAsync(
                """
                INSERT INTO organization.sites (id, tenant_id, code, name, type, address_line, city, country, location, time_zone, status, created_at, changed_at)
                VALUES ($1, $2, $3, $4, 'Quarry', 'Route 1', 'Tunis', 'TN', ST_SetSRID(ST_MakePoint(10.0, 36.8), 4326), 'Africa/Tunis', 'Active', now(), now())
                """, site, company.Id, code, $"Carrière {code}");
        }

        await ExecuteAsync(
            """
            INSERT INTO organization.shift_patterns (id, tenant_id, site_id, effective_from, shifts, created_at, changed_at)
            VALUES ($1, $2, $3, '2099-01-01', '[{"Code":"J","Name":"Jour","Start":"06:00","End":"18:00","Days":["mon","tue"]}]', now(), now())
            """, company.Pattern, company.Id, company.North);
        foreach (var (site, date, name) in new[] { (company.North, "2099-05-01", "Fête du travail"), (company.North, "2020-01-01", "Passé"), (company.South, "2099-05-02", "Sud") })
        {
            await ExecuteAsync(
                """
                INSERT INTO organization.non_working_days (id, tenant_id, site_id, date, kind, name, changed_at)
                VALUES (gen_random_uuid(), $1, $2, $3::date, 'PublicHoliday', $4, now())
                """, company.Id, site, date, name);
        }
    }

    /// <summary>Two machines on North, one of them with a meter, and one on South.</summary>
    private async Task SeedMachinesAsync(Company company)
    {
        foreach (var (asset, site, code) in new[] { (company.Excavator, company.North, "PEL-01"), (company.Loader, company.North, "CHG-01"), (company.Truck, company.South, "DMP-01") })
        {
            await ExecuteAsync(
                """
                WITH asset AS (
                  INSERT INTO assets.assets (id, tenant_id, code, name, type, make, model, site_id, status, label_token, created_at, changed_at)
                  VALUES ($1, $2, $3, $4, 'excavator', 'Caterpillar', '336', $5, 'Active', $6, now(), now())
                  RETURNING id, tenant_id, site_id)
                INSERT INTO assets.site_assignments (tenant_id, asset_id, site_id, "from") SELECT tenant_id, id, site_id, now() FROM asset
                """, asset, company.Id, code, $"Machine {code}", site, $"TOKEN{asset:N}"[..26].ToUpperInvariant());
        }

        await ExecuteAsync(
            """
            INSERT INTO assets.meters (id, tenant_id, asset_id, kind, initial_reading, installed_on, status, "offset", last_value, last_read_at, created_at, changed_at)
            VALUES ($1, $2, $3, 'Hours', 10, '2026-01-01', 'Ok', 0, 10, '2026-01-01T00:00:00Z', now(), now())
            """, company.Meter, company.Id, company.Excavator);
    }

    /// <summary>One product with its densities.</summary>
    private async Task SeedMaterialAsync(Company company)
    {
        await ExecuteAsync(
            """
            INSERT INTO materials.materials (id, tenant_id, code, name, kind, density_versions, status, created_at, changed_at)
            VALUES ($1, $2, 'G-0/31', 'Grave 0/31.5', 'Product', '[{"EffectiveFrom":"2026-01-01","Bank":"2.2","Loose":"1.6","Compacted":null,"Moisture":"0.03"}]', 'Active', now(), now())
            """, company.Material, company.Id);
    }
}

/// <summary>A seeded company: its slug, admin, sites, machines (two on North, one on South), meter, material, field users.</summary>
public sealed record Company(
    Guid Id, string Slug, string AdminSubject, Guid North, Guid South, Guid Pattern, Guid Excavator, Guid Loader, Guid Truck, Guid Meter, Guid Material,
    Guid Operator, Guid Roaming, Guid Elsewhere);
