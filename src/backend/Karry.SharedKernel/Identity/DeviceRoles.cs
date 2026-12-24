namespace Karry.SharedKernel.Identity;

/// <summary>
/// What an enrolled device is for (ADR-0045 §1), chosen with its enrollment code: the field screens (shifts,
/// checklists) or the weighbridge desk.
/// </summary>
public static class DeviceRoles
{
    public const string Field = "field";

    public const string Weighbridge = "weighbridge";

    /// <summary>The store tablet: parts handed over with two signatures (ADR-0059 §9).</summary>
    public const string Store = "store";

    public static IReadOnlyList<string> All { get; } = [Field, Weighbridge, Store];
}
