using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Weighbridge.Domain;

/// <summary>What a truck weighs and carries: its registered tare, its legal payload and its axles.</summary>
public static partial class TruckRules
{
    public static Result<RegisteredTare?> Tare(decimal? kg, DateOnly? on, string? method, DateOnly today)
    {
        if ((kg, on) is (null, null) && string.IsNullOrWhiteSpace(method))
        {
            return (RegisteredTare?)null;
        }

        if ((kg, on, MethodOf(method)) is not ({ } mass, { } day, { } how))
        {
            return TareInvalid;
        }

        return Mass(mass) && day <= today ? new RegisteredTare(mass, day, how) : TareInvalid;
    }

    private static TareMethod? MethodOf(string? method) => method?.Trim().ToLowerInvariant() switch
    {
        "weighed" => Domain.TareMethod.Weighed,
        "declared" => Domain.TareMethod.Declared,
        _ => null,
    };

    public static Result<decimal?> Payload(decimal? kg) => kg is null ? (decimal?)null : Mass(kg.Value) ? kg : PayloadInvalid;

    public static Result<string?> Axles(string? axles)
    {
        var value = string.IsNullOrWhiteSpace(axles) ? null : axles.Replace(" ", string.Empty, StringComparison.Ordinal);
        return value is null || AxlePattern().IsMatch(value) ? value : AxlesInvalid;
    }

    public static string MethodCode(TareMethod method) => method == Domain.TareMethod.Weighed ? "weighed" : "declared";

    /// <summary>A positive mass of whole kilograms, at most <see cref="MaxKg"/>.</summary>
    private static bool Mass(decimal kg) => kg is > 0m and <= MaxKg && decimal.Truncate(kg) == kg;

    [GeneratedRegex(@"^[2-9](\+[1-9]){0,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex AxlePattern();
}
