
namespace Karry.Modules.FieldOps.Tests;

/// <summary>The meter values the planter signs, now and then ones that do not add up.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    private sealed partial class AnomalyPlanter
    {
        /// <summary>The meter's last end (a random first value), or now and then a start that does not continue it.</summary>
        public decimal StartValue(Guid meter, (Guid Root, decimal End)? before, Guid root)
        {
            var due = before?.End ?? 1000m + random.Next(0, 5000);
            if (before is not { } previous || !Plant("RULE-FO-01", 0.3))
            {
                return due;
            }

            var value = due + (random.Next(1, 200) / 10m * (random.Next(2) == 0 ? -1 : 1));
            Expected.Add($"RULE-FO-01|{meter}|{previous.Root}>{root}");
            return value < 0 ? due + 1m : value;
        }

        /// <summary>An ordinary 0 to 8 hours, or now and then a delta out of bounds (negative, or beyond 8.5 h).</summary>
        public decimal Delta(Guid root)
        {
            var delta = random.Next(0, 81) / 10m;
            if (!Plant("RULE-FO-02", 0.25))
            {
                return delta;
            }

            Expected.Add($"RULE-FO-02|{root}|delta");
            return random.Next(2) == 0 ? -random.Next(1, 50) / 10m : 8.5m + (random.Next(1, 100) / 10m);
        }
    }
}
