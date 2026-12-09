using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Domain;

/// <summary>One point of a calibration table: the fuel's height on the dipstick and the litres the tank then holds.</summary>
public readonly record struct CalibrationPoint(decimal DipCm, decimal Litres);

/// <summary>
/// How a storage's dip becomes litres (US-P3-FUEL-01 AC1, ADR-0046 §1): points in increasing order, both columns, and
/// linear interpolation between two of them. A dip outside the table is refused: nothing is guessed beyond it.
/// </summary>
public sealed class CalibrationTable
{
    public const int MaxPoints = 2_000;

    public const decimal MaxDipCm = 2_000m;

    public const decimal MaxLitres = 9_999_999.99m;

    public static readonly Error TooShort = Error.Validation(
        "fuel.calibration_points", $"A calibration table has 2 to {MaxPoints} points.");

    public static readonly Error ValueInvalid = Error.Validation(
        "fuel.calibration_value", "A dip is 0 or more, in steps of 0.1 cm; litres are 0 or more, to 0.01 L.");

    public static readonly Error NotIncreasing = Error.Validation(
        "fuel.calibration_not_increasing", "Each point is higher on the dipstick than the one before and holds more litres.");

    public static readonly Error DipOutOfRange = Error.Validation("fuel.dip_out_of_range", "This dip is outside the calibration table.");

    private CalibrationTable(IReadOnlyList<CalibrationPoint> points) => Points = points;

    public IReadOnlyList<CalibrationPoint> Points { get; }

    /// <summary>The table of the points as given, or why they are none.</summary>
    public static Result<CalibrationTable> From(IReadOnlyList<CalibrationPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count is < 2 or > MaxPoints)
        {
            return TooShort;
        }

        if (!points.All(IsPoint))
        {
            return ValueInvalid;
        }

        var increasing = points.Zip(points.Skip(1)).All(pair => Rises(pair.First, pair.Second));
        return increasing ? new CalibrationTable([.. points]) : NotIncreasing;
    }

    /// <summary>
    /// The litres at a dip, rounded to 0.01 L as a person writes them down (ADR-0046 §2): every figure computed after is
    /// exact on this value.
    /// </summary>
    public Result<decimal> LitresAt(decimal dipCm)
    {
        if (dipCm < Points[0].DipCm || dipCm > Points[^1].DipCm)
        {
            return DipOutOfRange;
        }

        var upper = 1;
        while (Points[upper].DipCm < dipCm)
        {
            upper++;
        }

        var (low, high) = (Points[upper - 1], Points[upper]);
        var litres = low.Litres + ((dipCm - low.DipCm) / (high.DipCm - low.DipCm) * (high.Litres - low.Litres));
        return Math.Round(litres, 2, MidpointRounding.ToEven);
    }

    /// <summary>
    /// What one 0.1 cm step of the dipstick is worth in litres at this level (the step up, or down at the top of the table):
    /// the least a dip can tell apart there, so a difference smaller than this is a reading, not a loss (ADR-0046 §3).
    /// </summary>
    public Result<decimal> StepLitresAt(decimal dipCm)
    {
        var here = LitresAt(dipCm);
        if (!here.IsSuccess)
        {
            return here.Error;
        }

        var neighbour = LitresAt(dipCm + 0.1m);
        if (!neighbour.IsSuccess)
        {
            neighbour = LitresAt(dipCm - 0.1m);
        }

        return neighbour.IsSuccess ? Math.Abs(neighbour.Value - here.Value) : neighbour.Error;
    }

    private static bool IsPoint(CalibrationPoint point) => IsDip(point.DipCm) && IsVolume(point.Litres);

    private static bool IsDip(decimal cm) => cm is >= 0 and <= MaxDipCm && decimal.Round(cm, 1) == cm;

    private static bool IsVolume(decimal litres) => litres is >= 0 and <= MaxLitres && decimal.Round(litres, 2) == litres;

    private static bool Rises(CalibrationPoint before, CalibrationPoint after) => after.DipCm > before.DipCm && after.Litres > before.Litres;
}
