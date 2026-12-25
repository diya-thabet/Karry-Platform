namespace Karry.Testing;

/// <summary>
/// Migration linter (US-P1-TEN-02 AC5, TC-P1-TEN-004): inspects the <b>migrated database</b> (not the C# code) and
/// reports every table of a Karry schema that lacks tenant row-level security and is not declared in
/// <c>deploy/database/global-reference-tables.txt</c>. A stale or reason-less declaration is a violation too.
/// </summary>
public static class MigrationLinter
{
    public const string DeclarationsFile = "deploy/database/global-reference-tables.txt";

    private const string CurrentTenant = "(NULLIF(current_setting('app.tenant_id'::text, true), ''::text))::uuid";
    private const string TenantPolicy = "(tenant_id = " + CurrentTenant + ")";
    private const string PlatformRowsPolicy = "(NOT (tenant_id IS DISTINCT FROM " + CurrentTenant + "))";

    public sealed record Declaration(string Schema, string Table, string Kind, string Reason);

    public static IReadOnlyList<Declaration> ReadDeclarations(string path)
    {
        var declarations = new List<Declaration>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split('|', StringSplitOptions.TrimEntries);
            var name = parts[0].Split('.');
            declarations.Add(new Declaration(name[0], name.Length > 1 ? name[1] : string.Empty,
                parts.Length > 1 ? parts[1] : string.Empty, parts.Length > 2 ? parts[2] : string.Empty));
        }

        return declarations;
    }

    public static async Task<IReadOnlyList<string>> LintAsync(string adminConnectionString, IReadOnlyList<Declaration> declarations)
    {
        var tables = await TenantTables.ReadAsync(adminConnectionString).ConfigureAwait(false);
        return
        [
            .. declarations.Where(d => !IsComplete(d)).Select(d => $"{d.Schema}.{d.Table}: declaration needs 'schema.table | global|platform-rows | reason'."),
            .. tables.SelectMany(table => ViolationsOf(table, declarations.FirstOrDefault(d => Covers(d, table))?.Kind)),
            .. declarations.Where(d => d.Table.Length > 0 && !tables.Any(t => Covers(d, t)))
                .Select(d => $"{d.Schema}.{d.Table}: declared in {DeclarationsFile} but no such table (stale entry)."),
        ];
    }

    private static bool IsComplete(Declaration declaration) =>
        declaration.Kind is "global" or "platform-rows" && declaration.Table.Length > 0 && declaration.Reason.Length >= 10;

    private static bool Covers(Declaration declaration, TenantTable table) =>
        declaration.Table == table.Name && (declaration.Schema == "*" || declaration.Schema == table.Schema);

    private static IEnumerable<string> ViolationsOf(TenantTable table, string? kind) => kind switch
    {
        "global" => [],
        "platform-rows" => Unless(table.TenantColumn is "uuid" or "uuid?", $"{table.FullName}: platform-rows table needs a uuid tenant_id column.")
            .Concat(RlsViolationsOf(table, PlatformRowsPolicy)),
        _ => Unless(table.TenantColumn == "uuid", $"{table.FullName}: tenant table needs `tenant_id uuid NOT NULL` (or a declaration in {DeclarationsFile}).")
            .Concat(RlsViolationsOf(table, TenantPolicy)),
    };

    /// <summary>The policy must be exactly the one EnableTenantRls creates, as PostgreSQL stores (deparses) it.</summary>
    private static IEnumerable<string> RlsViolationsOf(TenantTable table, string policy) =>
    [
        .. Unless(table.RlsEnabled, $"{table.FullName}: row-level security not enabled."),
        .. Unless(table.RlsForced, $"{table.FullName}: row-level security not FORCEd (the owner would bypass it)."),
        .. Unless(table.Using == policy && table.WithCheck == policy,
            $"{table.FullName}: needs the tenant_isolation policy (USING = WITH CHECK on nullif(current_setting('app.tenant_id', true), ''))."),
    ];

    private static IEnumerable<string> Unless(bool condition, string violation) => condition ? [] : [violation];
}
