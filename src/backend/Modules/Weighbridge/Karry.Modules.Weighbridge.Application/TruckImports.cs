using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// The <c>trucks</c> import (US-P3-SAL-04, ADR-0027): one row per truck, keyed by its plate however it is written
/// (spaces, dashes and case ignored, TC-P3-WB-016), naming its hauler by name. A new plate registers an active truck; a
/// known plate changes its details. An empty cell keeps what the truck has (a file never erases a registered tare by
/// leaving a column out); the three tare cells go together. An archived truck is an error (restore it on screen first).
/// An unverified truck stays unverified: verifying is someone else's decision (<c>weighbridge.trucks.verify</c>), and
/// the weighmaster, who may import, does not clear the flag of a truck met at the desk. Nothing is saved unless every
/// row is valid.
/// </summary>
public sealed class TruckImport(
    ITruckStore store, IHaulerStore haulers, ITenantDirectory tenants, ICallerAccess caller, ITenantContext tenant, TimeProvider clock) : IImportTarget
{
    public static readonly Error Archived = Error.Conflict("weighbridge.truck_archived", "This truck is archived: restore it before changing it.");

    private static readonly string[] TareCells = ["tareKg", "tareOn", "tareMethod"];

    public string Kind => "trucks";

    public string Permission => WeighbridgePermissions.TrucksManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("plate", "Plate", "Plaque", Required: true, Example: "123 TU 4567"),
        new("hauler", "Hauler", "Transporteur", Required: false, List: "haulers", Example: "Transports Ben Salah"),
        new("tareKg", "Registered tare (kg)", "Tare enregistrée (kg)", Required: false, Example: "14200"),
        new("tareOn", "Tare date", "Date de la tare", Required: false, Example: "2026-11-02"),
        new("tareMethod", "Tare method", "Méthode de la tare", Required: false, List: "tareMethods", Example: "weighed"),
        new("maxPayloadKg", "Legal payload (kg)", "Charge utile légale (kg)", Required: false, Example: "26000"),
        new("axles", "Axles", "Essieux", Required: false, Example: "2+3"),
    ];

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken) =>
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["haulers"] = [.. (await ActiveHaulersAsync(cancellationToken).ConfigureAwait(false)).Values.Select(h => h.Name).Order(StringComparer.Ordinal)],
            ["tareMethods"] = [TruckRules.MethodCode(TareMethod.Weighed), TruckRules.MethodCode(TareMethod.Declared)],
        };

    public async Task<ImportValidation> ValidateAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken) =>
        (await PrepareAsync(rows, cancellationToken).ConfigureAwait(false)).Validation;

    public async Task<ImportCommit> CommitAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(rows, cancellationToken).ConfigureAwait(false);
        if (prepared.Validation.HasErrors)
        {
            return new ImportCommit(prepared.Validation, 0, 0, 0);
        }

        foreach (var (plate, details) in prepared.Registrations)
        {
            store.Add(Truck.Register(clock, Tenant, new NewTruck(plate, details), caller.Subject));
        }

        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false)
            ? ImportCommits.Of(prepared.Validation)
            : ImportCommits.DataChanged(prepared.Validation);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Weighbridge needs a tenant.");

    /// <summary>The company's active haulers, by name key (a name matches however it is written).</summary>
    private async Task<Dictionary<string, Hauler>> ActiveHaulersAsync(CancellationToken cancellationToken) =>
        (await haulers.ListAsync(includeArchived: false, cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.NameKey, StringComparer.Ordinal);

    private async Task<(ImportValidation Validation, List<(string Plate, TruckDetails Details)> Registrations)> PrepareAsync(
        IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var keys = rows.Select(KeyOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var existing = (await store.FindByKeysAsync(keys, cancellationToken).ConfigureAwait(false)).ToDictionary(t => t.PlateKey, StringComparer.Ordinal);
        var context = new TruckContext(await ActiveHaulersAsync(cancellationToken).ConfigureAwait(false),
            await CompanyDay.TodayAsync(tenants, Tenant, clock, cancellationToken).ConfigureAwait(false));
        var planner = new ImportPlanner(rows, "plate", KeyOf);
        var registrations = new List<(string, TruckDetails)>();
        foreach (var row in rows)
        {
            var reader = new RowReader(row);
            var read = Read(reader, existing, context);
            var accepted = planner.Accept(reader) ? read : null;
            if (accepted is null)
            {
                continue;
            }

            if (accepted.Truck is not { } truck)
            {
                registrations.Add((accepted.Plate, accepted.Details));
                planner.Plan(row, accepted.Plate, ImportAction.Create);
                continue;
            }

            planner.Plan(row, truck.Plate, truck.Change(clock, accepted.Details, caller.Subject));
        }

        return (planner.Validation, registrations);
    }

    /// <summary>One row as read; an archived truck is an issue. Null when the plate or a detail does not read.</summary>
    private TruckRow? Read(RowReader reader, Dictionary<string, Truck> existing, TruckContext context)
    {
        reader.Required(Columns);
        var plate = reader.Text("plate", TruckRules.Plate);
        var truck = plate is null ? null : existing.GetValueOrDefault(TruckRules.Key(plate));
        reader.AddIf(truck is { Status: TruckStatus.Archived }, "plate", Archived);
        var details = Details(reader, truck?.Details, context);
        return (plate, details) is ({ } known, { } complete) ? new TruckRow(known, truck, complete) : null;
    }

    /// <summary>A row's plate, the registered truck it names (none: a new one) and the truck's details after the import.</summary>
    private sealed record TruckRow(string Plate, Truck? Truck, TruckDetails Details);

    /// <summary>What every row is checked against: the company's active haulers by name key, and today on its clock.</summary>
    private sealed record TruckContext(Dictionary<string, Hauler> Haulers, DateOnly Today);

    /// <summary>The row's details over <paramref name="current"/> (empty cells keep it); null when a cell does not read.</summary>
    private static TruckDetails? Details(RowReader reader, TruckDetails? current, TruckContext context)
    {
        var start = reader.Issues.Count;
        var haulerId = HaulerOf(reader, context.Haulers) ?? current?.HaulerId;
        var tare = TareOf(reader, context.Today, current?.Tare, start);
        var payload = reader.Number("maxPayloadKg") is { } kg ? Checked(reader, "maxPayloadKg", TruckRules.Payload(kg)) : current?.MaxPayloadKg;
        var axles = reader["axles"] is { } text ? Checked(reader, "axles", TruckRules.Axles(text)) : current?.Axles;
        return reader.Issues.Count == start ? new TruckDetails(haulerId, tare, payload, axles) : null;
    }

    /// <summary>The hauler the row names (matched however it is written); an unknown name is an error.</summary>
    private static Guid? HaulerOf(RowReader reader, Dictionary<string, Hauler> active)
    {
        if (reader["hauler"] is not { } name)
        {
            return null;
        }

        if (active.TryGetValue(TruckRules.Key(name), out var hauler))
        {
            return hauler.Id.Value;
        }

        reader.Add("hauler", TruckOperations.HaulerUnknown);
        return null;
    }

    /// <summary>
    /// The registered tare: its mass, day and method go together; the issue points at the wrong cell (the mass, else the
    /// day, else the method), unless the row's details already have an issue since <paramref name="start"/>.
    /// </summary>
    private static RegisteredTare? TareOf(RowReader reader, DateOnly today, RegisteredTare? current, int start)
    {
        if (Array.TrueForAll(TareCells, cell => reader[cell] is null))
        {
            return current;
        }

        var kg = reader.Number("tareKg");
        var on = reader.Date("tareOn");
        var tare = TruckRules.Tare(kg, on, reader["tareMethod"], today);
        if (tare.IsSuccess || reader.Issues.Count > start)
        {
            return tare.IsSuccess ? tare.Value : null;
        }

        reader.Add(WrongTareCell(kg, on, today), tare.Error!);
        return null;
    }

    private static string WrongTareCell(decimal? kg, DateOnly? on, DateOnly today)
    {
        if (kg is null || !TruckRules.Payload(kg).IsSuccess)
        {
            return "tareKg";
        }

        return on is null || on > today ? "tareOn" : "tareMethod";
    }

    private static T? Checked<T>(RowReader reader, string column, Result<T?> result)
    {
        if (result.IsSuccess)
        {
            return result.Value;
        }

        reader.Add(column, result.Error!);
        return default;
    }

    private static string? KeyOf(ImportRow row) => TruckRules.Plate(row["plate"]) is { IsSuccess: true } plate ? TruckRules.Key(plate.Value) : null;
}
