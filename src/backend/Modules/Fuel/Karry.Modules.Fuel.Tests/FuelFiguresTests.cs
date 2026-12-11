using Karry.Modules.Assets.Contracts;
using Karry.Modules.Documents.Contracts;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Fuel.Tests;

/// <summary>The report's fuel figures (TC-P3-RPT-001, ADR-0053 §2): a fixed baseline, receipt time, the price in force.</summary>
[Trait("Story", "US-P3-INT-02")]
public sealed class FuelFiguresTests
{
    private static readonly Guid Meter = Guid.Parse("0192f0c1-0000-7000-8000-00000000b001");

    /// <summary>Reported ten months after the baseline's start: further back than a consumption baseline reaches.</summary>
    private static readonly ReportPeriod December = ReportPeriod.Of(new DateOnly(2025, 12, 1), "UTC");

    private readonly Yard yard = new();

    [Fact]
    public async Task A_month_is_compared_with_the_first_three_months_however_long_ago_and_valued_at_the_price_in_force()
    {
        yard.Baseline();
        yard.Refuels(new DateOnly(2025, 12, 1), 3, 105m);
        yard.Price(new DateOnly(2025, 11, 1), 1.2m, December.To.AddDays(-3));
        yard.Price(new DateOnly(2025, 12, 1), 9m, December.To.AddDays(1));

        var figures = await yard.ReadAsync(December);

        figures["fuel.saved_litres"].Should().Be("45.0");
        figures["fuel.saved_value"].Should().Be("54.00", "a price set after the month ended is not the month's");
        figures["fuel.price_month"].Should().Be("2025-11");
        figures["fuel.machine.baseline_months"].Should().Be("2025-01 2025-02 2025-03");
        figures["fuel.machine.baseline_litres"].Should().Be("1080.0");
        figures["fuel.machine.baseline_use"].Should().Be("90.0");
        figures["fuel.machine.month_litres"].Should().Be("315.0");
        figures["fuel.machines_compared"].Should().Be("1");
    }

    [Fact]
    public async Task A_refuel_received_after_the_month_ended_changes_none_of_its_figures()
    {
        yard.Baseline();
        yard.Refuels(new DateOnly(2025, 12, 1), 3, 105m);
        var before = await yard.ReadAsync(December);

        yard.Late(new DateOnly(2025, 12, 28), December.To);

        (await yard.ReadAsync(December)).Should().Equal(before);
    }

    [Fact]
    public async Task Without_a_baseline_no_saving_is_claimed()
    {
        yard.Refuels(new DateOnly(2025, 12, 1), 3, 105m);

        var figures = await yard.ReadAsync(December);

        figures.Should().NotContainKey("fuel.saved_litres");
        figures["fuel.machines_without_baseline"].Should().Be("1");
    }

    /// <summary>One excavator, its hour meter ten hours further at each refuel.</summary>
    private sealed class Yard : IReportedRefuels, IMeterDirectory, IMeterEvents, IFuelPriceStore
    {
        private readonly TestAssets assets = new();
        private readonly List<RecordedRefuel> refuels = [];
        private readonly List<FuelPrice> prices = [];
        private Guid? machine;
        private decimal hours = 1000m;

        private Guid Machine => machine ??= assets.Add(Guid.NewGuid(), 600m);

        /// <summary>February to April's shape from January: nine intervals at 12 litres an hour.</summary>
        public void Baseline()
        {
            Refuels(new DateOnly(2025, 1, 1), 4, 120m);
            Refuels(new DateOnly(2025, 2, 1), 3, 120m);
            Refuels(new DateOnly(2025, 3, 1), 3, 120m);
        }

        public void Refuels(DateOnly month, int count, decimal litres)
        {
            for (var day = 0; day < count; day++)
            {
                var at = new DateTimeOffset(month.AddDays(day * 7), new TimeOnly(8, 0), TimeSpan.Zero);
                Add(at, litres, at.AddHours(1));
            }
        }

        public void Late(DateOnly day, DateTimeOffset received) => Add(new DateTimeOffset(day, new TimeOnly(9, 0), TimeSpan.Zero), 500m, received);

        public void Price(DateOnly month, decimal value, DateTimeOffset setAt) => prices.Add(FuelPrice.Set(
            new At(setAt), new TenantId(Guid.NewGuid()), new PriceDraft { Month = month, PricePerLitre = value, Currency = "EUR" }, null).Value);

        public async Task<Dictionary<string, string>> ReadAsync(ReportPeriod period)
        {
            var reading = new ConsumptionReading(null!, assets, this, new TestIntegrity());
            var lines = await new FuelFigures(this, reading, this, this).ReadAsync(period, TestContext.Current.CancellationToken);
            return lines.ToDictionary(l => l.Code, l => l.Value, StringComparer.Ordinal);
        }

        public Task<IReadOnlyList<RecordedRefuel>> ReceivedBeforeAsync(DateTimeOffset instant, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RecordedRefuel>>([.. refuels.Where(r => r.ReceivedAt < instant).OrderBy(r => r.At)]);

        public Task<MeterSummary?> FindAsync(Guid meterId, CancellationToken cancellationToken) =>
            Task.FromResult<MeterSummary?>(new MeterSummary(meterId, Machine, "PEL-01", "hours", "ok", []));

        public Task<IReadOnlyList<MeterEventSummary>> OfMeterAsync(Guid meterId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MeterEventSummary>>([]);

        public Task<IReadOnlyList<FuelPrice>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FuelPrice>>(prices);

        public Task AddAsync(FuelPrice price, CancellationToken cancellationToken) => throw new NotSupportedException();

        private void Add(DateTimeOffset at, decimal litres, DateTimeOffset received) => refuels.Add(new RecordedRefuel
        {
            Id = Guid.CreateVersion7(),
            AssetId = Machine,
            StorageId = Guid.NewGuid(),
            At = at,
            ReceivedAt = received,
            Litres = litres,
            MeterId = Meter,
            MeterReading = hours += 10m,
        });

        private sealed class At(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }
    }
}
