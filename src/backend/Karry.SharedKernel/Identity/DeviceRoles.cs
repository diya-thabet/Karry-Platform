namespace Karry.SharedKernel.Identity;

/// <summary>
/// What an enrolled device is for (ADR-0045 §1), chosen with its enrollment code: the field screens (shifts,
/// checklists) or the weighbridge desk.
/// </summary>
public static class DeviceRoles
{
    public const string Field = "field";

    public const string Weighbridge = "weighbridge";

    public static IReadOnlyList<string> All { get; } = [Field, Weighbridge];
}
