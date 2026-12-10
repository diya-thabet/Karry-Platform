
namespace Karry.Modules.FieldOps.Tests;

/// <summary>Plants anomalies in signed facts and keeps the flags they must open.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    /// <summary>
    /// Plants anomalies at random and records the flag each must open. The draws happen in a fixed order, so a seed always
    /// plants the same anomalies.
    /// </summary>
    private sealed partial class AnomalyPlanter(Random random, DateTimeOffset now)
    {
        private readonly List<string> used = [];

        public Random Random => random;

        public List<string> Expected { get; } = [];

        public Dictionary<string, int> Planted { get; } = new(StringComparer.Ordinal);

        public string Summary => string.Join(", ", Planted.Select(p => $"{p.Key} ×{p.Value}"));

        public bool Plant(string rule, double chance)
        {
            var yes = random.NextDouble() < chance;
            if (yes)
            {
                Planted[rule] = Planted.GetValueOrDefault(rule) + 1;
            }

            return yes;
        }

        /// <summary>An anomaly on one signed fact: the flag's subject is its envelope, its key the part (start or end).</summary>
        public bool Flag(string rule, Guid root, string part)
        {
            var yes = Plant(rule, 0.15);
            if (yes)
            {
                Expected.Add($"{rule}|{root}|{part}");
            }

            return yes;
        }

        /// <summary>The photo, then a missing capture record, a position outside the site and a skewed clock, in that order.</summary>
        public PlantedFacts Facts(Guid root, string part) => new(
            Photo(root, part),
            !Flag("RULE-FO-05", root, part),
            Flag("RULE-FO-04", root, part) ? Geo(36.9, 10.0, 15) : null,
            Flag("RULE-FO-03", root, part) ? DeviceTime(now.AddHours(3)) : null);

        /// <summary>A photo of an earlier entry, now and then; otherwise a fresh one.</summary>
        private string Photo(Guid root, string part)
        {
            if (used.Count > 0 && Plant("RULE-FO-06", 0.1))
            {
                Expected.Add($"RULE-FO-06|{root}|{part}");
                return used[random.Next(used.Count)];
            }

            var photo = NextPhoto();
            used.Add(photo);
            return photo;
        }
    }
}
