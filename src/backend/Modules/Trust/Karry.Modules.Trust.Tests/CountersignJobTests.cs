using System.Diagnostics.Metrics;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Contracts;
using Karry.Modules.Trust.Application;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Trust.Tests;

/// <summary>
/// The countersign job's own rules, without a database or a signing service (ADR-0033 §4, US-P2-SIG-03): batches and the
/// per-tenant cap, key publication, a signing outage, a failing tenant, and the lag. <see cref="CountersignTests"/> runs
/// it end to end against PostgreSQL and OpenBao.
/// </summary>
[Trait("Story", "US-P2-SIG-03")]
public sealed class CountersignJobTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private static readonly TenantId North = new(Guid.Parse("01970000-0000-7000-8000-0000000000a1"));

    private static readonly TenantId South = new(Guid.Parse("01970000-0000-7000-8000-0000000000a2"));

    private readonly Dictionary<TenantId, Book> books = [];
    private readonly Keys keys = new();
    private readonly Signer signer = new();
    private readonly ServiceProvider services;
    private readonly MetricsSeen seen;

    public CountersignJobTests()
    {
        services = new ServiceCollection()
            .AddLogging()
            .AddMetrics()
            .AddSingleton<CountersignMetrics>()
            .AddScoped<ITenantContext, TenantContext>()
            .AddScoped<ICountersignBook>(sp => books[sp.GetRequiredService<ITenantContext>().Current.GetValueOrDefault()])
            .AddSingleton<IServerKeyBook>(keys)
            .AddSingleton<ITenantDirectory>(new Tenants(books))
            .BuildServiceProvider();
        seen = new MetricsSeen(services.GetRequiredService<IMeterFactory>());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        seen.Dispose();
        services.Dispose();
    }

    [Fact]
    public async Task Pending_envelopes_are_countersigned_oldest_first_in_batches_until_a_batch_is_not_full()
    {
        var book = Tenant(North, Pending(250, minutesAgo: 30));

        var run = await RunAsync();

        run.Should().Be(new CountersignRun(1, 250, null, false, 0));
        book.Asked.Should().Equal(100, 100, 100, 1);
        book.Signed.Should().Equal(book.Envelopes.Select(e => e.EnvelopeId), "oldest first");
        (seen["karry.trust.countersigned"], seen["karry.trust.countersign_lag"]).Should().Be((250, 0));
    }

    [Fact]
    public async Task One_tenant_gets_at_most_ten_batches_a_run_and_what_is_left_sets_the_lag()
    {
        var book = Tenant(North, Pending(1050, minutesAgo: 60));

        var run = await RunAsync();

        run.Countersigned.Should().Be(CountersignEnvelopes.BatchSize * CountersignEnvelopes.MaxBatchesPerTenant);
        book.Asked.Should().HaveCount(CountersignEnvelopes.MaxBatchesPerTenant + 1, "ten batches, then the lag");
        run.OldestPending.Should().Be(Now - book.Envelopes[1000].ReceivedAt);
        seen["karry.trust.countersign_lag"].Should().Be(run.OldestPending!.Value.TotalSeconds);
    }

    [Fact]
    public async Task A_key_version_not_yet_published_is_published_once_before_it_is_used()
    {
        Tenant(North, Pending(3, minutesAgo: 5));
        keys.Published.Add("old");
        signer.KeyId = "new";

        await RunAsync();

        keys.Added.Should().Equal(["new"], "published once, with every version the service holds");
        keys.Published.Should().BeEquivalentTo(["old", "new"]);
    }

    [Fact]
    public async Task A_published_key_version_is_not_published_again()
    {
        Tenant(North, Pending(3, minutesAgo: 5));
        keys.Published.Add(signer.KeyId);

        await RunAsync();

        keys.Added.Should().BeEmpty();
    }

    [Fact]
    public async Task A_signing_outage_stops_the_run_counts_one_failure_and_still_measures_every_tenants_lag()
    {
        var north = Tenant(North, Pending(5, minutesAgo: 10));
        var south = Tenant(South, Pending(5, minutesAgo: 90));
        signer.FailAfter = 2;

        var run = await RunAsync();

        run.Should().Be(new CountersignRun(2, 2, Now - south.Envelopes[0].ReceivedAt, true, 1));
        (north.Signed.Count, south.Signed.Count).Should().Be((2, 0), "nothing more is signed once the service is down");
        (seen["karry.trust.countersigned"], seen["karry.trust.countersign_failures"]).Should().Be((2, 1));
    }

    [Fact]
    public async Task The_lag_is_the_oldest_pending_envelope_of_all_tenants()
    {
        var north = Tenant(North, Pending(1, minutesAgo: 90));
        Tenant(South, Pending(1, minutesAgo: 10));
        signer.Available = false;

        var run = await RunAsync();

        run.Should().Be(new CountersignRun(2, 0, Now - north.Envelopes[0].ReceivedAt, true, 0));
    }

    [Fact]
    public async Task A_tenant_whose_envelopes_cannot_be_read_is_counted_and_the_others_are_countersigned()
    {
        Tenant(North, Pending(2, minutesAgo: 5)).Broken = true;
        var south = Tenant(South, Pending(2, minutesAgo: 5));

        var run = await RunAsync();

        run.Should().Be(new CountersignRun(2, 2, null, false, 1));
        south.Signed.Should().HaveCount(2);
        seen["karry.trust.countersign_failures"].Should().Be(1);
    }

    [Fact]
    public async Task An_envelope_another_run_countersigned_meanwhile_is_not_counted_twice()
    {
        var book = Tenant(North, Pending(3, minutesAgo: 5));
        book.AlreadySigned.Add(book.Envelopes[1].EnvelopeId);

        var run = await RunAsync();

        run.Countersigned.Should().Be(2);
        seen["karry.trust.countersigned"].Should().Be(2);
    }

    [Fact]
    public async Task A_cancelled_run_stops_instead_of_counting_a_failure()
    {
        Tenant(North, Pending(2, minutesAgo: 5)).Cancelled = true;

        var run = () => RunAsync();

        await run.Should().ThrowAsync<OperationCanceledException>();
        seen.Has("karry.trust.countersign_failures").Should().BeFalse();
    }

    private Book Tenant(TenantId tenant, IReadOnlyList<PendingEnvelope> envelopes) => books[tenant] = new Book(envelopes);

    /// <summary>One run of the job; then the lag gauge is read.</summary>
    private async Task<CountersignRun> RunAsync()
    {
        var job = new CountersignEnvelopes(
            services.GetRequiredService<IServiceScopeFactory>(), signer, services.GetRequiredService<CountersignMetrics>(), new FakeTimeProvider(Now),
            services.GetRequiredService<ILogger<CountersignEnvelopes>>());
        var run = await job.RunAsync(Ct);
        seen.Record();
        return run;
    }

    /// <summary><paramref name="count"/> envelopes received a second apart, the oldest <paramref name="minutesAgo"/> minutes ago.</summary>
    private static List<PendingEnvelope> Pending(int count, int minutesAgo) =>
        [.. Enumerable.Range(0, count).Select(i => new PendingEnvelope(
            Guid.CreateVersion7(), $"sha256:{i:x64}", Now.AddMinutes(-minutesAgo).AddSeconds(i)))];

    /// <summary>A tenant's envelopes: pending until recorded, read oldest first.</summary>
    private sealed class Book(IReadOnlyList<PendingEnvelope> envelopes) : ICountersignBook
    {
        public IReadOnlyList<PendingEnvelope> Envelopes => envelopes;

        public List<int> Asked { get; } = [];

        public List<Guid> Signed { get; } = [];

        /// <summary>Envelopes another run is recording at the same time: still pending here, but its record wins.</summary>
        public HashSet<Guid> AlreadySigned { get; } = [];

        private HashSet<Guid> Lost { get; } = [];

        public bool Broken { get; set; }

        public bool Cancelled { get; set; }

        public Task<IReadOnlyList<PendingEnvelope>> PendingAsync(int limit, CancellationToken cancellationToken)
        {
            if (Cancelled)
            {
                throw new OperationCanceledException();
            }

            if (Broken)
            {
                throw new InvalidOperationException("The tenant's database is not reachable.");
            }

            Asked.Add(limit);
            var done = Signed.Concat(Lost).ToHashSet();
            return Task.FromResult<IReadOnlyList<PendingEnvelope>>([.. envelopes.Where(e => !done.Contains(e.EnvelopeId)).Take(limit)]);
        }

        public Task<bool> RecordAsync(PendingEnvelope envelope, ServerSignature signature, DateTimeOffset signedAt, CancellationToken cancellationToken)
        {
            if (AlreadySigned.Contains(envelope.EnvelopeId))
            {
                Lost.Add(envelope.EnvelopeId);
                return Task.FromResult(false);
            }

            Signed.Add(envelope.EnvelopeId);
            return Task.FromResult(true);
        }
    }

    private sealed class Keys : IServerKeyBook
    {
        public HashSet<string> Published { get; } = [];

        public List<string> Added { get; } = [];

        public Task<IReadOnlySet<string>> KeyIdsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<string>>(Published.ToHashSet());

        public Task AddAsync(IReadOnlyList<ServerKey> keys, CancellationToken cancellationToken)
        {
            foreach (var key in keys.Where(k => Published.Add(k.KeyId)))
            {
                Added.Add(key.KeyId);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>A signing service that can be unconfigured, or stop answering after some signatures.</summary>
    private sealed class Signer : IServerSigner
    {
        private int signed;

        public bool Available { get; set; } = true;

        public string KeyId { get; set; } = "v1";

        public int FailAfter { get; set; } = int.MaxValue;

        public Task<ServerSignature> SignAsync(ReadOnlyMemory<byte> sha256Digest, CancellationToken cancellationToken) =>
            ++signed > FailAfter
                ? throw new ServerSignerUnavailableException("The signing service is sealed.")
                : Task.FromResult(new ServerSignature(KeyId, sha256Digest.ToArray()));

        public Task<IReadOnlyList<ServerKey>> KeysAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServerKey>>([new ServerKey(KeyId, "-----BEGIN PUBLIC KEY-----", Now)]);
    }

    private sealed class Tenants(Dictionary<TenantId, Book> books) : ITenantDirectory
    {
        public Task<IReadOnlyList<TenantId>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TenantId>>([.. books.Keys]);

        public Task<TenantSummary?> FindAsync(TenantId tenant, CancellationToken cancellationToken) => Task.FromResult<TenantSummary?>(null);
    }

    /// <summary>The last value of each countersigning instrument of this test's meters (counters summed).</summary>
    private sealed class MetricsSeen : IDisposable
    {
        private readonly Dictionary<string, double> values = [];
        private readonly MeterListener listener = new();

        public MetricsSeen(IMeterFactory factory)
        {
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == CountersignMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, factory))
                {
                    l.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, _, _) => values[instrument.Name] = values.GetValueOrDefault(instrument.Name) + value);
            listener.SetMeasurementEventCallback<double>((instrument, value, _, _) => values[instrument.Name] = value);
            listener.Start();
        }

        public double this[string name] => values[name];

        public bool Has(string name) => values.ContainsKey(name);

        public void Record() => listener.RecordObservableInstruments();

        public void Dispose() => listener.Dispose();
    }
}
